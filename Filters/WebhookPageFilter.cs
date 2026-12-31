using Jellyfin.Plugin.Lockdown.Notifications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Offers Lockdown's event on the Webhook plugin's settings page, whose list of events is in its script. The
/// name is not Lockdown's own: Webhook has one event type to spare, and other plugins may need it too.
/// </summary>
public sealed class WebhookPageFilter : IAsyncResultFilter
{
    private const string Script = "Webhook.js";
    private const string FirstEvent = "\"ItemAdded\":";
    private const string OurEvent = $"\"{WebhookBridge.EventType}\":";

    private readonly KillSwitch _killSwitch;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookPageFilter"/> class.
    /// </summary>
    /// <param name="killSwitch">Switches the plugin off.</param>
    public WebhookPageFilter(KillSwitch killSwitch)
    {
        _killSwitch = killSwitch;
    }

    /// <summary>
    /// Adds the event to the script.
    /// </summary>
    /// <param name="script">Webhook's script.</param>
    /// <returns>The script, unchanged if it is not the one Lockdown knows, or already has the event.</returns>
    public static string AddEvent(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var place = script.IndexOf(FirstEvent, StringComparison.Ordinal);
        return place < 0 || script.Contains(OurEvent, StringComparison.Ordinal)
            ? script
            : script.Insert(place, $"{OurEvent} \"Plugin Alerts\", ");
    }

    /// <inheritdoc />
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Dashboard", ActionName: "GetDashboardConfigurationPage" }
            && string.Equals(context.HttpContext.Request.Query["name"], Script, StringComparison.OrdinalIgnoreCase)
            && context.Result is FileStreamResult page
            && !_killSwitch.IsOn)
        {
            using var reader = new StreamReader(page.FileStream);
            context.Result = new ContentResult
            {
                Content = AddEvent(await reader.ReadToEndAsync(context.HttpContext.RequestAborted).ConfigureAwait(false)),
                ContentType = page.ContentType
            };
        }

        await next().ConfigureAwait(false);
    }
}
