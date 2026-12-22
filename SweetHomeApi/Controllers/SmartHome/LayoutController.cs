using Application.Modules.HomeAssistant;
using Application.Modules.SmartHome;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using SweetHomeApi.Controllers.SmartHome.Dto;

namespace SweetHomeApi.Controllers.SmartHome;

public sealed class LayoutController(ISmartHomeService smartHomeService, HomeEventWriter events,
    IHomeAssistantService homeAssistantService, IHomeAccess access)
    : SmartHomeController
{
    [HttpGet("layout")]
    public async Task<IActionResult> GetLayout(CancellationToken cancellationToken)
    {
        var userId = UserId;

        var layout = await smartHomeService.GetLayoutAsync(userId, cancellationToken);

        return Ok(MapToDto(layout));
    }

    [HttpPut("layout")]
    public async Task<IActionResult> ReplaceLayout(
        [FromBody] SmartHomeLayoutDto layout,
        CancellationToken cancellationToken)
    {
        var userId = UserId;

        var validationResult = await ValidateLayoutAsync(layout, cancellationToken);
        if (validationResult is not null)
            return validationResult;

        await smartHomeService.ReplaceLayoutAsync(MapToModel(layout, userId), userId, cancellationToken);

        await events.WriteAsync(
            userId,
            "ROOM_UPDATED",
            "Home layout updated",
            "Smart home layout was updated.",
            null,
            null,
            new { rooms = layout.Rooms.Count, widgets = layout.Widgets.Count },
            cancellationToken);

        return NoContent();
    }

    private async Task<IActionResult?> ValidateLayoutAsync(
        SmartHomeLayoutDto layout,
        CancellationToken cancellationToken)
    {
        if (layout.Rooms.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id)) ||
            layout.Widgets.Any(w => w is null || string.IsNullOrWhiteSpace(w.Id)) ||
            layout.Rooms.DistinctBy(r => r.Id).Count() != layout.Rooms.Count ||
            layout.Widgets.DistinctBy(w => w.Id).Count() != layout.Widgets.Count)
            return BadRequest(new { code = "INVALID_LAYOUT_IDS" });

        foreach (var widget in layout.Widgets)
        {
            if (string.IsNullOrWhiteSpace(widget.EntityId))
            {
                return BadRequest(new
                {
                    code = "ENTITY_ID_REQUIRED",
                    message = "Widget entityId is required."
                });
            }

            if (!access.Allows(UserId, widget.EntityId)) throw new HomeAccessDeniedException();

            if (!IsValidJsonOrEmpty(widget.SettingsJson))
            {
                return BadRequest(new
                {
                    code = "INVALID_SETTINGS_JSON",
                    message = $"Widget '{widget.Id}' settingsJson must be valid JSON."
                });
            }
        }

        var entityIds = layout.Widgets.Select(widget => widget.EntityId).Distinct().ToList();
        var unknown = await homeAssistantService.GetUnknownWidgetEntityIdsAsync(entityIds, cancellationToken);
        if (unknown.Count > 0)
            return BadRequest(new { code = "UNKNOWN_ENTITY_ID", message = "Unknown Home Assistant entityId.", entityIds = unknown });
        return null;
    }

    private static SmartHomeLayoutDto MapToDto(SmartHomeLayout layout)
    {
        return new SmartHomeLayoutDto
        {
            Rooms = layout.Rooms.Select(room => new SmartHomeRoomDto
            {
                Id = room.Id,
                Name = room.Name,
                Icon = room.Icon,
                Order = room.Order,
                Hide = room.Hide
            }).ToList(),
            Widgets = layout.Widgets.Select(widget => new SmartHomeWidgetDto
            {
                Id = widget.Id,
                EntityId = widget.EntityId,
                Type = widget.Type,
                Name = widget.Name,
                Icon = widget.Icon,
                Order = widget.Order,
                Size = widget.Size,
                Hide = widget.Hide,
                RoomId = widget.RoomId,
                SettingsJson = widget.SettingsJson
            }).ToList()
        };
    }
    private static SmartHomeLayout MapToModel(SmartHomeLayoutDto layout, string userId)
    {
        return new SmartHomeLayout
        {
            Rooms = layout.Rooms.Select(room => new SmartHomeRoom
            {
                Id = room.Id,
                Name = room.Name,
                Icon = room.Icon,
                Order = room.Order,
                Hide = room.Hide,
                UserId = userId
            }).ToList(),
            Widgets = layout.Widgets.Select(widget => new SmartHomeWidget
            {
                Id = widget.Id,
                EntityId = widget.EntityId,
                Type = widget.Type,
                Name = widget.Name,
                Icon = widget.Icon,
                Order = widget.Order,
                Size = widget.Size,
                Hide = widget.Hide,
                RoomId = widget.RoomId,
                SettingsJson = string.IsNullOrWhiteSpace(widget.SettingsJson) ? "{}" : widget.SettingsJson,
                UserId = userId
            }).ToList()
        };
    }

    private static bool IsValidJsonOrEmpty(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return true;

        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
