using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Modules.HomeAssistant;

namespace Application.Modules.SmartHome;

public sealed class ScenarioStep
{
    public string Kind { get; init; } = "command";
    public string? EntityId { get; init; }
    public string? Action { get; init; }
    public JsonElement? Value { get; init; }
    public int? Seconds { get; init; }
    public string? State { get; init; }
    public ScenarioStep[]? Steps { get; init; }
    public ScenarioStep[]? Otherwise { get; init; }

    [JsonIgnore] public string Path { get; internal set; } = "";
    [JsonIgnore] public string Label { get; internal set; } = "";

    internal HomeAssistantActionRequest Command() => new()
    {
        EntityId = EntityId!, Action = Action!, Value = Value
    };
}

public sealed class ScenarioPlan
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private ScenarioPlan(ScenarioStep[] steps) => Steps = steps;
    public IReadOnlyList<ScenarioStep> Steps { get; }
    public string Serialize() => JsonSerializer.Serialize(Steps, Options);

    public static async Task<ScenarioPlan> ValidateAsync(string json, string userId, IHomeAssistantService ha,
        IHomeAccess access, CancellationToken token)
    {
        ScenarioStep[] steps;
        try { steps = JsonSerializer.Deserialize<ScenarioStep[]>(json, Options) ?? []; }
        catch (JsonException) { throw new HomeAssistantActionException("Проверьте формат шагов сценария."); }
        var all = new List<ScenarioStep>();
        Visit(steps, "", 1, all);
        if (!all.Any(s => s.Kind == "command"))
            throw new HomeAssistantActionException("Добавьте хотя бы одну команду устройства.");

        foreach (var step in all.Where(s => s.Kind is "command" or "wait" or "if"))
        {
            if (!DeviceCatalog.Supports(step.EntityId)) throw Invalid(step, "выберите устройство");
            if (!access.Allows(userId, step.EntityId!)) throw new HomeAccessDeniedException();
        }

        var catalog = (await ha.GetWidgetCatalogAsync(userId, token)).ToDictionary(w => w.Id);
        foreach (var step in all.Where(s => s.Kind is "command" or "wait" or "if"))
        {
            if (!catalog.TryGetValue(step.EntityId!, out var item)) throw Invalid(step, "устройство отсутствует в каталоге");
            if (step.Kind == "command")
            {
                var state = new HomeAssistantEntityState
                {
                    EntityId = item.Id, State = item.State, Attributes = item.Attributes,
                    LastChanged = item.LastChanged, LastUpdated = item.LastUpdated
                };
                try { DeviceCatalog.Prepare(state, step.Command()); }
                catch (HomeAssistantActionException) { throw Invalid(step, "проверьте действие и значение для «" + item.Name + "»"); }
                step.Label = item.Name;
            }
            else step.Label = $"{item.Name} = {step.State}";
        }
        return new(steps);
    }

    private static void Visit(ScenarioStep[]? group, string prefix, int depth, List<ScenarioStep> all)
    {
        if (group is not { Length: > 0 } || depth > 4)
            throw new HomeAssistantActionException("Заполните группу шагов. Допустимо до четырёх уровней.");
        for (var i = 0; i < group.Length; i++)
        {
            var step = group[i] ?? throw new HomeAssistantActionException("Пустой шаг.");
            step.Path = prefix + (i + 1);
            all.Add(step);
            if (step.Value is { ValueKind: JsonValueKind.Array or JsonValueKind.Object } ||
                step.Value?.GetRawText().Length > 256 || step.Action?.Length > 64 || step.EntityId?.Length > 255)
                throw Invalid(step, "проверьте устройство, действие и значение");
            if (all.Count > 64) throw Invalid(step, "допустимо до 64 шагов");
            if (step.Kind is not ("if" or "parallel") && step.Steps is not null ||
                step.Kind != "if" && step.Otherwise is not null)
                throw Invalid(step, "неожиданная вложенная группа");
            if (step.Kind is "delay" or "wait" && step.Seconds is not (>= 1 and <= 3600))
                throw Invalid(step, "укажите от 1 до 3600 секунд");
            if (step.Kind is "wait" or "if" && (string.IsNullOrWhiteSpace(step.State) || step.State.Length > 255))
                throw Invalid(step, "укажите состояние");
            switch (step.Kind)
            {
                case "command":
                    if (string.IsNullOrWhiteSpace(step.Action)) throw Invalid(step, "выберите действие");
                    break;
                case "delay":
                    step.Label = $"Пауза {step.Seconds} с";
                    break;
                case "wait": break;
                case "parallel":
                    if (step.Steps is not { Length: >= 2 and <= 8 }) throw Invalid(step, "выберите от 2 до 8 параллельных шагов");
                    step.Label = "Параллельная группа";
                    Visit(step.Steps, step.Path + ".", depth + 1, all);
                    break;
                case "if":
                    Visit(step.Steps, step.Path + ".1.", depth + 1, all);
                    if (step.Otherwise is { Length: > 0 }) Visit(step.Otherwise, step.Path + ".2.", depth + 1, all);
                    break;
                default: throw Invalid(step, "неизвестный тип шага");
            }
        }
    }

    private static HomeAssistantActionException Invalid(ScenarioStep step, string reason) =>
        new($"Шаг {step.Path} — {reason}.");
}
