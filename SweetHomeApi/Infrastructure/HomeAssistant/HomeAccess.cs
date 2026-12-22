using Application.Modules.HomeAssistant;
using Microsoft.Extensions.Options;

namespace SweetHomeApi.Infrastructure.HomeAssistant;

public sealed class HomeAccess(IOptions<HomeAssistantOptions> options) : IHomeAccess
{
    private readonly Dictionary<string, HashSet<string>> grants = options.Value.UserEntities
        .ToDictionary(pair => pair.Key, pair => (pair.Value ?? []).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
    private readonly bool restricted = options.Value.RestrictEntities || options.Value.UserEntities.Count != 0;

    public bool Allows(string userId, string entityId) =>
        !string.IsNullOrWhiteSpace(userId) && (!restricted || grants.TryGetValue(userId, out var ids) && ids.Contains(entityId));
}
