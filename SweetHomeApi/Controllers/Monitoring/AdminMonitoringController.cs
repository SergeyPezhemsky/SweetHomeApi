using Application.Modules.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Persistance;
using Persistance.Monitoring;
using SweetHomeApi.Infrastructure.Monitoring;

namespace SweetHomeApi.Controllers.Monitoring;

[ApiController]
[Authorize]
[Route("api/Admin/Monitoring")]
public sealed class AdminMonitoringController(SweetHomeDbContext db, UserManager<ApplicationUser> users)
    : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetMonitoring(CancellationToken cancellationToken)
    {
        if (await users.GetUserAsync(User) is not { IsAdmin: true, ApprovalStatus: ApprovalStatus.Approved })
            return Forbid();

        var now = DateTime.UtcNow;
        var today = MonitoringCalendar.Day(now);
        var month = db.DailySectionActivities.Last30Days(today);
        var sectionVisits = await month.ByUserAndSection(db.Users).ToListAsync(cancellationToken);
        var activeMonth = sectionVisits.GroupBy(entry => entry.User).Select(group => new
        {
            group.Key.Id, group.Key.Name, group.Key.ActiveDays, group.Key.LastSeenAt,
            Visits = group.Sum(entry => entry.Visits),
            Sections = group.Select(entry => new { entry.Section, entry.Visits })
        }).ToList();
        var activeToday = activeMonth
            .Where(user => MonitoringCalendar.Day(user.LastSeenAt) == today)
            .Select(user => new { user.Id, user.Name, user.LastSeenAt })
            .ToList();

        var sections = sectionVisits.GroupBy(entry => entry.Section)
            .Select(section => new
            {
                Section = section.Key,
                Users = section.Count(),
                Visits = section.Sum(entry => entry.Visits)
            })
            .OrderByDescending(section => section.Users)
            .ThenByDescending(section => section.Visits)
            .ThenBy(section => section.Section);

        var errors = await db.ApiFailures.AsNoTracking()
            .OrderByDescending(failure => failure.OccurredAt)
            .ThenByDescending(failure => failure.Id)
            .Take(50)
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            day = today, updatedAt = now, dau = activeToday.Count, mau = activeMonth.Count,
            sections, activeToday, activeMonth, errors
        });
    }
}
