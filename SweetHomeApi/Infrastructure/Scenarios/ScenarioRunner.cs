using System.Text.Json;
using System.Threading.Channels;
using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Persistance;
using SweetHomeApi.Controllers.SmartHome;
using SweetHomeApi.Infrastructure.Realtime;

namespace SweetHomeApi.Infrastructure.Scenarios;

public record ScenarioRunDto(string Id, string? ScenarioId, string Name, string Status, DateTime StartedAt,
    DateTime? FinishedAt, JsonElement Steps, string? Error)
{
    public static ScenarioRunDto From(ScenarioRun run) => new(run.Id, run.ScenarioId, run.Name, run.Status,
        run.StartedAt, run.FinishedAt, JsonSerializer.Deserialize<JsonElement>(run.StepsJson), run.Error);
}

public sealed class ScenarioJob(ScenarioRun run, ScenarioPlan plan)
{
    public ScenarioRun Run { get; } = run;
    public ScenarioPlan Plan { get; } = plan;
    public CancellationTokenSource Stop { get; } = new();
    public TaskCompletionSource<ScenarioRunDto> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<ScenarioRunDto> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class ScenarioRunner(IServiceScopeFactory scopes, ILogger<ScenarioRunner> logger) : BackgroundService
{
    private readonly object gate = new();
    private readonly Dictionary<string, ScenarioJob> active = new();
    private readonly Channel<ScenarioJob> queue = Channel.CreateBounded<ScenarioJob>(16);

    public ScenarioJob? Start(string owner, string? scenarioId, string name, ScenarioPlan plan)
    {
        lock (gate)
        {
            if (active.Count >= 16 || IsActive(owner, scenarioId)) return null;
            var job = new ScenarioJob(new ScenarioRun { UserId = owner, ScenarioId = scenarioId, Name = name }, plan);
            active.Add(job.Run.Id, job);
            if (queue.Writer.TryWrite(job)) return job;
            active.Remove(job.Run.Id);
            job.Stop.Dispose();
            return null;
        }
    }

    public bool IsActive(string owner, string? scenarioId)
    {
        lock (gate) return active.Values.Any(j => j.Run.UserId == owner && j.Run.ScenarioId == scenarioId);
    }

    public bool Cancel(string owner, string runId)
    {
        lock (gate)
        {
            if (!active.TryGetValue(runId, out var job) || job.Run.UserId != owner) return false;
            job.Stop.Cancel();
            return true;
        }
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // The API is deployed as a single instance. Never replay a possibly accepted device command.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SweetHomeDbContext>();
        var abandoned = await db.SmartHomeScenarioRuns.Where(r => r.Status == "running").ToListAsync(cancellationToken);
        foreach (var run in abandoned)
        {
            run.Status = "interrupted";
            run.FinishedAt = DateTime.UtcNow;
            run.Error = "Сервер перезапущен. Проверьте состояние устройств.";
            var steps = JsonSerializer.Deserialize<StepResult[]>(run.StepsJson, JsonSerializerOptions.Web) ?? [];
            run.StepsJson = JsonSerializer.Serialize(steps.Select(s => s.Status == "running"
                ? s with { Status = "interrupted", FinishedAt = run.FinishedAt } : s), JsonSerializerOptions.Web);
        }
        if (abandoned.Count > 0) await db.SaveChangesAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Parallel.ForEachAsync(queue.Reader.ReadAllAsync(stoppingToken),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = stoppingToken }, RunAsync);

    private async ValueTask RunAsync(ScenarioJob job, CancellationToken stoppingToken)
    {
        var run = job.Run;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<SweetHomeDbContext>();
            var realtime = services.GetRequiredService<IHomeRealtimeBroadcaster>();
            var results = new Dictionary<string, StepResult>();
            using var writes = new SemaphoreSlim(1);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Stop.Token);
            async Task Publish(string type)
            {
                await db.SaveChangesAsync(CancellationToken.None);
                await realtime.BroadcastAsync(run.UserId, type, ScenarioRunDto.From(run), CancellationToken.None);
            }
            async Task Report(StepResult step)
            {
                await writes.WaitAsync();
                try
                {
                    results[step.Path] = step;
                    run.StepsJson = JsonSerializer.Serialize(results.Values, JsonSerializerOptions.Web);
                    await Publish("SCENARIO_PROGRESS");
                }
                finally { writes.Release(); }
            }

            db.SmartHomeScenarioRuns.Add(run);
            await Publish("SCENARIO_STARTED");
            job.Started.TrySetResult(ScenarioRunDto.From(run));
            try
            {
                var executor = new ScenarioExecutor(services.GetRequiredService<IHomeAssistantService>(), run.UserId, Report);
                await executor.ExecuteAsync(job.Plan, stop.Token);
                run.Status = "completed";
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                run.Status = stoppingToken.IsCancellationRequested ? "interrupted" : "cancelled";
            }
            catch (Exception ex)
            {
                logger.LogWarning("Scenario run {RunId} failed ({ExceptionType})", run.Id, ex.GetType().Name);
                run.Status = "failed";
                run.Error = ScenarioExecutor.FailureMessage(ex);
            }
            run.FinishedAt = DateTime.UtcNow;
            await Publish("SCENARIO_FINISHED");
            job.Finished.TrySetResult(ScenarioRunDto.From(run));
            var title = run.Status switch
            {
                "completed" => "Сценарий выполнен",
                "failed" => "Ошибка сценария",
                _ => "Сценарий остановлен"
            };
            await services.GetRequiredService<HomeEventWriter>().WriteAsync(run.UserId, "NEW_EVENT", title,
                run.Name, null, null, new { run.ScenarioId, runId = run.Id, run.Status }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unable to record scenario run {RunId}", run.Id);
            if (!job.Started.TrySetException(ex))
                job.Finished.TrySetResult(ScenarioRunDto.From(run) with { Status = "failed", Error = "Не удалось записать результат." });
        }
        finally
        {
            lock (gate) active.Remove(run.Id);
            job.Stop.Dispose();
        }
    }
}
