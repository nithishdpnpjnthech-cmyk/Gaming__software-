using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GamingCafe.Shared.DTOs;

/// <summary>
/// Agent-to-Lock Screen messages that do not fit one IPC frame (game covers, food photos, long lists) are sent as consecutive
/// IPC_CHUNK frames and reassembled before they are handled. Each frame stays under the reader's line limit. The other direction
/// (Lock Screen to Agent) is never chunked: the Agent keeps refusing oversized input from the interactive user's process.
/// </summary>
public static class IpcChunking
{
    public const string MessageType = "IPC_CHUNK";
    /// <summary>Serialized messages up to this length are sent as they are.</summary>
    public const int DirectLimit = 12 * 1024;
    public const int ChunkChars = 8 * 1024;
    public const int MaxChunks = 4096; // 4096 x 8 KB of base64 = 24 MB of message

    public static IEnumerable<string> Frames(string serialized)
    {
        if (serialized.Length <= DirectLimit) { yield return serialized; yield break; }
        // URL-safe base64: no character in it is escaped by the JSON serializer, so the frame length is predictable.
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(serialized)).Replace('+', '-').Replace('/', '_');
        var count = (data.Length + ChunkChars - 1) / ChunkChars;
        if (count > MaxChunks) throw new InvalidOperationException("The IPC message is too large to send.");
        var id = Guid.NewGuid().ToString("N");
        for (var index = 0; index < count; index++)
        {
            var part = data.Substring(index * ChunkChars, Math.Min(ChunkChars, data.Length - index * ChunkChars));
            yield return JsonSerializer.Serialize(new LockScreenIpcMessage
            {
                MessageType = MessageType,
                PayloadJson = string.Create(CultureInfo.InvariantCulture, $"{id}:{index}:{count}:{part}"),
            });
        }
    }
}

/// <summary>Reassembles the chunks of one connection. Chunks arrive in order; anything else discards the partial message.</summary>
public sealed class IpcChunkAssembler
{
    private string? _id;
    private int _next;
    private int _count;
    private readonly StringBuilder _data = new();

    /// <returns>The complete message when its last chunk arrives, otherwise null.</returns>
    public LockScreenIpcMessage? Add(LockScreenIpcMessage chunk)
    {
        var parts = (chunk.PayloadJson ?? string.Empty).Split(':', 4);
        if (parts.Length != 4 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 1 or > IpcChunking.MaxChunks ||
            parts[3].Length > IpcChunking.ChunkChars)
        { Reset(); return null; }

        if (index == 0) { Reset(); _id = parts[0]; _count = count; }
        if (_id != parts[0] || index != _next || count != _count) { Reset(); return null; }
        _data.Append(parts[3]);
        _next++;
        if (_next < _count) return null;

        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(_data.ToString().Replace('-', '+').Replace('_', '/')));
            var message = JsonSerializer.Deserialize<LockScreenIpcMessage>(json);
            return message is null || message.MessageType == IpcChunking.MessageType ? null : message;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
        finally { Reset(); }
    }

    private void Reset()
    {
        _id = null;
        _next = _count = 0;
        _data.Clear();
    }
}
