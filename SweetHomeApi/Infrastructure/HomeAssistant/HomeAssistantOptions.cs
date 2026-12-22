namespace SweetHomeApi.Infrastructure.HomeAssistant;

public class HomeAssistantOptions
{
    public string? BaseUrl { get; set; }

    public string? AccessToken { get; set; }

    public int RequestTimeoutSeconds { get; set; } = 10;

    public bool RealtimeEnabled { get; set; } = true;
    public bool RestrictEntities { get; set; }
    public Dictionary<string, string[]> UserEntities { get; set; } = new();
}
