namespace Application.Modules.HomeAssistant;

public class HomeAssistantService(IHomeAssistantClient client, IHomeAccess access,
    IHomeStateCache? cache = null) : IHomeAssistantService
{
    private async Task<IReadOnlyList<HomeAssistantEntityState>> StatesAsync(CancellationToken token) =>
        cache?.Snapshot() ?? await client.GetStatesAsync(token);

    public async Task<string?> ReadStateAsync(string userId, string entityId, CancellationToken token)
    {
        if (!access.Allows(userId, entityId)) throw new HomeAccessDeniedException();
        return (await ResolveAsync([entityId], token)).GetValueOrDefault(entityId)?.State;
    }

    public async Task<IReadOnlyList<HomeAssistantCatalogWidget>> GetWidgetCatalogAsync(string userId, CancellationToken cancellationToken)
    {
        var states = await StatesAsync(cancellationToken);
        return states.Where(s => access.Allows(userId, s.EntityId))
            .Select(DeviceCatalog.Map).OfType<HomeAssistantCatalogWidget>()
            .OrderBy(widget => widget.Type).ThenBy(widget => widget.Name).ToList();
    }

    private async Task<Dictionary<string, HomeAssistantEntityState>> ResolveAsync(
        HashSet<string> ids, CancellationToken token)
    {
        if (ids.Count == 0) return [];
        if (ids.Count == 1)
        {
            var id = ids.Single();
            if (cache is null || !cache.TryRead(id, out var state))
                state = await client.GetStateAsync(id, token);
            return state?.EntityId == id ? new() { [id] = state } : [];
        }
        return (await StatesAsync(token)).Where(s => ids.Contains(s.EntityId)).ToDictionary(s => s.EntityId);
    }

    public async Task<IReadOnlyList<string>> GetUnknownWidgetEntityIdsAsync(
        IReadOnlyCollection<string> entityIds, CancellationToken cancellationToken)
    {
        var ids = entityIds.ToHashSet(StringComparer.Ordinal);
        var known = await ResolveAsync(ids.Where(DeviceCatalog.Supports).ToHashSet(), cancellationToken);
        return ids.Where(id => !known.ContainsKey(id)).ToList();
    }

    public async Task ProcessActionsAsync(string userId, IReadOnlyList<HomeAssistantActionRequest> actions,
        bool execute, CancellationToken cancellationToken)
    {
        if (actions.Count == 0) throw new HomeAssistantActionException("At least one action is required.");
        var ids = new HashSet<string>();
        foreach (var request in actions)
        {
            if (request is null || !DeviceCatalog.Supports(request.EntityId) || string.IsNullOrWhiteSpace(request.Action))
                throw new HomeAssistantActionException("A valid entityId and action are required.");
            if (!access.Allows(userId, request.EntityId)) throw new HomeAccessDeniedException();
            ids.Add(request.EntityId);
        }

        var states = await ResolveAsync(ids, cancellationToken);
        var calls = actions.Select(request => states.TryGetValue(request.EntityId, out var state)
            ? DeviceCatalog.Prepare(state, request)
            : throw new HomeAssistantActionException($"Unknown entity '{request.EntityId}'.")).ToList();

        if (!execute) return;
        foreach (var call in calls)
            await client.CallServiceAsync(call.Domain, call.Service, call.Data, cancellationToken);
    }
}
