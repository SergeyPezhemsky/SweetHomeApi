using System.Text.Json;
using Application.Modules.Trips;

namespace SweetHomeApi.Controllers.Trips;

public sealed record TripPlaceDto(string Id, string Name, string Kind, string Note, int Day,
    int? Rating = null, bool? WouldReturn = null, string? Address = null);

public sealed record TripDto(string Id, string Name, string Country, long Version, string Notes,
    string[] Saved, TripPlaceDto[] Places, DateOnly? StartDate = null, DateOnly? EndDate = null)
{
    public static bool ValidId(string? id) => id is { Length: > 0 and <= 96 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool ValidText(string? value, int maxLength) =>
        value is not null && value.Length <= maxLength && !value.Contains('\0');

    public bool IsValidFor(string id) =>
        Id == id && ValidId(id) && Version is >= 0 and < (1L << 53)
        && ValidText(Name, 120) && !string.IsNullOrWhiteSpace(Name)
        && ValidText(Country, 120) && ValidText(Notes, 4000)
        && (EndDate is null || (StartDate is not null && StartDate <= EndDate))
        && Saved is { Length: <= 200 }
        && Saved.All(key => ValidText(key, 120) && !string.IsNullOrWhiteSpace(key))
        && Saved.Distinct().Count() == Saved.Length
        && Places is { Length: <= 100 }
        && Places.All(place => place is not null && ValidId(place.Id)
            && ValidText(place.Name, 160) && !string.IsNullOrWhiteSpace(place.Name)
            && place.Kind is "hotel" or "sight" or "food" or "area" or "other"
            && place.Rating is null or (>= 1 and <= 5)
            && (place.Address is null || ValidText(place.Address, 300))
            && ValidText(place.Note, 1000) && place.Day is >= 0 and <= 365)
        && Places.DistinctBy(place => place.Id).Count() == Places.Length;

    public Trip ToTrip(string userId) => new()
    {
        UserId = userId,
        Id = Id,
        Name = Name.Trim(),
        Country = Country.Trim(),
        StartDate = StartDate,
        EndDate = EndDate,
        Notes = Notes,
        Saved = Saved,
        PlacesJson = JsonSerializer.Serialize(Places),
        Version = Version
    };

    public static TripDto FromTrip(Trip trip) =>
        new(trip.Id, trip.Name, trip.Country, trip.Version, trip.Notes, trip.Saved,
            JsonSerializer.Deserialize<TripPlaceDto[]>(trip.PlacesJson)!, trip.StartDate, trip.EndDate);
}
