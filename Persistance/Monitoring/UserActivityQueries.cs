using Application.Modules.Auth;

namespace Persistance.Monitoring;

public sealed record UserActivity(string Id, string? Name, int ActiveDays, DateTime LastSeenAt);
public sealed record UserSectionVisits(UserActivity User, string Section, long Visits);

public static class UserActivityQueries
{
    public static IQueryable<DailySectionActivity> Last30Days(
        this IQueryable<DailySectionActivity> activities, DateOnly today)
    {
        var firstDay = today.AddDays(-29);
        return activities.Where(activity => activity.Day >= firstDay && activity.Day <= today);
    }

    public static IQueryable<UserSectionVisits> ByUserAndSection(
        this IQueryable<DailySectionActivity> activities, IQueryable<ApplicationUser> users)
    {
        var visitors = activities.GroupBy(activity => activity.UserId)
            .Select(group => new
            {
                UserId = group.Key,
                ActiveDays = group.Select(activity => activity.Day).Distinct().Count(),
                LastSeenAt = group.Max(activity => activity.LastSeenAt)
            });
        var sections = activities.GroupBy(activity => new { activity.UserId, activity.Section })
            .Select(group => new
            {
                group.Key.UserId, group.Key.Section,
                Visits = group.Sum(activity => activity.Visits)
            });

        return from visitor in visitors
               join user in users on visitor.UserId equals user.Id
               join section in sections on visitor.UserId equals section.UserId
               orderby visitor.LastSeenAt descending, visitor.UserId, section.Visits descending, section.Section
               select new UserSectionVisits(
                   new UserActivity(user.Id, user.UserName, visitor.ActiveDays, visitor.LastSeenAt),
                   section.Section, section.Visits);
    }
}
