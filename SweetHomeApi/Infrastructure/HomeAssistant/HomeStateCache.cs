using Application.Modules.HomeAssistant;

namespace SweetHomeApi.Infrastructure.HomeAssistant;

public sealed class HomeStateCache : IHomeStateCache
{
    private readonly object gate = new();
    private Dictionary<string, HomeAssistantEntityState>? states;

    public bool Connected { get { lock (gate) return states is not null; } }

    public IReadOnlyList<HomeAssistantEntityState>? Snapshot()
    {
        lock (gate) return states?.Values.ToList();
    }

    // True includes a live snapshot in which the entity no longer exists.
    public bool TryRead(string id, out HomeAssistantEntityState? state)
    {
        lock (gate)
        {
            state = states?.GetValueOrDefault(id);
            return states is not null;
        }
    }

    internal void Replace(Dictionary<string, HomeAssistantEntityState>? snapshot)
    {
        lock (gate) states = snapshot;
    }

    internal bool Apply(string id, HomeAssistantEntityState? state, DateTimeOffset occurredAt)
    {
        lock (gate)
        {
            if (states is null) return false;
            if (states.TryGetValue(id, out var previous) && previous.LastUpdated > (state?.LastUpdated ?? occurredAt))
                return false;
            if (state is null) return states.Remove(id);
            states[id] = state;
            return true;
        }
    }
}
