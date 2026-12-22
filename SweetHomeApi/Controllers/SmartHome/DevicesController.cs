using Application.Modules.HomeAssistant;
using Microsoft.AspNetCore.Mvc;
using SweetHomeApi.Controllers.SmartHome.Dto;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class DevicesController(IHomeAssistantService devices, HomeEventWriter events) : SmartHomeController
{
    [HttpGet("widget-catalog")]
    public async Task<IActionResult> GetWidgetCatalog(CancellationToken cancellationToken) =>
        Ok(await devices.GetWidgetCatalogAsync(UserId, cancellationToken));

    [HttpPost("widgets/{entityId}/command")]
    public Task<IActionResult> ExecuteWidgetCommand(string entityId, [FromBody] HomeAssistantCommandDto command,
        CancellationToken cancellationToken) =>
        ExecuteHomeAssistantAction(new() { EntityId = entityId, Action = command.Action, Value = command.Value }, cancellationToken);

    [HttpPost("actions")]
    public async Task<IActionResult> ExecuteHomeAssistantAction([FromBody] HomeAssistantActionDto action,
        CancellationToken cancellationToken)
    {
        var request = new HomeAssistantActionRequest
        {
            EntityId = action.EntityId, Action = action.Action, Value = action.Value
        };
        await devices.ProcessActionsAsync(UserId, [request], true, cancellationToken);
        await events.WriteAsync(UserId, "COMMAND_ACCEPTED", "Command accepted",
            $"Action '{action.Action}' was accepted for '{action.EntityId}'.",
            action.EntityId, null, request, cancellationToken);
        return NoContent();
    }
}
