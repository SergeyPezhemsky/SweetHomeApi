using System.Globalization;
using System.Text.Json;

namespace Application.Modules.HomeAssistant;

public static class DeviceCatalog
{
    private sealed record Command(string Action, string Service, HomeAssistantWidgetControl? Control = null,
        string? Field = null);

    private sealed record Device(string Icon, string Display, params Command[] Commands);

    private static Command Button(string action, string service, string label) =>
        new(action, service, new() { Type = "button", Action = action, Label = label });

    private static Command Slider(string action, string service, string field, string label, double max,
        double step = 1, string? unit = null) =>
        new(action, service, new()
        {
            Type = "slider", Action = action, Label = label, Min = 0, Max = max, Step = step, Unit = unit
        }, field);

    private static readonly Command[] SwitchCommands =
    [
        new("turnOn", "turn_on"), new("turnOff", "turn_off"),
        new("toggle", "toggle", new() { Type = "toggle", Action = "toggle", Label = "Toggle" })
    ];

    private static readonly Dictionary<string, Func<HomeAssistantEntityState, Device>> Handlers = new()
    {
        ["light"] = Light,
        ["switch"] = _ => new("toggle-right", "toggle", SwitchCommands),
        ["sensor"] = _ => new("activity", "value"),
        ["binary_sensor"] = _ => new("circle-dot", "status"),
        ["climate"] = Climate,
        ["cover"] = Cover,
        ["scene"] = _ => new("panel-top", "actionButton", Button("activate", "turn_on", "Activate")),
        ["script"] = _ => new("scroll-text", "actionButton", Button("run", "turn_on", "Run")),
        ["media_player"] = MediaPlayer
    };

    private static Device Light(HomeAssistantEntityState state)
    {
        var commands = SwitchCommands.ToList();
        if (state.Attributes.TryGetValue("supported_color_modes", out var modes) && modes.ValueKind == JsonValueKind.Array)
        {
            var names = modes.EnumerateArray().Where(mode => mode.ValueKind == JsonValueKind.String)
                .Select(mode => mode.GetString()).ToArray();
            var color = names.Any(name => name is "hs" or "rgb" or "rgbw" or "rgbww" or "xy");
            if (color || names.Any(name => name is "brightness" or "color_temp" or "white"))
                commands.Add(Slider("brightness", "turn_on", "brightness", "Brightness", 255));
            if (color)
                commands.Add(new("color", "turn_on", new() { Type = "colorPicker", Action = "color", Label = "Color" }, "rgb_color"));
        }
        return new("lightbulb", "toggleSlider", commands.ToArray());
    }

    private static Device Climate(HomeAssistantEntityState state)
    {
        if (Number(state, "supported_features") is double mask && ((int)mask & 1) == 0)
            return new("thermometer", "thermostat");
        var control = new HomeAssistantWidgetControl
        {
            Type = "stepper", Action = "setTemperature", Label = "Temperature",
            Min = Number(state, "min_temp"), Max = Number(state, "max_temp"),
            Step = Number(state, "target_temp_step") ?? 0.5, Unit = Text(state, "temperature_unit")
        };
        return new("thermometer", "thermostat", new Command(control.Action, "set_temperature", control, "temperature"));
    }

    private static Device Cover(HomeAssistantEntityState state)
    {
        var commands = new List<Command>();
        var features = (int?)Number(state, "supported_features");
        if (features is null || (features & 1) != 0) commands.Add(Button("open", "open_cover", "Open"));
        if (features is null || (features & 2) != 0) commands.Add(Button("close", "close_cover", "Close"));
        if (features is null || (features & 8) != 0) commands.Add(Button("stop", "stop_cover", "Stop"));
        if (features is null ? state.Attributes.ContainsKey("current_position") : (features & 4) != 0)
            commands.Add(Slider("position", "set_cover_position", "position", "Position", 100, unit: "%"));
        return new("blinds", "cover", commands.ToArray());
    }

    private static Device MediaPlayer(HomeAssistantEntityState state)
    {
        var features = (int?)Number(state, "supported_features");
        var commands = new List<Command>();
        if (features is null || (features & 128) != 0) commands.Add(Button("turnOn", "turn_on", "On"));
        if (features is null || (features & 256) != 0) commands.Add(Button("turnOff", "turn_off", "Off"));
        if (features is null || (features & 16384) != 0) commands.Add(Button("play", "media_play", "Play"));
        if (features is null || (features & 1) != 0) commands.Add(Button("pause", "media_pause", "Pause"));
        if (features is null || (features & 4) != 0) commands.Add(Slider("volume", "volume_set", "volume_level", "Volume", 1, 0.01));
        return new("speaker", "mediaControls", commands.ToArray());
    }

    private static string? Text(HomeAssistantEntityState state, string key) =>
        state.Attributes.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static double? Number(HomeAssistantEntityState state, string key) =>
        state.Attributes.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    public static bool Supports(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        var dot = id.IndexOf('.');
        return dot > 0 && dot < id.Length - 1 && Handlers.ContainsKey(id[..dot]) &&
            id[(dot + 1)..].All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
    }

    public static HomeAssistantCatalogWidget? Map(HomeAssistantEntityState state)
    {
        if (!Supports(state.EntityId)) return null;
        var domain = state.EntityId.Split('.')[0];
        var device = Handlers[domain](state);
        return new()
        {
            Id = state.EntityId, Type = domain, Name = Text(state, "friendly_name") ?? state.EntityId,
            Icon = Text(state, "icon") ?? device.Icon, Source = "homeAssistant", DisplayType = device.Display,
            Unit = Text(state, "unit_of_measurement"), State = state.State, Attributes = state.Attributes,
            LastChanged = state.LastChanged, LastUpdated = state.LastUpdated,
            Capabilities = device.Commands.Select(command => command.Action).ToList(),
            Controls = device.Commands.Select(command => command.Control).OfType<HomeAssistantWidgetControl>().ToList()
        };
    }

    internal static ServiceCall Prepare(HomeAssistantEntityState state, HomeAssistantActionRequest request)
    {
        var action = request.Action?.Trim() switch
        {
            "turn_on" => "turnOn", "turn_off" => "turnOff", var name => name
        };
        var domain = state.EntityId.Split('.')[0];
        var command = Handlers[domain](state).Commands.FirstOrDefault(c => c.Action == action)
            ?? throw new HomeAssistantActionException($"Unsupported action '{action}' for '{state.EntityId}'.");
        var data = new Dictionary<string, object?> { ["entity_id"] = state.EntityId };
        if (command.Field is not null)
            data[command.Field] = command.Field == "rgb_color"
                ? ParseColor(request.Value) : ParseNumber(request.Value, command.Control!);
        return new(domain, command.Service, data);
    }

    private static int[] ParseColor(JsonElement? value)
    {
        if (value is { ValueKind: JsonValueKind.String } && value.Value.GetString() is { Length: 7 } hex &&
            hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            return [rgb >> 16, (rgb >> 8) & 255, rgb & 255];
        throw new HomeAssistantActionException("Color must be #RRGGBB.");
    }

    private static double ParseNumber(JsonElement? value, HomeAssistantWidgetControl control)
    {
        if (value is not { ValueKind: JsonValueKind.Number or JsonValueKind.String } ||
            !double.TryParse(value.Value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            !double.IsFinite(number) || number < control.Min || number > control.Max ||
            (control.Step == 1 && number != Math.Truncate(number)))
            throw new HomeAssistantActionException($"Invalid value for {control.Action}.");
        return number;
    }
}

internal record ServiceCall(string Domain, string Service, IReadOnlyDictionary<string, object?> Data);
