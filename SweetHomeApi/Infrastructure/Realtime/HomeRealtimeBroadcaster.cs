using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Application.Modules.HomeAssistant;
using SweetHomeApi.Infrastructure.HomeAssistant;

namespace SweetHomeApi.Infrastructure.Realtime;

public class HomeRealtimeBroadcaster(IHomeAccess access, HomeStateCache cache) : IHomeRealtimeBroadcaster
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<Guid, Connection> clients = new();

    private sealed class Connection(string userId, WebSocket socket)
    {
        public string UserId { get; } = userId;
        public Channel<byte[]> Outgoing { get; } = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
        {
            SingleReader = true
        });

        public void Enqueue(byte[] message)
        {
            // A dropped delta would leave the browser inconsistent. Force a resync instead.
            if (!Outgoing.Writer.TryWrite(message)) socket.Abort();
        }
    }

    public async Task AddClientAsync(string userId, WebSocket webSocket, CancellationToken cancellationToken)
    {
        var clientId = Guid.NewGuid();
        var client = new Connection(userId, webSocket);
        clients[clientId] = client;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sender = SendAsync(client, webSocket, lifetime.Token);
        try
        {
            client.Enqueue(Encode("HA_CONNECTION", new { connected = cache.Connected }));
            var buffer = new byte[1024];
            while (webSocket.State == WebSocketState.Open)
            {
                var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), lifetime.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            clients.TryRemove(clientId, out _);
            client.Outgoing.Writer.TryComplete();
            await lifetime.CancelAsync();
            await sender;
            if (webSocket.State == WebSocketState.CloseReceived)
            {
                try { await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken); }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            }
        }
    }

    private static async Task SendAsync(Connection client, WebSocket socket, CancellationToken token)
    {
        try
        {
            await foreach (var bytes in client.Outgoing.Reader.ReadAllAsync(token))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeout.Token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested) socket.Abort();
        }
    }

    private static byte[] Encode(string type, object payload) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, occurredAt = DateTime.UtcNow, payload }, JsonOptions);

    public Task BroadcastAsync(string userId, string type, object payload, CancellationToken cancellationToken)
    {
        var bytes = Encode(type, payload);
        foreach (var client in clients.Values)
            if (client.UserId == userId) client.Enqueue(bytes);
        return Task.CompletedTask;
    }

    public void PublishState(string entityId, HomeAssistantCatalogWidget? widget)
    {
        if (clients.IsEmpty) return;
        var type = entityId.StartsWith("sensor.", StringComparison.Ordinal) || entityId.StartsWith("binary_sensor.", StringComparison.Ordinal)
            ? "SENSOR_VALUE_CHANGED" : "DEVICE_STATE_CHANGED";
        var bytes = Encode(type, new { entityId, widget });
        foreach (var client in clients.Values)
            if (access.Allows(client.UserId, entityId)) client.Enqueue(bytes);
    }

    public void PublishConnection(bool connected)
    {
        var bytes = Encode("HA_CONNECTION", new { connected });
        foreach (var client in clients.Values) client.Enqueue(bytes);
    }
}
