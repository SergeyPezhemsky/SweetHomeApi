using System.Text.Json;
using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SweetHomeApi.Controllers.SmartHome.Dto;
using SweetHomeApi.Infrastructure.Realtime;
using SweetHomeApi.Infrastructure.Scenarios;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class ScenariosController(ISmartHomeRepository store, IHomeAssistantService devices, IHomeAccess access,
    ScenarioRunner runner, IHomeRealtimeBroadcaster realtime) : SmartHomeController
{
    [HttpGet("scenarios")]
    public async Task<IActionResult> GetScenarios(CancellationToken token) =>
        Ok((await store.GetScenariosAsync(UserId, token)).Select(Map));

    [HttpGet("scenarios/{scenarioId}")]
    public async Task<IActionResult> GetScenario(string scenarioId, CancellationToken token) =>
        await store.GetScenarioAsync(scenarioId, UserId, token) is { } item ? Ok(Map(item)) : NotFound();

    [HttpPost("scenarios")]
    public async Task<IActionResult> CreateScenario(SmartHomeScenarioDto dto, CancellationToken token)
    {
        var plan = await Prepare(dto, token);
        var now = DateTime.UtcNow;
        var scenario = new SmartHomeScenario
        {
            Id = string.IsNullOrWhiteSpace(dto.Id) ? Guid.NewGuid().ToString() : dto.Id,
            Name = dto.Name.Trim(), Icon = Icon(dto), Pinned = dto.Pinned, UserId = UserId,
            ActionsJson = plan.Serialize(), CreatedAt = now, UpdatedAt = now
        };
        try { await store.AddScenarioAsync(scenario, token); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Этот идентификатор уже занят." });
        }
        await Changed(scenario.Id, token);
        return CreatedAtAction(nameof(GetScenario), new { scenarioId = scenario.Id }, Map(scenario));
    }

    [HttpPut("scenarios/{scenarioId}")]
    public async Task<IActionResult> UpdateScenario(string scenarioId, SmartHomeScenarioDto dto, CancellationToken token)
    {
        var scenario = await store.GetScenarioAsync(scenarioId, UserId, token);
        if (scenario is null) return NotFound();
        var plan = await Prepare(dto, token);
        scenario.Name = dto.Name.Trim();
        scenario.Icon = Icon(dto);
        scenario.Pinned = dto.Pinned;
        scenario.ActionsJson = plan.Serialize();
        await store.SaveScenarioAsync(scenario, token);
        await Changed(scenario.Id, token);
        return Ok(Map(scenario));
    }

    [HttpDelete("scenarios/{scenarioId}")]
    public async Task<IActionResult> DeleteScenario(string scenarioId, CancellationToken token)
    {
        if (runner.IsActive(UserId, scenarioId)) return Busy();
        if (!await store.DeleteScenarioAsync(scenarioId, UserId, token)) return NotFound();
        await Changed(scenarioId, token);
        return NoContent();
    }

    [HttpPost("scenarios/validate")]
    public async Task<IActionResult> ValidateScenario(SmartHomeScenarioDto dto, CancellationToken token)
    {
        await Prepare(dto, token);
        return NoContent();
    }

    [HttpPost("scenarios/test")]
    public async Task<IActionResult> TestScenario(SmartHomeScenarioDto dto, CancellationToken token)
    {
        var plan = await Prepare(dto, token);
        return await Launch(null, dto.Name.Trim(), plan, false, token);
    }

    [HttpPost("scenarios/{scenarioId}/runs")]
    public Task<IActionResult> StartScenario(string scenarioId, CancellationToken token) => Start(scenarioId, false, token);

    [HttpPost("scenarios/{scenarioId}/execute")]
    public Task<IActionResult> ExecuteScenario(string scenarioId, CancellationToken token) => Start(scenarioId, true, token);

    [HttpGet("scenario-runs")]
    public async Task<IActionResult> History([FromQuery] string? scenarioId, CancellationToken token)
    {
        if (scenarioId != null && await store.GetScenarioAsync(scenarioId, UserId, token) is null) return NotFound();
        return Ok((await store.GetScenarioRunsAsync(UserId, scenarioId, token)).Select(ScenarioRunDto.From));
    }

    [HttpPost("scenario-runs/{runId}/stop")]
    public IActionResult Stop(string runId) => runner.Cancel(UserId, runId) ? Accepted() : NotFound();

    private async Task<IActionResult> Start(string id, bool wait, CancellationToken token)
    {
        var scenario = await store.GetScenarioAsync(id, UserId, token);
        if (scenario is null) return NotFound();
        var plan = await ScenarioPlan.ValidateAsync(scenario.ActionsJson, UserId, devices, access, token);
        return await Launch(id, scenario.Name, plan, wait, token);
    }

    private async Task<IActionResult> Launch(string? id, string name, ScenarioPlan plan, bool wait, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var job = runner.Start(UserId, id, name, plan);
        if (job is null) return Busy();
        var start = await job.Started.Task.WaitAsync(token);
        if (!wait) return Accepted(start);
        var result = await job.Finished.Task.WaitAsync(token);
        return result.Status switch
        {
            "completed" => NoContent(),
            "cancelled" => Conflict(result),
            _ => StatusCode(502, result)
        };
    }

    private Task<ScenarioPlan> Prepare(SmartHomeScenarioDto dto, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(dto.Name) || dto.Name.Trim().Length > 100 || dto.Icon?.Length > 64)
            throw new HomeAssistantActionException("Укажите название до 100 символов и значок до 64 символов.");
        return ScenarioPlan.ValidateAsync(dto.Actions?.GetRawText() ?? "[]", UserId, devices, access, token);
    }

    private Task Changed(string id, CancellationToken token) =>
        realtime.BroadcastAsync(UserId, "SCENARIOS_CHANGED", new { scenarioId = id }, token);

    private ConflictObjectResult Busy() => Conflict(new { message = "Сценарий уже запущен или все исполнители заняты." });
    private static string Icon(SmartHomeScenarioDto dto) => string.IsNullOrWhiteSpace(dto.Icon) ? "play_circle" : dto.Icon;

    private static SmartHomeScenarioDto Map(SmartHomeScenario scenario) => new()
    {
        Id = scenario.Id, Name = scenario.Name, Icon = scenario.Icon, Pinned = scenario.Pinned,
        Actions = ParseJsonElement(scenario.ActionsJson), CreatedAt = scenario.CreatedAt, UpdatedAt = scenario.UpdatedAt
    };
}
