using Application.Modules.SmartHome;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistance;
using Persistance.Repositories;

namespace SweetHomeApi.Tests.HomeAssistant;

public class LayoutTransactionTests
{
    internal sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SWEETHOME_TEST_POSTGRES")))
                Skip = "Set SWEETHOME_TEST_POSTGRES to run against a disposable PostgreSQL instance.";
        }
    }

    [PostgresFact]
    public async Task DuplicateIdInAnotherAccountRollsBackBothDeletes()
    {
        await using var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable("SWEETHOME_TEST_POSTGRES"));
        await connection.OpenAsync();
        await using var db = new SweetHomeDbContext(new DbContextOptionsBuilder<SweetHomeDbContext>()
            .UseNpgsql(connection).Options);
        await db.Database.ExecuteSqlRawAsync("""
            SET search_path = pg_temp;
            CREATE TEMP TABLE "SmartHomeRooms" (
                "Id" text PRIMARY KEY, "UserId" text, "Name" text, "Order" int, "Icon" text, "Hide" boolean);
            CREATE TEMP TABLE "SmartHomeWidgets" (
                "Id" text PRIMARY KEY, "UserId" text, "EntityId" text, "Name" text, "Icon" text, "Order" int,
                "Hide" boolean, "RoomId" text, "Size" int, "Type" text, "SettingsJson" text);
            INSERT INTO "SmartHomeRooms" ("Id","UserId") VALUES ('previous','owner'), ('occupied','other');
            INSERT INTO "SmartHomeWidgets" ("Id","RoomId","UserId") VALUES ('widget','previous','owner');
            """);
        var replacement = new SmartHomeLayout
        {
            Rooms = [new() { Id = "occupied", Name = "Room", UserId = "owner", Icon = "", Hide = false, Order = 0 }],
            Widgets = []
        };
        var repository = new SmartHomeRepository(db);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() =>
            repository.ReplaceLayoutAsync(replacement, "owner", default));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        Assert.True(await db.SmartHomeRooms.AnyAsync(room => room.Id == "previous"));
        Assert.True(await db.SmartHomeWidgets.AnyAsync(widget => widget.Id == "widget"));
        Assert.True(await db.SmartHomeRooms.AnyAsync(room => room.Id == "occupied" && room.UserId == "other"));
    }
}
