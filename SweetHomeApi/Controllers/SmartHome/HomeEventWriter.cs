using Application.Modules.SmartHome;
using SweetHomeApi.Infrastructure.Realtime;
using System.Text.Json;
using SweetHomeApi.Controllers.SmartHome.Dto;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class HomeEventWriter(ISmartHomeService smartHomeService, IHomeRealtimeBroadcaster realtimeBroadcaster)
{
    public async Task WriteAsync(
        string userId,
        string type,
        string title,
        string message,
        string? entityId,
        string? roomId,
        object payload,
        CancellationToken cancellationToken)
    {
        var smartHomeEvent = new SmartHomeEvent
        {
            Id = string.Empty,
            Type = type,
            Title = title,
            Message = message,
            EntityId = entityId,
            RoomId = roomId,
            PayloadJson = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
            CreatedAt = DateTime.UtcNow,
            UserId = userId
        };

        var saved = await smartHomeService.AddEventAsync(smartHomeEvent, userId, cancellationToken);
        await realtimeBroadcaster.BroadcastAsync(userId, type, MapToDto(saved), cancellationToken);
    }

    public static SmartHomeEventDto MapToDto(SmartHomeEvent smartHomeEvent)
    {
        return new SmartHomeEventDto
        {
            Id = smartHomeEvent.Id,
            Type = smartHomeEvent.Type,
            Title = smartHomeEvent.Title,
            Message = smartHomeEvent.Message,
            EntityId = smartHomeEvent.EntityId,
            RoomId = smartHomeEvent.RoomId,
            Payload = JsonSerializer.Deserialize<JsonElement>(smartHomeEvent.PayloadJson),
            CreatedAt = smartHomeEvent.CreatedAt
        };
    }
}
