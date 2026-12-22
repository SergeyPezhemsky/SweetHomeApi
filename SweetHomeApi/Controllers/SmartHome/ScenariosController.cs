using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using SweetHomeApi.Controllers.SmartHome.Dto;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class ScenariosController(ISmartHomeService smartHomeService, HomeEventWriter events,
    IHomeAssistantService homeAssistantService)
    : SmartHomeController
{
    [HttpGet("scenarios")]
    public async Task<IActionResult> GetScenarios(CancellationToken cancellationToken)
    {
        var userId = UserId;

        var scenarios = await smartHomeService.GetScenariosAsync(userId, cancellationToken);

        return Ok(scenarios.Select(MapToDto));
    }

    [HttpPost("scenarios")]
    public async Task<IActionResult> CreateScenario(
        [FromBody] SmartHomeScenarioDto scenario,
        CancellationToken cancellationToken)
    {
        var userId = UserId;

        var actionsJson = scenario.Actions?.GetRawText() ?? "[]";
        await homeAssistantService.ProcessActionsAsync(userId, DeserializeActions(actionsJson), false, cancellationToken);

        var created = await smartHomeService.CreateScenarioAsync(new SmartHomeScenario
        {
            Id = scenario.Id ?? string.Empty,
            Name = scenario.Name,
            Icon = string.IsNullOrWhiteSpace(scenario.Icon) ? "panel-top" : scenario.Icon,
            ActionsJson = actionsJson,
            CreatedAt = default,
            UpdatedAt = default,
            UserId = userId
        }, userId, cancellationToken);

        return CreatedAtAction(nameof(GetScenarios), new { id = created.Id }, MapToDto(created));
    }

    [HttpPost("scenarios/{scenarioId}/execute")]
    public async Task<IActionResult> ExecuteScenario(
        [FromRoute] string scenarioId,
        CancellationToken cancellationToken)
    {
        var userId = UserId;

        var scenario = await smartHomeService.GetScenarioAsync(scenarioId, userId, cancellationToken);
        if (scenario is null)
            return NotFound();

        await homeAssistantService.ProcessActionsAsync(userId, DeserializeActions(scenario.ActionsJson), true, cancellationToken);

        await events.WriteAsync(
            userId,
            "NEW_EVENT",
            "Scenario commands accepted",
            $"Scenario '{scenario.Name}' commands were accepted.",
            null,
            null,
            new { scenarioId = scenario.Id, scenario.Name },
            cancellationToken);

        return NoContent();
    }

    private static SmartHomeScenarioDto MapToDto(SmartHomeScenario scenario)
    {
        return new SmartHomeScenarioDto
        {
            Id = scenario.Id,
            Name = scenario.Name,
            Icon = scenario.Icon,
            Actions = ParseJsonElement(scenario.ActionsJson),
            CreatedAt = scenario.CreatedAt,
            UpdatedAt = scenario.UpdatedAt
        };
    }
}
