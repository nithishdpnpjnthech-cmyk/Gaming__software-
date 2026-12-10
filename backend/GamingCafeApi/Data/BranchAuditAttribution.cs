using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public partial class GamingCafeDbContext
{
    private async Task CaptureAuditBranchesAsync(bool useAsync, CancellationToken ct)
    {
        foreach (var entry in ChangeTracker.Entries<SecurityEvent>().Where(e =>
                     e.State == EntityState.Added && e.Entity.BranchIds.Length == 0 && e.Entity.DeviceId.HasValue).ToArray())
        {
            var deviceId = entry.Entity.DeviceId!.Value;
            var owner = Devices.IgnoreQueryFilters().Where(d => d.Id == deviceId)
                .Select(d => EF.Property<Guid>(d, "BranchId"));
            var branchId = useAsync ? await owner.SingleOrDefaultAsync(ct) : owner.SingleOrDefault();
            if (branchId != Guid.Empty)
                entry.Entity.BranchIds = [branchId];
        }

        foreach (var entry in ChangeTracker.Entries<AuditLog>().Where(e =>
                     e.State == EntityState.Added && e.Entity.TargetId.HasValue).ToArray())
        {
            var audit = entry.Entity;
            audit.BranchIds = await ResolveEventBranchesAsync(audit.TargetType, audit.TargetId!.Value,
                audit.BranchIds, useAsync, ct, audit.Action);
        }
    }

    internal async Task<Guid[]> ResolveEventBranchesAsync(string? targetType, Guid id, Guid[] seedBranches,
        bool useAsync, CancellationToken ct, string? action = null)
    {
        var branches = new HashSet<Guid>(seedBranches);
        var known = true;
        switch (targetType)
        {
            case "User" when action is "USER_UPDATED" or "USER_STATUS_UPDATED":
                var assignments = UserBranchAssignments.Where(a => a.UserId == id).Select(a => a.BranchId);
                branches.UnionWith(useAsync ? await assignments.ToArrayAsync(ct) : assignments.ToArray());
                break;
            case "Customer":
                await AddOwnerAsync<Customer>(id);
                break;
            case "Device":
                await AddOwnerAsync<Device>(id);
                break;
            case "DeviceCommand":
                var command = await LoadAsync<DeviceCommand>(id);
                await AddOwnerAsync<Device>(command?.DeviceId, required: true);
                if (action == "DASHBOARD_EVENT")
                    await AddSessionAsync(command?.CompletionSessionId);
                break;
            case "Station":
                await AddOwnerAsync<Station>(id);
                break;
            case "PcLayout":
                var mappings = Set<PcStation>().IgnoreQueryFilters()
                    .Where(s => s.LayoutId == id && s.DeviceId.HasValue).Select(s => s.DeviceId);
                var devices = new HashSet<Guid?>(useAsync ? await mappings.ToArrayAsync(ct) : mappings.ToArray());
                foreach (var station in ChangeTracker.Entries<PcStation>().Where(s => s.Entity.LayoutId == id))
                {
                    devices.Add(station.Entity.DeviceId);
                    if (station.State is EntityState.Modified or EntityState.Deleted)
                        devices.Add(station.Property(s => s.DeviceId).OriginalValue);
                }
                foreach (var device in devices)
                    await AddOwnerAsync<Device>(device);
                break;
            case "SessionRate":
                await AddOwnerAsync<SessionRate>(id);
                break;
            case "SessionPackage":
                await AddOwnerAsync<SessionPackage>(id);
                break;
            case "GamingSession":
                await AddSessionAsync(id);
                break;
            case "SessionInvoice":
                await AddSessionAsync((await LoadAsync<SessionInvoice>(id))?.SessionId, required: true);
                break;
            case "SessionFinalInvoice":
                await AddSessionAsync((await LoadAsync<SessionFinalInvoice>(id))?.SessionId, required: true);
                break;
            case "SessionExtensionRequest":
                var extension = await LoadAsync<SessionExtensionRequest>(id);
                await AddSessionAsync(extension?.SessionId, required: true);
                await AddOwnerAsync<Device>(extension?.DeviceId, required: true);
                break;
            case "CustomerWallet":
                await AddOwnerAsync<Customer>((await LoadAsync<CustomerWallet>(id))?.CustomerId, required: true);
                break;
            case "StationBooking":
                var booking = await LoadAsync<StationBooking>(id);
                await AddOwnerAsync<Device>(booking?.DeviceId, required: true);
                await AddOwnerAsync<Customer>(booking?.CustomerId, required: true);
                break;
            case "PosOrder":
                var order = await LoadAsync<PosOrder>(id);
                await AddOwnerAsync<Customer>(order?.CustomerId);
                await AddSessionAsync(order?.SessionId);
                if (order is { CustomerId: null, SessionId: null })
                    branches.Add(Branch.DefaultBranchId);
                break;
        }

        return known ? branches.OrderBy(branch => branch).ToArray() : [];

        async Task<T?> LoadAsync<T>(Guid targetId) where T : class
        {
            var tracked = ChangeTracker.Entries<T>().FirstOrDefault(e =>
                e.State != EntityState.Detached && e.Property<Guid>("Id").CurrentValue == targetId);
            if (tracked != null) return tracked.Entity;
            var query = Set<T>().IgnoreQueryFilters().AsNoTracking().Where(e => EF.Property<Guid>(e, "Id") == targetId);
            return useAsync ? await query.SingleOrDefaultAsync(ct) : query.SingleOrDefault();
        }

        async Task AddOwnerAsync<T>(Guid? targetId, bool required = false) where T : class
        {
            if (!targetId.HasValue)
            {
                known &= !required;
                return;
            }

            var target = await LoadAsync<T>(targetId.Value);
            if (target == null)
            {
                known = false;
                return;
            }
            var owner = Entry(target);
            var property = owner.Property<Guid>("BranchId");
            var current = property.CurrentValue;
            if (owner.State == EntityState.Detached)
            {
                var persisted = Set<T>().IgnoreQueryFilters().Where(e => EF.Property<Guid>(e, "Id") == targetId.Value)
                    .Select(e => EF.Property<Guid>(e, "BranchId"));
                current = useAsync ? await persisted.SingleOrDefaultAsync(ct) : persisted.SingleOrDefault();
            }
            if (current == Guid.Empty && owner.State == EntityState.Added && target is not Station)
                current = Branch.DefaultBranchId;
            known &= current != Guid.Empty;
            if (current != Guid.Empty) branches.Add(current);
            if (owner.State == EntityState.Modified && property.OriginalValue != Guid.Empty)
                branches.Add(property.OriginalValue);
        }

        async Task AddSessionAsync(Guid? sessionId, bool required = false)
        {
            await AddOwnerAsync<GamingSession>(sessionId, required);
            if (!sessionId.HasValue) return;
            var session = await LoadAsync<GamingSession>(sessionId.Value);
            if (session == null) return;
            await AddOwnerAsync<Device>(session.DeviceId, required: true);
            await AddOwnerAsync<Customer>(session.CustomerId);
            await AddOwnerAsync<SessionRate>(session.RateId);
            await AddOwnerAsync<SessionPackage>(session.PackageId);
            await AddOwnerAsync<Station>(session.StationId);
        }
    }
}
