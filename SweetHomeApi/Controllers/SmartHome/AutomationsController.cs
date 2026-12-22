using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using SweetHomeApi.Controllers.SmartHome.Dto;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class AutomationsController(ISmartHomeService smartHomeService, HomeEventWriter events,
    IHomeAssistantService homeAssistantService)
    : SmartHomeController
{
    [HttpGet("automations")]
    public async Task<IActionResult> GetAutomations(CancellationToken cancellationToken)
    {
        var userId = UserId;

        var automations = await smartHomeService.GetAutomationsAsync(userId, cancellationToken);

        return Ok(automations.Select(MapToDto));
    }

    [HttpPost("automations")]
    public async Task<IActionResult> CreateAutomation(
        [FromBody] SmartHomeAutomationDto automation,
        CancellationToken cancellationToken)
    {
        var userId = UserId;

        var model = await ValidateAsync(automation, userId, cancellationToken);

        var created = await smartHomeService.CreateAutomationAsync(model, userId, cancellationToken);

        return CreatedAtAction(nameof(GetAutomations), new { id = created.Id }, MapToDto(created));
    }

    [HttpPut("automations/{automationId}")]
    public async Task<IActionResult> UpdateAutomation(
        [FromRoute] string automationId,
        [FromBody] SmartHomeAutomationDto automation,
        CancellationToken cancellationToken)
    {
        var userId = UserId;

        automation.Id = automationId;
        var model = await ValidateAsync(automation, userId, cancellationToken);

        var updated = await smartHomeService.UpdateAutomationAsync(model, userId, cancellationToken);
        if (updated is null)
            return NotFound();

        await events.WriteAsync(
            userId,
            "NEW_EVENT",
            "Automation updated",
            $"Automation '{updated.Name}' was updated.",
            null,
            null,
            new { automationId = updated.Id, updated.Name, updated.Enabled },
            cancellationToken);

        return Ok(MapToDto(updated));
    }

    private static SmartHomeAutomationDto MapToDto(SmartHomeAutomation automation)
    {
        return new SmartHomeAutomationDto
        {
            Id = automation.Id,
            Name = automation.Name,
            Enabled = automation.Enabled,
            Trigger = ParseJsonElement(automation.TriggerJson),
            Conditions = ParseJsonElement(automation.ConditionsJson),
            Actions = ParseJsonElement(automation.ActionsJson),
            CreatedAt = automation.CreatedAt,
            UpdatedAt = automation.UpdatedAt,
            LastExecutedAt = automation.LastExecutedAt
        };
    }
    private async Task<SmartHomeAutomation> ValidateAsync(SmartHomeAutomationDto automation,
        string userId, CancellationToken cancellationToken)
    {
        if (automation.Trigger is not { ValueKind: JsonValueKind.Object } trigger || !trigger.EnumerateObject().Any() ||
            automation.Conditions is { ValueKind: not JsonValueKind.Array })
            throw new HomeAssistantActionException("Expected a trigger object and a conditions array.");

        var actionsJson = automation.Actions?.GetRawText() ?? "[]";
        await homeAssistantService.ProcessActionsAsync(userId, DeserializeActions(actionsJson), false, cancellationToken);
        return new SmartHomeAutomation
        {
            Id = automation.Id ?? string.Empty,
            Name = automation.Name,
            Enabled = automation.Enabled,
            TriggerJson = trigger.GetRawText(),
            ConditionsJson = automation.Conditions?.GetRawText() ?? "[]",
            ActionsJson = actionsJson,
            CreatedAt = default,
            UpdatedAt = default,
            UserId = userId
        };
    }
}
