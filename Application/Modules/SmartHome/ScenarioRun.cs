namespace Application.Modules.SmartHome;

public sealed class ScenarioRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public required string UserId { get; set; }
    public string? ScenarioId { get; set; }
    public required string Name { get; set; }
    public string Status { get; set; } = "running";
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public string StepsJson { get; set; } = "[]";
    public string? Error { get; set; }
}
