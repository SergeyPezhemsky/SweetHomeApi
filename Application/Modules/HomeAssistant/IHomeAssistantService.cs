namespace Application.Modules.HomeAssistant;

public interface IHomeAssistantService
{
    Task<string?> ReadStateAsync(string userId, string entityId, CancellationToken token);

    Task<IReadOnlyList<HomeAssistantCatalogWidget>> GetWidgetCatalogAsync(string userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetUnknownWidgetEntityIdsAsync(
        IReadOnlyCollection<string> entityIds,
        CancellationToken cancellationToken);

    Task ProcessActionsAsync(string userId, IReadOnlyList<HomeAssistantActionRequest> actions,
        bool execute, CancellationToken cancellationToken);
}
