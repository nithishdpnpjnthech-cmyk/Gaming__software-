using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Tasks;
using GamingCafe.LockScreen.ViewModels;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// Sends CUSTOMER_REQUEST messages to the Agent over the local pipe and completes each call when the CUSTOMER_RESULT with
/// the same request id arrives. Times out after 20 seconds with a clear message.
/// </summary>
public sealed class CustomerPortalIpc : ICustomerPortal
{
    private readonly Func<LockScreenIpcMessage, Task<bool>> _send;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<CustomerPortalReply>> _pending = new();
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public CustomerPortalIpc(Func<LockScreenIpcMessage, Task<bool>> send) => _send = send;

    /// <summary>Feed every message received from the Agent; CUSTOMER_RESULT completes the matching call.</summary>
    public void OnMessage(LockScreenIpcMessage message)
    {
        if (message.MessageType != "CUSTOMER_RESULT" || string.IsNullOrEmpty(message.PayloadJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(message.PayloadJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("requestId", out var idProp) || !idProp.TryGetGuid(out var id)) return;
            var status = root.TryGetProperty("status", out var s) && s.TryGetInt32(out var st) ? st : 500;
            var body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "{}" : "{}";
            if (_pending.TryRemove(id, out var waiter)) waiter.TrySetResult(new CustomerPortalReply(status, body));
        }
        catch (JsonException) { }
    }

    public async Task<CustomerPortalReply> SendAsync(string operation, object? body)
    {
        var requestId = Guid.NewGuid();
        var waiter = new TaskCompletionSource<CustomerPortalReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = waiter;
        var sent = await _send(new LockScreenIpcMessage
        {
            MessageType = "CUSTOMER_REQUEST",
            RequestId = requestId,
            PayloadJson = JsonSerializer.Serialize(new { operation, body }),
        });
        if (!sent)
        {
            _pending.TryRemove(requestId, out _);
            return new CustomerPortalReply(503, "{\"message\":\"This PC is not connected to the GamingCafe service. Please ask at the counter.\"}");
        }
        var finished = await Task.WhenAny(waiter.Task, Task.Delay(Timeout));
        if (finished == waiter.Task) return await waiter.Task;
        _pending.TryRemove(requestId, out _);
        return new CustomerPortalReply(504, "{\"message\":\"The server did not answer in time. Please try again.\"}");
    }
}
