using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Persistance;
using SweetHomeApi.Controllers.Trips;

namespace SweetHomeApi.Tests.Trips;

public class TripTests
{
    private static readonly TripPlaceDto Hotel = new("stay", "Отель", "hotel", "У метро", 0);
    private static readonly TripDto City = new("kazan", "Казань", "Россия", 0, "Два дня",
        ["kremlin", "kaban"], [Hotel, new("park", "Парк", "sight", "", 2)]);

    [Fact]
    public void SavesGuideIdsAndCustomPlacesInOriginalOrderForAuthenticatedUser()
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
            City with { Places = [Hotel with { Kind = "other" }] },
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
