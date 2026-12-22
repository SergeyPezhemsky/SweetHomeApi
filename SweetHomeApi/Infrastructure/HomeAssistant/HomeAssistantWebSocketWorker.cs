using System.Net.WebSockets;
using System.Text.Json;
using Application.Modules.HomeAssistant;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SweetHomeApi.Infrastructure.Realtime;

namespace SweetHomeApi.Infrastructure.HomeAssistant;

public sealed class HomeAssistantWebSocketWorker(IOptions<HomeAssistantOptions> options, HomeStateCache cache,
    IHomeRealtimeBroadcaster browser, ILogger<HomeAssistantWebSocketWorker> logger) : BackgroundService
{
    private const int Subscription = 1, Snapshot = 2;
    private const int MaxMessageBytes = 32 * 1024 * 1024;
    private readonly HomeAssistantOptions settings = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.RealtimeEnabled || string.IsNullOrWhiteSpace(settings.BaseUrl) ||
            string.IsNullOrWhiteSpace(settings.AccessToken)) return;

        var delay = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Raw protocol messages can contain credentials and private device data.
                logger.LogWarning("Home Assistant socket disconnected ({Error}), retrying with backoff", ex.GetType().Name);
            }
            finally
            {
                if (cache.Connected)
                {
                    delay = 1;
                    cache.Replace(null);
                    browser.PublishConnection(false);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            delay = Math.Min(60, delay * 2);
        }
    }

    private async Task ListenAsync(CancellationToken token)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
        var uri = new UriBuilder(new Uri(HomeAssistantClient.CreateBaseUri(settings.BaseUrl!), "api/websocket"));
        uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.RequestTimeoutSeconds)));
        var init = startup.Token;
        await socket.ConnectAsync(uri.Uri, init);
        var reader = new MessageReader(socket);
        RequireType(await reader.ReadAsync(init), "auth_required");
        await SendAsync(socket, new { type = "auth", access_token = settings.AccessToken }, init);
        RequireType(await reader.ReadAsync(init), "auth_ok");
        await SendAsync(socket, new { id = Subscription, type = "subscribe_events", event_type = "state_changed" }, init);

        // Keep only the last change per entity while getting the initial snapshot.
        var pending = new Dictionary<string, Change>();
        await ReadResultAsync(reader, Subscription, pending, init);
        await SendAsync(socket, new { id = Snapshot, type = "get_states" }, init);
        var result = await ReadResultAsync(reader, Snapshot, pending, init);
        var states = new Dictionary<string, HomeAssistantEntityState>();
        foreach (var item in result.EnumerateArray())
        {
            var id = item.GetProperty("entity_id").GetString();
            if (DeviceCatalog.Supports(id)) states[id!] = ReadState(item);
        }
        foreach (var (id, change) in pending)
        {
            if (states.TryGetValue(id, out var existing) && existing.LastUpdated > change.Time) continue;
            if (change.State is null) states.Remove(id);
            else states[id] = change.State;
        }
        startup.CancelAfter(Timeout.InfiniteTimeSpan);
        cache.Replace(states);
        browser.PublishConnection(true);

        while (!token.IsCancellationRequested)
        {
            var change = ReadChange(await reader.ReadAsync(token));
            if (change is not null && cache.Apply(change.Id, change.State, change.Time))
                browser.PublishState(change.Id, change.State is null ? null : DeviceCatalog.Map(change.State));
        }
    }

    private static async Task<JsonElement> ReadResultAsync(MessageReader reader, int id,
        Dictionary<string, Change> pending, CancellationToken token)
    {
        while (true)
        {
            var message = await reader.ReadAsync(token);
            if (message.GetProperty("type").GetString() == "result")
            {
                if (message.GetProperty("id").GetInt32() != id || !message.GetProperty("success").GetBoolean())
                    throw new HomeAssistantException("HA subscription or snapshot rejected.");
                return message.TryGetProperty("result", out var result) ? result : default;
            }

            if (ReadChange(message) is { } change) pending[change.Id] = change;
        }
    }

    private sealed record Change(string Id, HomeAssistantEntityState? State, DateTimeOffset Time);

    private static Change? ReadChange(JsonElement message)
    {
        if (message.GetProperty("type").GetString() != "event" || message.GetProperty("id").GetInt32() != Subscription)
            return null;
        var evt = message.GetProperty("event");
        var data = evt.GetProperty("data");
        var id = data.GetProperty("entity_id").GetString();
        if (!DeviceCatalog.Supports(id)) return null;
        var next = data.GetProperty("new_state");
        var state = next.ValueKind == JsonValueKind.Null ? null : ReadState(next);
        if (state is not null && state.EntityId != id) throw new JsonException();
        return new(id!, state, state?.LastUpdated ?? evt.GetProperty("time_fired").GetDateTimeOffset());
    }

    private static HomeAssistantEntityState ReadState(JsonElement item) =>
        HomeAssistantClient.MapToEntityState(item.Deserialize<HomeAssistantClient.HomeAssistantStateResponse>()!);

    private static void RequireType(JsonElement message, string type)
    {
        if (message.GetProperty("type").GetString() != type)
            throw new HomeAssistantException("Unexpected HA authentication response.");
    }

    private static Task SendAsync(ClientWebSocket socket, object data, CancellationToken token) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(data)), WebSocketMessageType.Text, true, token);

    private sealed class MessageReader(ClientWebSocket socket)
    {
        private readonly byte[] buffer = new byte[16384];

        public async Task<JsonElement> ReadAsync(CancellationToken token)
        {
            using var data = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType != WebSocketMessageType.Text || data.Length + result.Count > MaxMessageBytes)
                    throw new WebSocketException("Unexpected Home Assistant frame.");
                data.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            return JsonSerializer.Deserialize<JsonElement>(data.GetBuffer().AsSpan(0, (int)data.Length));
        }
    }
}
