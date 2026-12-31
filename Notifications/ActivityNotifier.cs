using System.Globalization;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using MediaBrowser.Controller;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Notifications;

/// <summary>
/// Tells the Webhook plugin about requests that were blocked, and about players let in because someone was
/// signed in at their address. It reads the activity table now and then, so that a request never waits for it.
/// </summary>
public sealed class ActivityNotifier : BackgroundService
{
    /// <summary>How often it looks. A client asks for several things at once, and they are one message.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>The least time between two messages about blocked requests, or two about players let in.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(5);

    /// <summary>How long it says nothing more about a client that keeps being blocked or let in for the same reason.</summary>
    public static readonly TimeSpan Reminder = TimeSpan.FromDays(1);

    private const int MostRemembered = 1000;

    private readonly ActivityLog _activity;
    private readonly WebhookBridge _webhook;
    private readonly IServerApplicationHost _server;
    private readonly TimeProvider _clock;
    private readonly ILogger<ActivityNotifier> _logger;

    // Apart, so that a player let in never delays word of something blocked.
    private readonly Subject[] _subjects =
    [
        new(Outcome.Blocked, "LockdownBlocked", "Blocked by Lockdown", "Warning", "was refused", "blocked"),
        new(Outcome.LetIn, "LockdownLetIn", "Let in by Lockdown", "Information", "was given", "let in")
    ];

    /// <summary>
    /// Initializes a new instance of the <see cref="ActivityNotifier"/> class.
    /// </summary>
    /// <param name="activity">The latest requests to tell of.</param>
    /// <param name="webhook">Sends the messages.</param>
    /// <param name="server">Says which server they are from.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Logger.</param>
    public ActivityNotifier(ActivityLog activity, WebhookBridge webhook, IServerApplicationHost server, TimeProvider clock, ILogger<ActivityNotifier> logger)
    {
        _activity = activity;
        _webhook = webhook;
        _server = server;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Sends a message if something new was blocked, or let in, since the last look for it.
    /// </summary>
    /// <param name="outcome">Which of the two to look for.</param>
    /// <returns>How long to wait before looking for it again.</returns>
    public Task<TimeSpan> LookAsync(Outcome outcome) => LookAsync(_subjects.Single(subject => subject.Outcome == outcome));

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(_subjects.Select(subject => WatchAsync(subject, stoppingToken)));

    private async Task WatchAsync(Subject subject, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = await LookAsync(subject).ConfigureAwait(false);
            await Task.Delay(wait, _clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<TimeSpan> LookAsync(Subject subject)
    {
        try
        {
            if (!_webhook.IsAvailable)
            {
                return Interval;
            }

            var now = _clock.GetUtcNow();
            var latest = _activity.Entries.Where(entry => entry.Activity.Outcome == subject.Outcome && entry.LastSeen >= subject.Looked).ToArray();
            subject.Looked = now;
            subject.Told = subject.Told.Where(told => now - told.Value < Reminder).OrderByDescending(told => told.Value).Take(MostRemembered).ToDictionary();
            var news = latest.Where(entry => subject.Told.TryAdd(Kind.Of(entry.Activity), now)).Select(entry => entry.Activity).ToArray();
            if (news.Length == 0)
            {
                return Interval;
            }

            await _webhook.SendAsync(Message(subject, news[0], news.Length - 1, now)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Jellyfin stops if this service fails.
            _logger.LogWarning(exception, "Could not send an alert through the Webhook plugin");
        }

        return Quiet;
    }

    // Named as Webhook names the same things in its own events, where it has them.
    private Dictionary<string, object> Message(Subject subject, Activity activity, int others, DateTimeOffset now)
    {
        var client = Name(activity.Client);
        var item = Text(activity.Item);
        var reason = Text(activity.Reason);
        var module = Text(activity.Module);
        var what = item.Length == 0 ? module : $"{item} ({module})";
        var more = others switch
        {
            0 => string.Empty,
            1 => $" 1 other kind of request was {subject.Done} too.",
            _ => string.Create(CultureInfo.InvariantCulture, $" {others} other kinds of request were {subject.Done} too.")
        };
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["NotificationType"] = subject.Type,
            ["ServerId"] = _server.SystemId,
            ["ServerName"] = Text(_server.FriendlyName),
            ["ServerVersion"] = _server.ApplicationVersionString,
            ["Timestamp"] = now.LocalDateTime,
            ["UtcTimestamp"] = now.UtcDateTime,
            ["Level"] = subject.Level,
            ["Name"] = subject.Title,
            ["Description"] = $"{client} at {activity.Address} {subject.Verb} {what}. {reason}.{more}",
            ["Module"] = module,
            ["ClientName"] = client,
            ["RemoteEndPoint"] = activity.Address,
            ["Item"] = item,
            ["Reason"] = reason,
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

    // One of the two things it tells of, and what it has told.
    private sealed record Subject(Outcome Outcome, string Type, string Title, string Level, string Verb, string Done)
    {
        public Dictionary<Kind, DateTimeOffset> Told { get; set; } = [];

        public DateTimeOffset Looked { get; set; } = DateTimeOffset.MinValue;
    }

    // What an admin would act on once. The item is left out: a client that is refused one film is refused the next.
    private sealed record Kind(string Module, string Client, string Address, string Reason)
    {
        public static Kind Of(Activity activity) => new(activity.Module, activity.Client, activity.Address, activity.Reason);
    }
}
