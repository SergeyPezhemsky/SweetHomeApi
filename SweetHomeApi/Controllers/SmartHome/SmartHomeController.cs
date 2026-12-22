using System.Security.Claims;
using System.Text.Json;
using Application.Modules.HomeAssistant;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SweetHomeApi.Infrastructure.HomeAssistant;

namespace SweetHomeApi.Controllers.SmartHome;

[ApiController]
[Authorize]
[Route("api/SmartHome")]
[HomeAssistantErrors]
public abstract class SmartHomeController : ControllerBase
{
    protected string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new HomeAccessDeniedException();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected static JsonElement ParseJsonElement(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    protected static IReadOnlyList<HomeAssistantActionRequest> DeserializeActions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<HomeAssistantActionRequest>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            throw new HomeAssistantActionException("Expected an array of Home Assistant actions.");
        }
    }
}

public sealed class HomeAssistantErrorsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var (status, message) = context.Exception switch
        {
            HomeAccessDeniedException => (403, "Entity access denied."),
            HomeAssistantActionException => (400, "Home Assistant action is invalid."),
            HomeAssistantConfigurationException => (503, "Home Assistant integration is not configured."),
            HomeAssistantException => (502, "Home Assistant request failed."),
            HttpRequestException => (502, "Home Assistant is unavailable."),
            OperationCanceledException when !context.HttpContext.RequestAborted.IsCancellationRequested =>
                (504, "Home Assistant request timed out."),
            _ => (0, "")
        };
        if (status == 0) return;
        context.Result = new ObjectResult(new { message, details = context.Exception.Message }) { StatusCode = status };
    }
}
