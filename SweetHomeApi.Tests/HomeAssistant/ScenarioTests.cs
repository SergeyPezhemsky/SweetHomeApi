using System.Security.Claims;
using System.Text.Json;
using Application.Modules.Auth;
using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Persistance;
using Persistance.Repositories;
using SweetHomeApi.Controllers.SmartHome;
using SweetHomeApi.Controllers.SmartHome.Dto;
using SweetHomeApi.Infrastructure.HomeAssistant;
using SweetHomeApi.Infrastructure.Realtime;
using SweetHomeApi.Infrastructure.Scenarios;

namespace SweetHomeApi.Tests.HomeAssistant;

public class ScenarioTests
{
    private readonly DeviceCommandTests.Devices devices = new();
    private readonly HomeAccess access = new(Options.Create(new HomeAssistantOptions
    {
        UserEntities = new() { ["owner"] = ["light.desk", "cover.window"] }
    }));
    private const string Command = """{"entityId":"light.desk","action":"turn_on"}""";
    private HomeAssistantService Ha => new(devices, access);
    private Task<ScenarioPlan> Plan(string json) => ScenarioPlan.ValidateAsync(json, "owner", Ha, access, default);

    [Fact]
    public async Task ValidatesInactiveBranchesAndRejectsBadTypesBeforeSending()
    {
        await Assert.ThrowsAsync<HomeAccessDeniedException>(() => Plan($$$"""
            [{{{Command}}},{"kind":"if","entityId":"light.desk","state":"off","steps":[{{{Command}}}],
              "otherwise":[{"entityId":"switch.private","action":"turnOn"}]}]
            """));
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan($"[{Command},{{\"kind\":\"delay\",\"seconds\":0}}]"));
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan("[]"));
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan($"[{Command},{{\"kind\":\"unknown\"}}]"));
        Assert.Empty(devices.Calls);
    }

    [Fact]
    public async Task RejectsExcessiveDepthSizeAndParallelism()
    {
        var nested = Command;
        for (var level = 0; level < 4; level++)
            nested = $$"""{"kind":"if","entityId":"light.desk","state":"off","steps":[{{{nested}}}]}""";
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan($"[{nested}]"));
        var many = string.Join(",", Enumerable.Repeat(Command, 65));
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan($"[{many}]"));
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Plan($$"""[{"kind":"parallel","steps":[{{{Command}}}]}]"""));
        Assert.Empty(devices.Calls);
    }

    [Fact]
    public async Task BranchesWaitAndParallelStepsKeepIndividualResults()
    {
        var plan = await Plan($$$"""
            [{"kind":"if","entityId":"light.desk","state":"on","steps":[{{{Command}}}],
              "otherwise":[{"kind":"parallel","steps":[{{{Command}}},
                {"kind":"wait","entityId":"light.desk","state":"off","seconds":1}]}]},
             {"entityId":"light.desk","action":"turnOff"}]
            """);
        var results = new List<StepResult>();
        await new ScenarioExecutor(Ha, "owner", r => { results.Add(r); return Task.CompletedTask; })
            .ExecuteAsync(await Plan(plan.Serialize()), default);
        Assert.Equal(["turn_on", "turn_off"], devices.Calls.Select(c => c.Service));
        Assert.Contains(results, r => r.Condition == false);
        Assert.Contains(results, r => r.Kind == "wait" && r.Status == "completed");
        Assert.Equal(5, results.Select(r => r.Path).Distinct().Count());
    }

    [Fact]
    public async Task TimeoutDoesNotSendNextCommand()
    {
        var plan = await Plan($$$"""
            [{{{Command}}},{"kind":"wait","entityId":"light.desk","state":"on","seconds":1},{{{Command}}}]
            """);
        var results = new List<StepResult>();
        await Assert.ThrowsAsync<TimeoutException>(() => new ScenarioExecutor(Ha, "owner",
            r => { results.Add(r); return Task.CompletedTask; }).ExecuteAsync(plan, default));
        Assert.Single(devices.Calls);
        Assert.Equal("failed", results.Last().Status);
    }

    [LayoutTransactionTests.PostgresFact]
    public async Task MigratesAndRunsOwnerScopedScenarios()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SWEETHOME_TEST_POSTGRES"));
        var schema = "scenario_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin);
        await create.ExecuteNonQueryAsync();
        connection.SearchPath = schema;
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<SweetHomeDbContext>(o => o.UseNpgsql(connection.ConnectionString));
            services.AddScoped<ISmartHomeRepository, SmartHomeRepository>();
            services.AddScoped<ISmartHomeService, SmartHomeService>();
            services.AddScoped<HomeEventWriter>();
            services.AddSingleton<IHomeAssistantService>(Ha);
            services.AddSingleton<IHomeAccess>(access);
            services.AddSingleton<HomeStateCache>();
            services.AddSingleton<IHomeRealtimeBroadcaster, HomeRealtimeBroadcaster>();
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SweetHomeDbContext>();
            await db.Database.MigrateAsync();
            // The existing application startup guard supplies the journal table.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "SmartHomeEvents" ("Id" text PRIMARY KEY, "UserId" text, "Type" text,
                    "Title" text, "Message" text, "RoomId" text, "EntityId" text, "PayloadJson" text, "CreatedAt" timestamptz)
                """);
            db.Users.Add(new ApplicationUser { Id = "owner" });
            var unfinished = new ScenarioRun
            {
                UserId = "owner", Name = "Старый запуск",
                StepsJson = JsonSerializer.Serialize(new[] {
                    new StepResult("1", "command", "Стол", "turnOn", null, "running", DateTime.UtcNow)
                }, JsonSerializerOptions.Web)
            };
            db.SmartHomeScenarioRuns.Add(unfinished);
            await db.SaveChangesAsync();
            using var runner = new ScenarioRunner(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<ScenarioRunner>.Instance);
            await runner.StartAsync(default);
            var recovered = await db.SmartHomeScenarioRuns.AsNoTracking().SingleAsync();
            Assert.Equal("interrupted", recovered.Status);
            Assert.Equal("interrupted", ScenarioRunDto.From(recovered).Steps[0].GetProperty("status").GetString());
            Assert.Empty(devices.Calls);
            ScenariosController Controller(string user) => new(new SmartHomeRepository(db), Ha, access, runner,
                provider.GetRequiredService<IHomeRealtimeBroadcaster>())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)]))
                }}
            };

            var owner = Controller("owner");
            var guest = Controller("guest");
            var dto = new SmartHomeScenarioDto { Name = "Кино", Actions = JsonSerializer.Deserialize<JsonElement>($"[{Command}]") };
            var saved = Assert.IsType<CreatedAtActionResult>(await owner.CreateScenario(dto, default));
            var id = Assert.IsType<SmartHomeScenarioDto>(saved.Value).Id!;
            Assert.IsType<NotFoundResult>(await guest.UpdateScenario(id, dto, default));
            Assert.IsType<NotFoundResult>(await guest.StartScenario(id, default));
            Assert.IsType<NotFoundResult>(await guest.DeleteScenario(id, default));
            Assert.IsType<NoContentResult>(await owner.ExecuteScenario(id, default));
            Assert.Single(devices.Calls);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (runner.IsActive("owner", id)) await Task.Delay(20, limit.Token);
            dto.Pinned = true;
            dto.Actions = JsonSerializer.Deserialize<JsonElement>($"[{{\"kind\":\"delay\",\"seconds\":60}},{Command}]");
            Assert.IsType<OkObjectResult>(await owner.UpdateScenario(id, dto, default));
            Assert.True(await db.SmartHomeScenarios.AsNoTracking().AnyAsync(s => s.Id == id && s.Pinned));
            var started = Assert.IsType<AcceptedResult>(await owner.StartScenario(id, limit.Token));
            var run = Assert.IsType<ScenarioRunDto>(started.Value);
            Assert.IsType<ConflictObjectResult>(await owner.StartScenario(id, limit.Token));
            Assert.IsType<NotFoundResult>(guest.Stop(run.Id));
            Assert.IsType<AcceptedResult>(owner.Stop(run.Id));
            while (runner.IsActive("owner", id)) await Task.Delay(20, limit.Token);
            Assert.Single(devices.Calls);
            var history = await new SmartHomeRepository(db).GetScenarioRunsAsync("owner", id, default);
            Assert.Equal(["cancelled", "completed"], history.Select(r => r.Status));
            Assert.Empty(await new SmartHomeRepository(db).GetScenarioRunsAsync("guest", null, default));
            var draft = new SmartHomeScenarioDto
            {
                Id = id, Name = "Черновик", Actions = JsonSerializer.Deserialize<JsonElement>($"[{Command}]")
            };
            Assert.IsType<NoContentResult>(await owner.ValidateScenario(draft, limit.Token));
            Assert.Single(devices.Calls);
            var test = Assert.IsType<AcceptedResult>(await owner.TestScenario(draft, limit.Token));
            Assert.Null(Assert.IsType<ScenarioRunDto>(test.Value).ScenarioId);
            while (runner.IsActive("owner", null)) await Task.Delay(20, limit.Token);
            Assert.Equal(2, devices.Calls.Count);
            Assert.Equal("Кино", (await db.SmartHomeScenarios.AsNoTracking().SingleAsync()).Name);
            Assert.IsType<NoContentResult>(await owner.DeleteScenario(id, default));
            Assert.Equal(4, (await new SmartHomeRepository(db).GetScenarioRunsAsync("owner", null, default)).Count);
            await runner.StopAsync(default);
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
