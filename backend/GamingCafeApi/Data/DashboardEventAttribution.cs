using System.Text.Json;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public partial class GamingCafeDbContext
{
    private async Task CaptureOutboxBranchesAsync(bool useAsync, CancellationToken ct)
    {
        foreach (var entry in ChangeTracker.Entries<NotificationOutbox>().Where(e =>
                     e.State == EntityState.Added).ToArray())
        {
            var item = entry.Entity;
            if (item.MaxAttempts == 5 && _operationalPolicy != null)
                item.MaxAttempts = _operationalPolicy.MaxDeliveryAttempts;
            if (item.BranchIds != null || item.TargetGroup != HumanDashboardLifetimeManager.DashboardGroupName) continue;
            if (item.EventType is "TAX_SETTINGS_UPDATED" or "PRICING_UPDATED" or "ROLE_CHANGED")
            {
                item.BranchIds = [];
                continue;
            }

            // These envelopes are built by the existing server producers. Resolve only their
            // declared resource references. Never read a branch ID from the serialized payload.
            (string Field, string TargetType)[] references = item.EventType switch
            {
                "DEVICE_STATUS_CHANGED" or "KIOSK_STATE_UPDATED" or "DEVICE_MAINTENANCE_CHANGED"
                    => new[] { ("deviceId", "Device") },
                "COMMAND_DEADLINE_OUTCOME" or "SESSION_COMPLETION_LOCK_OUTCOME"
                    => new[] { ("deviceId", "Device"), ("commandId", "DeviceCommand") },
                "LAYOUT_CHANGED" => new[] { ("layoutId", "PcLayout") },
                "EXTENSION_REQUESTED" or "EXTENSION_APPROVED" or "EXTENSION_REJECTED" or "EXTENSION_APPLICATION_FAILED"
                    => new[] { ("requestId", "SessionExtensionRequest") },
                "STALE_AGENT_OPENED" or "STALE_AGENT_RESOLVED" or "KIOSK_MISMATCH_OPENED" or "KIOSK_MISMATCH_RESOLVED"
                    => new[] { ("deviceId", "Device") },
                "COMMAND_FAILED" => new[] { ("commandId", "DeviceCommand") },
                "PAYMENT_CONFIRMED" or "PAYMENT_FAILED" or "REFUND_CONFIRMED" or "INVOICE_VOIDED"
                    => new[] { ("invoiceId", "SessionInvoice"), ("sessionId", "GamingSession") },
                "WALLET_TOP_UP" => new[] { ("walletId", "CustomerWallet"), ("customerId", "Customer") },
                "WALLET_DEBIT_CONFIRMED" or "WALLET_REFUND_CONFIRMED"
                    => new[] { ("invoiceId", "SessionInvoice"), ("sessionId", "GamingSession"),
                        ("walletId", "CustomerWallet"), ("customerId", "Customer") },
                _ => []
            };
            if (references.Length == 0) continue;

            using var document = ParseEnvelope(item.PayloadJson);
            if (document == null) continue;
            var payload = document.RootElement;
            if (payload.ValueKind != JsonValueKind.Object) continue;
            if (item.EventType == "LAYOUT_CHANGED" &&
                payload.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String &&
                action.GetString() == "LAYOUT_CREATED")
            {
                item.BranchIds = [];
                continue;
            }
            var branches = new HashSet<Guid>();
            var complete = true;
            foreach (var (field, type) in references)
            {
                if (!payload.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String ||
                    !value.TryGetGuid(out var id))
                {
                    complete = false;
                    break;
                }
                var ownership = await ResolveEventBranchesAsync(type, id, [], useAsync, ct, "DASHBOARD_EVENT");
                if (ownership.Length == 0)
                {
                    complete = false;
                    break;
                }
                branches.UnionWith(ownership);
            }
            if (complete)
                item.BranchIds = branches.OrderBy(id => id).ToArray();
        }
    }

    private static JsonDocument? ParseEnvelope(string payload)
    {
        try { return JsonDocument.Parse(payload); }
        catch (JsonException) { return null; } // Retain the dispatcher's existing retry and failure handling.
    }
}
