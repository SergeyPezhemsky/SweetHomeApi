using System.Text.Json;
using Application.Modules.Trips;

namespace SweetHomeApi.Controllers.Trips;

public sealed record TripPlaceDto(string Id, string Name, string Kind, string Note, int Day);

public sealed record TripDto(string Id, string Name, string Country, long Version, string Notes,
    string[] Saved, TripPlaceDto[] Places)
{
    public static bool ValidId(string? id) => id is { Length: > 0 and <= 96 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool ValidText(string? value, int maxLength) =>
        value is not null && value.Length <= maxLength && !value.Contains('\0');

    public bool IsValidFor(string id) =>
        Id == id && ValidId(id) && Version is >= 0 and < (1L << 53)
        && ValidText(Name, 120) && !string.IsNullOrWhiteSpace(Name)
        && ValidText(Country, 120) && ValidText(Notes, 4000)
        && Saved is { Length: <= 200 }
        && Saved.All(key => ValidText(key, 120) && !string.IsNullOrWhiteSpace(key))
        && Saved.Distinct().Count() == Saved.Length
        && Places is { Length: <= 100 }
        && Places.All(place => place is not null && ValidId(place.Id)
            && ValidText(place.Name, 160) && !string.IsNullOrWhiteSpace(place.Name)
            && place.Kind is "hotel" or "sight" or "food" or "area"
            && ValidText(place.Note, 1000) && place.Day is >= 0 and <= 365)
        && Places.DistinctBy(place => place.Id).Count() == Places.Length;

    public Trip ToTrip(string userId) => new()
    {
        UserId = userId,
        Id = Id,
        Name = Name.Trim(),
        Country = Country.Trim(),
        Notes = Notes,
        Saved = Saved,
        PlacesJson = JsonSerializer.Serialize(Places),
        Version = Version
    };

    public static TripDto FromTrip(Trip trip) =>
        new(trip.Id, trip.Name, trip.Country, trip.Version, trip.Notes, trip.Saved,
            JsonSerializer.Deserialize<TripPlaceDto[]>(trip.PlacesJson)!);
}
