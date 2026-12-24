using System.Text.Json;
using Application.Modules.HomeAssistant;
using Microsoft.Extensions.Options;
using SweetHomeApi.Infrastructure.HomeAssistant;

namespace SweetHomeApi.Tests.HomeAssistant;

public class DeviceCommandTests
{
    private readonly Devices client = new();
    private readonly HomeAccess policy = new(Options.Create(new HomeAssistantOptions
    {
        UserEntities = new() { ["owner"] = ["light.desk", "cover.window", "climate.room"] }
    }));

    private HomeAssistantService Service => new(client, access: policy);
    private static HomeAssistantActionRequest Action(string id, string action, object? value = null) =>
        new() { EntityId = id, Action = action, Value = JsonSerializer.SerializeToElement(value) };

    [Fact]
    public async Task GrantsFilterCatalogAndPreventPartialExecution()
    {
        Assert.Empty(await Service.GetWidgetCatalogAsync("guest", default));
        Assert.Equal(3, (await Service.GetWidgetCatalogAsync("owner", default)).Count);
        await Assert.ThrowsAsync<HomeAccessDeniedException>(() => Service.ProcessActionsAsync("owner",
            [Action("light.desk", "toggle"), Action("switch.private", "turnOn")], true, default));
        Assert.Empty(client.Calls);
    }

    [Theory]
    [InlineData("cover.window", "position", "101")]
    [InlineData("cover.window", "position", "NaN")]
    [InlineData("cover.window", "open", "0")]
    [InlineData("light.desk", "brightness", "3.5")]
    [InlineData("light.desk", "color", "#1122")]
    [InlineData("climate.room", "setTemperature", "40")]
    [InlineData("light.desk,light.other", "toggle", "")]
    public async Task InvalidStepRejectsEntireSequence(string id, string action, string value)
    {
        await Assert.ThrowsAsync<HomeAssistantActionException>(() => Service.ProcessActionsAsync("owner",
            [Action("light.desk", "toggle"), Action(id, action, value)], true, default));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task CatalogMatchesCommandsAndValidationDoesNotSend()
    {
        var catalog = await Service.GetWidgetCatalogAsync("owner", default);
        Assert.Contains("color", catalog.Single(w => w.Id == "light.desk").Capabilities);
        Assert.Equal("position", Assert.Single(catalog.Single(w => w.Id == "cover.window").Controls).Action);
        HomeAssistantActionRequest[] actions = [Action("light.desk", "turn_on"), Action("light.desk", "color", "#ff8020")];
        await Service.ProcessActionsAsync("owner", actions, false, default);
        Assert.Empty(client.Calls);
        await Service.ProcessActionsAsync("owner", actions, true, default);
        Assert.Equal("turn_on", client.Calls[0].Service);
        Assert.Equal([255, 128, 32], Assert.IsType<int[]>(client.Calls[1].Data["rgb_color"]));
    }

    internal sealed class Devices : IHomeAssistantClient
    {
        public readonly List<(string Service, IReadOnlyDictionary<string, object?> Data)> Calls = [];
        private static HomeAssistantEntityState State(string id, string attributes) => new()
        {
            EntityId = id, State = "off", LastChanged = default, LastUpdated = default,
            Attributes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(attributes)!
        };

        private readonly HomeAssistantEntityState[] states =
        [
            State("light.desk", """{"supported_color_modes":["rgb"]}"""),
            State("cover.window", """{"supported_features":4}"""),
            State("climate.room", """{"min_temp":16,"max_temp":30}"""),
            State("switch.private", "{}")
        ];

        public Task<IReadOnlyList<HomeAssistantEntityState>> GetStatesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<HomeAssistantEntityState>>(states);

        public Task<HomeAssistantEntityState?> GetStateAsync(string id, CancellationToken token) =>
            Task.FromResult(states.SingleOrDefault(state => state.EntityId == id));

        public Task CallServiceAsync(string domain, string service, IReadOnlyDictionary<string, object?> data, CancellationToken token)
        {
            Calls.Add((service, data));
            return Task.CompletedTask;
        }
    }
}
