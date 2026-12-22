using System.Net.WebSockets;
using System.Text.Json;
using Application.Modules.HomeAssistant;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SweetHomeApi.Infrastructure.HomeAssistant;
using SweetHomeApi.Infrastructure.Realtime;

namespace SweetHomeApi.Tests.HomeAssistant;

public class HomeRealtimeTests
{
    [Fact]
    public async Task SubscribesBeforeSnapshotFiltersUsersAndResyncsAfterDisconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var settings = new HomeAssistantOptions
        {
            AccessToken = "test", UserEntities = new() { ["owner"] = ["sensor.test"] }
        };
        var options = Options.Create(settings);
        var cache = new HomeStateCache();
        var hub = new HomeRealtimeBroadcaster(new HomeAccess(options), cache);
        var sockets = System.Threading.Channels.Channel.CreateUnbounded<WebSocket>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/api/websocket", async (HttpContext http) =>
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            await sockets.Writer.WriteAsync(socket, token);
            try { await Task.Delay(Timeout.Infinite, http.RequestAborted); }
            catch (OperationCanceledException) { }
        });
        app.MapGet("/browser/{user}", async (HttpContext http, string user) =>
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            await hub.AddClientAsync(user, socket, http.RequestAborted);
        });
        await app.StartAsync(token);
        settings.BaseUrl = app.Urls.Single();
        var url = settings.BaseUrl.Replace("http:", "ws:");
        using var owner = new ClientWebSocket();
        using var guest = new ClientWebSocket();
        await owner.ConnectAsync(new Uri(url + "/browser/owner"), token);
        await guest.ConnectAsync(new Uri(url + "/browser/guest"), token);
        Assert.False((await Read(owner, token)).GetProperty("payload").GetProperty("connected").GetBoolean());
        await Read(guest, token);
        using var worker = new HomeAssistantWebSocketWorker(options, cache, hub, NullLogger<HomeAssistantWebSocketWorker>.Instance);
        await worker.StartAsync(token);
        try
        {
            var first = await sockets.Reader.ReadAsync(token);
            await Handshake(first, token);
            await Send(first, Change(State("21", 2)), token);
            await Send(first, new { id = 2, type = "result", success = true, result = new[] { State("20", 1) } }, token);
            Assert.True((await Read(owner, token)).GetProperty("payload").GetProperty("connected").GetBoolean());
            await Read(guest, token);
            Assert.Equal("21", Assert.Single(cache.Snapshot()!).State);

            await Send(first, Change(State("22", 3)), token);
            var update = await Read(owner, token);
            Assert.Equal("SENSOR_VALUE_CHANGED", update.GetProperty("type").GetString());
            Assert.Equal("22", update.GetProperty("payload").GetProperty("widget").GetProperty("state").GetString());
            await Send(first, Change(null), token);
            Assert.Equal(JsonValueKind.Null, (await Read(owner, token)).GetProperty("payload").GetProperty("widget").ValueKind);
            Assert.Empty(cache.Snapshot()!);

            first.Abort();
            foreach (var socket in new[] { owner, guest })
            {
                var disconnected = await Read(socket, token);
                Assert.Equal("HA_CONNECTION", disconnected.GetProperty("type").GetString());
                Assert.False(disconnected.GetProperty("payload").GetProperty("connected").GetBoolean());
            }
            Assert.Null(cache.Snapshot());
            var second = await sockets.Reader.ReadAsync(token);
            await Handshake(second, token);
            await Send(second, new { id = 2, type = "result", success = true, result = new[] { State("24", 5) } }, token);
            Assert.True((await Read(owner, token)).GetProperty("payload").GetProperty("connected").GetBoolean());
            Assert.Equal("24", Assert.Single(cache.Snapshot()!).State);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            owner.Abort();
            guest.Abort();
            await app.StopAsync(token);
        }
    }

    private static object State(string state, int second) => new
    {
        entity_id = "sensor.test", state, last_updated = DateTimeOffset.UnixEpoch.AddSeconds(second)
    };

    private static object Change(object? state) => new
    {
        id = 1, type = "event", @event = new
        {
            event_type = "state_changed", time_fired = DateTimeOffset.UnixEpoch.AddSeconds(4),
            data = new { entity_id = "sensor.test", new_state = state }
        }
    };

    private static async Task Handshake(WebSocket socket, CancellationToken token)
    {
        await Send(socket, new { type = "auth_required" }, token);
        var auth = await Read(socket, token);
        Assert.Equal("test", auth.GetProperty("access_token").GetString());
        await Send(socket, new { type = "auth_ok" }, token);
        var subscription = await Read(socket, token);
        Assert.Equal("subscribe_events", subscription.GetProperty("type").GetString());
        Assert.Equal("state_changed", subscription.GetProperty("event_type").GetString());
        await Send(socket, new { id = 1, type = "result", success = true }, token);
        Assert.Equal("get_states", (await Read(socket, token)).GetProperty("type").GetString());
    }

    private static async Task Send(WebSocket socket, object value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await socket.SendAsync(bytes.AsMemory(0, 3), WebSocketMessageType.Text, false, token);
        await socket.SendAsync(bytes.AsMemory(3), WebSocketMessageType.Text, true, token);
    }

    private static async Task<JsonElement> Read(WebSocket socket, CancellationToken token)
    {
        var bytes = new byte[8192];
        var length = 0;
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(bytes.AsMemory(length), token);
            length += result.Count;
        } while (!result.EndOfMessage);
        return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0, length));
    }
}
