namespace Application.Modules.HomeAssistant;

public interface IHomeStateCache
{
    IReadOnlyList<HomeAssistantEntityState>? Snapshot();
    bool TryRead(string id, out HomeAssistantEntityState? state);
}

public interface IHomeAccess
{
    bool Allows(string userId, string entityId);
}

public sealed class HomeAccessDeniedException : Exception;
