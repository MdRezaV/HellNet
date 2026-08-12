using System.Net.WebSockets;
using MessagePack;

namespace Hell.Backend.Services;

public class NotificationHub
{
    private readonly object _lock = new();
    private readonly List<WebSocket> _sockets = [];

    public void Register(WebSocket socket)
    {
        lock (_lock)
        {
            _sockets.Add(socket);
        }
    }

    public void Unregister(WebSocket socket)
    {
        lock (_lock)
        {
            _sockets.Remove(socket);
        }
    }

    public async Task BroadcastAsync(string type, object? data)
    {
        List<WebSocket> snapshot;
        lock (_lock)
        {
            snapshot = [.. _sockets];
        }

        if (snapshot.Count == 0) return;

        byte[] bytes;
        if (data != null)
        {
            bytes = MessagePackSerializer.Serialize(
                new Dictionary<string, object> { ["type"] = type, ["data"] = data },
                MessagePackHelper.Options);
        }
        else
        {
            bytes = MessagePackSerializer.Serialize(
                new Dictionary<string, string> { ["type"] = type },
                MessagePackHelper.Options);
        }

        var segment = new ArraySegment<byte>(bytes);
        foreach (WebSocket socket in snapshot)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(segment, WebSocketMessageType.Binary, true, CancellationToken.None);
            }
            catch
            {
            }
        }
    }
}