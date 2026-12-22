namespace Application.Modules.Trips;

public sealed class Trip
{
    public required string UserId { get; init; }
    public required string Id { get; init; }
    public long Version { get; set; }
    public string Name { get; set; } = "";
    public string Country { get; set; } = "";
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string Notes { get; set; } = "";
    public string[] Saved { get; set; } = [];
    public string PlacesJson { get; set; } = "[]";
}
