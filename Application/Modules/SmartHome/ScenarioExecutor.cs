using System.Text.Json;
using Application.Modules.HomeAssistant;

namespace Application.Modules.SmartHome;

public record StepResult(string Path, string Kind, string Label, string? Action, JsonElement? Value,
    string Status, DateTime StartedAt, DateTime? FinishedAt = null, string? Error = null, bool? Condition = null);

public sealed class ScenarioExecutor(IHomeAssistantService ha, string userId, Func<StepResult, Task> report)
{
    public Task ExecuteAsync(ScenarioPlan plan, CancellationToken token) => Sequence(plan.Steps, token);

    private async Task Sequence(IEnumerable<ScenarioStep> steps, CancellationToken token)
    {
        foreach (var step in steps) await ExecuteStep(step, token);
    }

    private async Task ExecuteStep(ScenarioStep step, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new StepResult(step.Path, step.Kind, step.Label, step.Action, step.Value, "running", DateTime.UtcNow);
        await report(result);
        try
        {
            token.ThrowIfCancellationRequested();
            switch (step.Kind)
            {
                case "command":
                    await ha.ProcessActionsAsync(userId, [step.Command()], true, token);
                    break;
                case "delay":
                    await Task.Delay(TimeSpan.FromSeconds(step.Seconds!.Value), token);
                    break;
                case "wait":
                    await WaitForState(step, token);
                    break;
                case "if":
                    var actual = await ha.ReadStateAsync(userId, step.EntityId!, token);
                    if (actual is null) throw new HomeAssistantActionException("Устройство отсутствует.");
                    result = result with { Condition = actual == step.State };
                    await Sequence(actual == step.State ? step.Steps! : step.Otherwise ?? [], token);
                    break;
                case "parallel":
                    // Already dispatched branches settle before the enclosing sequence continues.
                    await Task.WhenAll(step.Steps!.Select(s => ExecuteStep(s, token)));
                    break;
            }
        }
        catch (Exception ex)
        {
            var stopped = ex is OperationCanceledException && token.IsCancellationRequested;
            await report(result with
            {
                Status = stopped ? "cancelled" : "failed", FinishedAt = DateTime.UtcNow,
                Error = stopped ? null : FailureMessage(ex)
            });
            throw;
        }
        await report(result with { Status = step.Kind == "command" ? "accepted" : "completed", FinishedAt = DateTime.UtcNow });
    }

    private async Task WaitForState(ScenarioStep step, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(step.Seconds!.Value));
        try
        {
            while (await ha.ReadStateAsync(userId, step.EntityId!, limit.Token) != step.State)
                await Task.Delay(500, limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    public static string FailureMessage(Exception error) => error switch
    {
        TimeoutException => "Время ожидания состояния истекло.",
        HomeAccessDeniedException => "Нет доступа к устройству.",
        HomeAssistantActionException => "Устройство или действие больше недоступно.",
        OperationCanceledException => "Home Assistant не ответил вовремя.",
        _ => "Не удалось выполнить шаг. Проверьте подключение к Home Assistant."
    };
}
