using System.Net;
using Application.Modules.HomeAssistant;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SweetHomeApi.Infrastructure.HomeAssistant;

namespace SweetHomeApi.Tests.HomeAssistant;

public class HomeAssistantClientTests
{
    [Theory]
    [InlineData("gateway")]
    [InlineData("timeout")]
    [InlineData("connection")]
    public async Task TransientReadFailure_RetriesOnce(string failure)
    {
        var handler = new Handler(attempt => attempt == 1
            ? failure switch
            {
                "timeout" => throw new TaskCanceledException(),
                "connection" => throw new HttpRequestException(HttpRequestError.ConnectionError),
                _ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
            }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var http = new HttpClient(handler);

        Assert.Empty(await Client(http).GetStatesAsync(default));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task PersistentFailure_StopsAfterTwoAttempts()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(http).GetStatesAsync(default));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CallerCancellation_DoesNotRetry()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new Handler(_ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException();
        });
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(http).GetStatesAsync(cancellation.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task InvalidToken_DoesNotRetry()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<HomeAssistantException>(() => Client(http).GetStatesAsync(default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ServiceCall_DoesNotReplayToggle()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(http).CallServiceAsync(
            "switch", "toggle", new Dictionary<string, object?> { ["entity_id"] = "switch.test" }, default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task LayoutValidation_UsesOneReadAndRejectsUnsupportedAndMissingIds()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""[{"entity_id":"sensor.test"},{"entity_id":"camera.test"}]""")
        });
        using var http = new HttpClient(handler);
        var service = new HomeAssistantService(Client(http), new HomeAccess(Options.Create(new HomeAssistantOptions())));
        Assert.Empty(await service.GetUnknownWidgetEntityIdsAsync([], default));
        var unknown = await service.GetUnknownWidgetEntityIdsAsync(
            ["sensor.test", "camera.test", "switch.missing", "switch.missing"], default);
        Assert.Equal(["camera.test", "switch.missing"], unknown);
        Assert.Equal(1, handler.Calls);
    }

    private static HomeAssistantClient Client(HttpClient http) => new(http,
        Options.Create(new HomeAssistantOptions { BaseUrl = "https://ha.test/", AccessToken = "test" }),
        NullLogger<HomeAssistantClient>.Instance);

    private sealed class Handler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(++Calls));
    }
}
