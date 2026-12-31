using MediaBrowser.Common.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Notifications;

/// <summary>
/// Hands messages to the Webhook plugin, on servers that have it.
/// </summary>
/// <remarks>
/// Jellyfin keeps plugins apart, so Webhook's types can only be found by name. Its event types are a fixed
/// list, and it loses all its settings if they name one it does not have. Lockdown therefore uses one that
/// Webhook has, never sends and does not offer: a destination that still has it after Lockdown is removed
/// is only never sent anything for it.
/// </remarks>
public sealed class WebhookBridge
{
    /// <summary>What Webhook calls the event type.</summary>
    public const string EventType = "Generic";

    /// <summary>Webhook's ID.</summary>
    public static readonly Guid WebhookId = Guid.Parse("71552a5a-5c5c-4350-a2ae-ebe451a30173");

    private readonly IPluginManager _plugins;
    private readonly IServiceScopeFactory _scopes;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookBridge"/> class.
    /// </summary>
    /// <param name="plugins">The server's plugins.</param>
    /// <param name="scopes">Makes Webhook's sender.</param>
    public WebhookBridge(IPluginManager plugins, IServiceScopeFactory scopes)
    {
        _plugins = plugins;
        _scopes = scopes;
    }

    /// <summary>Gets a value indicating whether Webhook is running.</summary>
    public bool IsAvailable => Webhook is not null;

    private IPlugin? Webhook => _plugins.GetPlugin(WebhookId)?.Instance;

    /// <summary>
    /// Has Webhook send a message to every destination with the event type ticked.
    /// </summary>
    /// <param name="message">What a destination's template can use.</param>
    /// <returns>A task that ends when Webhook has sent it.</returns>
    /// <exception cref="InvalidOperationException">Webhook is not running, or this version of it is different.</exception>
    public async Task SendAsync(Dictionary<string, object> message)
    {
        var webhook = Webhook?.GetType().Assembly;
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            if (webhook?.GetType("Jellyfin.Plugin.Webhook.IWebhookSender") is not { } contract
                || webhook.GetType("Jellyfin.Plugin.Webhook.Destinations.NotificationType") is not { IsEnum: true } types
                || !Enum.TryParse(types, EventType, out var type)
                || contract.GetMethod("SendNotification", [types, typeof(Dictionary<string, object>), typeof(Type)]) is not { } send
                || scope.ServiceProvider.GetService(contract) is not { } sender
                || send.Invoke(sender, [type, message, null]) is not Task sending)
            {
                throw new InvalidOperationException("This version of the Webhook plugin cannot be used by Lockdown.");
            }

            await sending.ConfigureAwait(false);
        }
    }
}
