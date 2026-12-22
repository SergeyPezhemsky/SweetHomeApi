using Application.Modules.Auth;
using Microsoft.EntityFrameworkCore;
using Persistance;
using Persistance.Monitoring;

namespace SweetHomeApi.Tests.Monitoring;

public class UserActivityTests
{
    private static readonly DateOnly Today = new(2026, 1, 10);

    [Fact]
    public void CountsEachDayOnceAndSeparatesVisitsByUserAndSection()
    {
        var users = new[] { "alice", "bob", "inactive" }
            .Select(id => new ApplicationUser { Id = id, UserName = id }).AsQueryable();
        var month = new[]
        {
            Activity("alice", -29, "books", 3),
            Activity("alice", 0, "books", 2),
            Activity("alice", 0, "main", 1),
            Activity("bob", -1, "main", 4),
            Activity("bob", -30, "main", 10),
            Activity("inactive", -30, "books", 1),
            Activity("inactive", 1, "main", 1)
        }.AsQueryable().Last30Days(Today);

        var sections = month.ByUserAndSection(users).ToList();
        var visitors = sections.Select(entry => entry.User).Distinct().ToList();
        Assert.Equal(["alice", "bob"], visitors.Select(user => user.Id));
        Assert.Equal(2, visitors[0].ActiveDays);
        Assert.Equal(Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), visitors[0].LastSeenAt);
        Assert.Equal(1, visitors[1].ActiveDays);

        Assert.Equal([
            new UserSectionVisits(visitors[0], "books", 5),
            new UserSectionVisits(visitors[0], "main", 1),
            new UserSectionVisits(visitors[1], "main", 4)
        ], sections);
    }

    [Fact]
    public void PostgreSqlAggregatesActivityBeforeReturningRows()
    {
        using var db = new SweetHomeDbContext(new DbContextOptionsBuilder<SweetHomeDbContext>()
            .UseNpgsql("Host=localhost;Database=not_connected").Options);
        var sql = db.DailySectionActivities.Last30Days(Today).ByUserAndSection(db.Users).ToQueryString();
        Assert.Contains("count(DISTINCT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sum(", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static DailySectionActivity Activity(string id, int offset, string section, long visits) => new()
    {
        UserId = id,
        Section = section,
        Visits = visits,
        Day = Today.AddDays(offset),
        LastSeenAt = Today.AddDays(offset).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
    };
}
