using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Mvc;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class HomeEventsController(ISmartHomeService smartHomeService) : SmartHomeController
{
    [HttpGet("events")]
    public async Task<IActionResult> GetEvents([FromQuery] int take = 100, CancellationToken cancellationToken = default)
    {
        var events = await smartHomeService.GetEventsAsync(UserId, take, cancellationToken);
        return Ok(events.Select(HomeEventWriter.MapToDto));
    }
}
