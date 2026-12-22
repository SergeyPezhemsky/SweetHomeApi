using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Modules.HomeAssistant;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SweetHomeApi.Infrastructure.HomeAssistant;

public class HomeAssistantClient : IHomeAssistantClient
{
    private static readonly TimeSpan ReadAttemptTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly HomeAssistantOptions _options;
    private readonly ILogger<HomeAssistantClient> _logger;

    public HomeAssistantClient(HttpClient httpClient, IOptions<HomeAssistantOptions> options, ILogger<HomeAssistantClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            _httpClient.BaseAddress = CreateBaseUri(_options.BaseUrl);
        }

        _httpClient.Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.RequestTimeoutSeconds));
    }

    public async Task<IReadOnlyList<HomeAssistantEntityState>> GetStatesAsync(CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var response = await GetAsync("api/states", cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new HomeAssistantException("Home Assistant token is invalid or expired.");
        }

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var states = await JsonSerializer.DeserializeAsync<List<HomeAssistantStateResponse>>(
            stream,
            JsonSerializerOptions,
            cancellationToken);

        return states?
            .Where(state => !string.IsNullOrWhiteSpace(state.EntityId))
            .Select(MapToEntityState)
            .ToList() ?? [];
    }

    public async Task<HomeAssistantEntityState?> GetStateAsync(string entityId, CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var response = await GetAsync($"api/states/{Uri.EscapeDataString(entityId)}", cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new HomeAssistantException("Home Assistant token is invalid or expired.");
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var state = await JsonSerializer.DeserializeAsync<HomeAssistantStateResponse>(
            stream,
            JsonSerializerOptions,
            cancellationToken);

        return string.IsNullOrWhiteSpace(state?.EntityId)
            ? null
            : MapToEntityState(state);
    }

    // Retry reads only. Replaying a service call such as toggle could undo the action.
    private async Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_httpClient.Timeout);
        try
        {
            var response = await SendReadAttemptAsync(path, budget.Token);
            if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                return response;

            _logger.LogWarning("Retrying Home Assistant read after HTTP {StatusCode}", (int)response.StatusCode);
            response.Dispose();
        }
        catch (OperationCanceledException) when (!budget.IsCancellationRequested)
        {
            _logger.LogWarning("Retrying Home Assistant read after timeout");
        }
        catch (HttpRequestException ex) when (!budget.IsCancellationRequested &&
            ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                or HttpRequestError.ResponseEnded)
        {
            _logger.LogWarning("Retrying Home Assistant read after {Error}", ex.HttpRequestError);
        }

        return await SendReadAttemptAsync(path, budget.Token);
    }

    private async Task<HttpResponseMessage> SendReadAttemptAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadAttemptTimeout);
        using var request = CreateRequest(HttpMethod.Get, path);
        return await _httpClient.SendAsync(request, timeout.Token);
    }

    public async Task CallServiceAsync(
        string domain,
        string service,
        IReadOnlyDictionary<string, object?> data,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var request = CreateRequest(HttpMethod.Post, $"api/services/{domain}/{service}");
        request.Content = JsonContent.Create(data, options: JsonSerializerOptions);

        using var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new HomeAssistantException("Home Assistant token is invalid or expired.");
        }

        response.EnsureSuccessStatusCode();
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    internal static HomeAssistantEntityState MapToEntityState(HomeAssistantStateResponse state)
    {
        return new HomeAssistantEntityState
        {
            EntityId = state.EntityId!,
            State = state.State ?? string.Empty,
            LastChanged = state.LastChanged,
            LastUpdated = state.LastUpdated,
            Attributes = state.Attributes ?? new Dictionary<string, JsonElement>()
        };
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            throw new HomeAssistantConfigurationException("HomeAssistant:BaseUrl is not configured.");
        }

        if (string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            throw new HomeAssistantConfigurationException("HomeAssistant:AccessToken is not configured.");
        }
    }

    internal static Uri CreateBaseUri(string baseUrl)
    {
        var normalizedBaseUrl = baseUrl.Contains("://", StringComparison.Ordinal)
            ? baseUrl
            : $"http://{baseUrl}";

        if (!Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new HomeAssistantConfigurationException(
                "HomeAssistant:BaseUrl must be an HTTP URL, for example http://192.168.1.143:8123.");
        }

        return uri;
    }

    internal sealed class HomeAssistantStateResponse
    {
        [JsonPropertyName("entity_id")]
        public string? EntityId { get; set; }

        [JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonPropertyName("last_changed")]
        public DateTimeOffset LastChanged { get; set; }

        [JsonPropertyName("last_updated")]
        public DateTimeOffset LastUpdated { get; set; }

        [JsonPropertyName("attributes")]
        public Dictionary<string, JsonElement>? Attributes { get; set; }
    }
}
