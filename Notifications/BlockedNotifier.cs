using System.Globalization;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using MediaBrowser.Controller;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Notifications;

/// <summary>
/// Tells the Webhook plugin about blocked requests. It reads the activity table now and then, so that a
/// request never waits for it.
/// </summary>
public sealed class BlockedNotifier : BackgroundService
{
    /// <summary>How often it looks. A client that is refused asks for several things at once, and they are one message.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>The least time between two messages, however much is blocked.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(5);

    /// <summary>How long it says nothing more about a client that keeps being refused for the same reason.</summary>
    public static readonly TimeSpan Reminder = TimeSpan.FromDays(1);

    private const int MostRemembered = 1000;

    private readonly ActivityLog _activity;
    private readonly WebhookBridge _webhook;
    private readonly IServerApplicationHost _server;
    private readonly TimeProvider _clock;
    private readonly ILogger<BlockedNotifier> _logger;
    private Dictionary<Kind, DateTimeOffset> _told = [];
    private DateTimeOffset _looked = DateTimeOffset.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockedNotifier"/> class.
    /// </summary>
    /// <param name="activity">The latest refusals.</param>
    /// <param name="webhook">Sends the messages.</param>
    /// <param name="server">Says which server they are from.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Logger.</param>
    public BlockedNotifier(ActivityLog activity, WebhookBridge webhook, IServerApplicationHost server, TimeProvider clock, ILogger<BlockedNotifier> logger)
    {
        _activity = activity;
        _webhook = webhook;
        _server = server;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Sends a message if something new was blocked since the last look.
    /// </summary>
    /// <returns>How long to wait before looking again.</returns>
    public async Task<TimeSpan> LookAsync()
    {
        try
        {
            if (!_webhook.IsAvailable)
            {
                return Interval;
            }

            var now = _clock.GetUtcNow();
            var blocked = _activity.Entries.Where(entry => entry.Activity.Blocked && entry.LastSeen >= _looked).ToArray();
            _looked = now;
            _told = _told.Where(told => now - told.Value < Reminder).OrderByDescending(told => told.Value).Take(MostRemembered).ToDictionary();
            var news = blocked.Where(entry => _told.TryAdd(Kind.Of(entry.Activity), now)).Select(entry => entry.Activity).ToArray();
            if (news.Length == 0)
            {
                return Interval;
            }

            await _webhook.SendAsync(Message(news[0], news.Length - 1, now)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Jellyfin stops if this service fails.
            _logger.LogWarning(exception, "Could not tell the Webhook plugin about blocked requests");
        }

        return Quiet;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = await LookAsync().ConfigureAwait(false);
            await Task.Delay(wait, _clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // Named as Webhook names the same things in its own events, where it has them.
    private Dictionary<string, object> Message(Activity activity, int others, DateTimeOffset now)
    {
        var client = Name(activity.Client);
        var item = Text(activity.Item);
        var what = item.Length == 0 ? activity.Module : $"{item} ({activity.Module})";
        var more = others switch
        {
            0 => string.Empty,
            1 => " 1 other kind of request was blocked too.",
            _ => string.Create(CultureInfo.InvariantCulture, $" {others} other kinds of request were blocked too.")
        };
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["NotificationType"] = "LockdownBlocked",
            ["ServerId"] = _server.SystemId,
            ["ServerName"] = Text(_server.FriendlyName),
            ["ServerVersion"] = _server.ApplicationVersionString,
            ["Timestamp"] = now.LocalDateTime,
            ["UtcTimestamp"] = now.UtcDateTime,
            ["Level"] = "Warning",
            ["Name"] = "Blocked by Lockdown",
            ["Description"] = $"{client} at {activity.Address} was refused {what}. {activity.Reason}.{more}",
            ["Module"] = activity.Module,
            ["ClientName"] = client,
            ["RemoteEndPoint"] = activity.Address,
            ["Item"] = item,
            ["Reason"] = activity.Reason,
            ["Others"] = others
        };
    }

    // Templates put these between quotes, in JSON.
    private static string Text(string text)
        => string.Concat(text.Select(letter => letter switch
        {
            '"' => '\'',
            '\\' => '/',
            _ => char.IsControl(letter) ? ' ' : letter
        }));

    // A stranger can call themselves anything, so only what the name of an app needs is passed on: no links, no
    // mentions and no formatting.
    private static string Name(string client)
    {
        var name = string.Concat(client.Where(letter => char.IsLetterOrDigit(letter) || " .,;()/-+".Contains(letter, StringComparison.Ordinal))).Trim();
        return name.Length == 0 ? "An unnamed client" : name;
    }

    // What an admin would act on once. The item is left out: a client that is refused one film is refused the next.
    private sealed record Kind(string Module, string Client, string Address, string Reason)
    {
        public static Kind Of(Activity activity) => new(activity.Module, activity.Client, activity.Address, activity.Reason);
    }
}
