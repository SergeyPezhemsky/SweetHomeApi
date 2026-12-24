using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SweetHomeApi.Controllers.SmartHome;

namespace SweetHomeApi.Tests.HomeAssistant;

public class HomeRouteTests
{
    [Fact]
    public async Task OriginalRoutesStillRequireAuthentication()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddControllers().AddApplicationPart(typeof(DevicesController).Assembly);
        await using var app = builder.Build();
        var actions = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(item => item.ControllerTypeInfo.IsSubclassOf(typeof(SmartHomeController))).ToArray();
        Assert.All(actions, action => Assert.Contains(action.EndpointMetadata, data => data is IAuthorizeData));
        var routes = actions.Select(action =>
        {
            var verb = Assert.Single(Assert.Single(action.ActionConstraints!.OfType<HttpMethodActionConstraint>()).HttpMethods);
            return $"{verb} {action.AttributeRouteInfo!.Template}";
        });
        string[] expected =
        [
            "GET api/SmartHome/widget-catalog", "GET api/SmartHome/layout", "PUT api/SmartHome/layout",
            "POST api/SmartHome/actions", "POST api/SmartHome/widgets/{entityId}/command",
            "GET api/SmartHome/events", "GET api/SmartHome/scenarios", "POST api/SmartHome/scenarios",
            "POST api/SmartHome/scenarios/{scenarioId}/execute", "GET api/SmartHome/automations",
            "GET api/SmartHome/scenarios/{scenarioId}", "PUT api/SmartHome/scenarios/{scenarioId}",
            "DELETE api/SmartHome/scenarios/{scenarioId}", "POST api/SmartHome/scenarios/validate",
            "POST api/SmartHome/scenarios/test", "POST api/SmartHome/scenarios/{scenarioId}/runs",
            "GET api/SmartHome/scenario-runs", "POST api/SmartHome/scenario-runs/{runId}/stop",
            "POST api/SmartHome/automations", "PUT api/SmartHome/automations/{automationId}"
        ];
        Assert.Equal(expected.Order(), routes.Order());
    }
}
