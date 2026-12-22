using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Persistance;
using SweetHomeApi.Controllers.Trips;

namespace SweetHomeApi.Tests.Trips;

public class TripTests
{
    private static readonly TripPlaceDto Hotel = new("stay", "Отель", "hotel", "У метро", 0);
    private static readonly TripDto City = new("kazan", "Казань", "Россия", 0, "Два дня",
        ["kremlin", "kaban"], [Hotel, new("park", "Парк", "sight", "", 2)]);

    [Fact]
    public void SavesPlacesAndLegacyIdsInOriginalOrderForAuthenticatedUser()
    {
        Assert.True(City.IsValidFor("kazan"));
        var entity = City.ToTrip("alice");
        Assert.Equal("alice", entity.UserId);
        var dto = TripDto.FromTrip(entity);
        Assert.Equal(City.Places, dto.Places);
        Assert.Equal(City.Saved, dto.Saved);
        Assert.Equal(City.Notes, dto.Notes);
        Assert.True((City with { Country = "", Notes = "", Saved = [], Places = [] }).IsValidFor("kazan"));
    }

    [Fact]
    public void ReadsLegacyPlaceJsonWithoutInferringOpinionsOrDates()
    {
        var entity = City.ToTrip("alice");
        entity.PlacesJson = """
            [{"Id":"stay","Name":"Отель","Kind":"hotel","Note":"У метро","Day":0}]
            """;
        var dto = TripDto.FromTrip(entity);
        Assert.Equal(Hotel, Assert.Single(dto.Places));
        Assert.Null(dto.StartDate);
        Assert.Null(dto.EndDate);
        Assert.True(dto.IsValidFor(dto.Id));
    }

    [Fact]
    public void RoundTripsPersonalDiaryIncludingNegativeAndUndecidedOpinions()
    {
        var trip = City with
        {
            StartDate = new DateOnly(2026, 12, 31),
            EndDate = new DateOnly(2027, 1, 2),
            Saved = [],
            Places =
            [
                Hotel with { Rating = 1, WouldReturn = false, Address = "ул. Баумана, 1" },
                new("walk", "Прогулка", "other", "Вид на реку", 2, 5, true),
                new("museum", "Музей", "sight", "", 3)
            ]
        };
        var json = JsonSerializer.Serialize(trip, JsonSerializerOptions.Web);
        Assert.Contains("\"startDate\":\"2026-12-31\"", json);
        var request = JsonSerializer.Deserialize<TripDto>(json, JsonSerializerOptions.Web)!;
        Assert.True(request.IsValidFor(trip.Id));
        var result = TripDto.FromTrip(request.ToTrip("alice"));
        Assert.Equal(trip.StartDate, result.StartDate);
        Assert.Equal(trip.EndDate, result.EndDate);
        Assert.Equal(trip.Places, result.Places);
    }

    [Fact]
    public void EndDateRequiresStartDateAndCannotPrecedeIt()
    {
        var day = new DateOnly(2026, 12, 22);
        var started = City with { StartDate = day };
        Assert.True(started.IsValidFor(City.Id));
        Assert.True((started with { EndDate = day }).IsValidFor(City.Id));
        Assert.False((started with { EndDate = day.AddDays(-1) }).IsValidFor(City.Id));
        Assert.False((City with { EndDate = day }).IsValidFor(City.Id));
    }

    [Fact]
    public void RejectsMismatchedIdsDuplicatesAndInvalidNotes()
    {
        Assert.False(City.IsValidFor("rome"));
        foreach (var invalid in new[]
        {
            City with { Id = "../kazan" },
            City with { Version = -1 },
            City with { Notes = new string('я', 4001) },
            City with { Saved = ["a", "a"] },
            City with { Saved = [null!] },
            City with { Places = [Hotel, Hotel] },
            City with { Places = [null!] },
            City with { Places = [Hotel with { Day = 366 }] },
            City with { Places = [Hotel with { Note = "a\0b" }] },
            City with { Places = [Hotel with { Kind = "unknown" }] },
            City with { Places = [Hotel with { Rating = 0 }] },
            City with { Places = [Hotel with { Rating = 6 }] },
            City with { Places = [Hotel with { Address = new string('я', 301) }] },
            City with { Places = [Hotel with { Address = "a\0b" }] },
            City with { Places = [Hotel with { Name = "  " }] }
        })
            Assert.False(invalid.IsValidFor(invalid.Id));
    }

    [Fact]
    public void PostgresUsesOwnerScopedKeyAndChecksVersionOnUpdateAndDelete()
    {
        using var db = new SweetHomeDbContext(new DbContextOptionsBuilder<SweetHomeDbContext>()
            .UseNpgsql("Host=localhost;Database=not_connected").Options);
        var entry = db.Trips.Update((City with { Version = 27 }).ToTrip("alice"));
        entry.Entity.Version = 28;
        var key = entry.Metadata.FindPrimaryKey()!;
        Assert.Equal(["UserId", "Id"], key.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.Cascade, Assert.Single(entry.Metadata.GetForeignKeys()).DeleteBehavior);
        Assert.True(entry.Property(trip => trip.Version).Metadata.IsConcurrencyToken);
        Assert.Equal(27, entry.Property(trip => trip.Version).OriginalValue);
    }
}
