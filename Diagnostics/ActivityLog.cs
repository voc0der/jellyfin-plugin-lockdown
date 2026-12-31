using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Diagnostics;

/// <summary>
/// What became of a request.
/// </summary>
public enum Outcome
{
    /// <summary>It was refused.</summary>
    Blocked,

    /// <summary>It would have been, but its module only logs.</summary>
    WouldBeBlocked,

    /// <summary>It said nothing about who was asking, and was let in because someone was signed in at its address.</summary>
    LetIn
}

/// <summary>
/// A request that an admin should know of. Repeats are one entry.
/// </summary>
/// <param name="Module">The module's name.</param>
/// <param name="Client">The app's name, or its user agent.</param>
/// <param name="Address">Where it came from.</param>
/// <param name="Item">What it asked for.</param>
/// <param name="Reason">What was wrong with it, or why it was let in.</param>
/// <param name="Outcome">What became of it.</param>
public sealed record Activity(string Module, string Client, string Address, string Item, string Reason, Outcome Outcome);

/// <summary>
/// An entry in the activity table.
/// </summary>
/// <param name="Activity">What happened.</param>
/// <param name="LastSeen">When it last did.</param>
/// <param name="Count">How many times it has.</param>
public sealed record ActivityEntry(Activity Activity, DateTimeOffset LastSeen, long Count);

/// <summary>
/// The latest requests that were refused or let in on someone else's sign-in, in memory only.
/// </summary>
public sealed class ActivityLog
{
    /// <summary>The most entries kept.</summary>
    public const int Capacity = 500;

    private const int LongestClient = 200;

    private readonly Dictionary<Activity, ActivityEntry> _entries = [];
    private readonly Lock _lock = new();
    private readonly ILibraryManager _library;
    private readonly TimeProvider _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="ActivityLog"/> class.
    /// </summary>
    /// <param name="library">Names items.</param>
    /// <param name="clock">The time.</param>
    public ActivityLog(ILibraryManager library, TimeProvider clock)
    {
        _library = library;
        _clock = clock;
    }

    /// <summary>Gets the entries, latest first.</summary>
    public IReadOnlyList<ActivityEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return _entries.Values.OrderByDescending(entry => entry.LastSeen).ToArray();
            }
        }
    }

    /// <summary>
    /// Records a request.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="module">The module that covers it.</param>
    /// <param name="verdict">What the module's rule made of it.</param>
    /// <param name="outcome">What became of it.</param>
    public void Record(HttpContext http, ModuleDefinition module, Verdict verdict, Outcome outcome)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(verdict);

        var client = http.User.FindFirst(JellyfinClaims.Client)?.Value is { Length: > 0 } name ? name : http.Request.Headers.UserAgent.ToString();
        var activity = new Activity(
            module.Name,
            client.Length > LongestClient ? client[..LongestClient] : client,
            http.GetNormalizedRemoteIP().ToString(),
            ItemName(verdict.ItemId),
            verdict.Reason,
            outcome);

        lock (_lock)
        {
            var count = _entries.TryGetValue(activity, out var before) ? before.Count + 1 : 1;
            _entries[activity] = new ActivityEntry(activity, _clock.GetUtcNow(), count);
            if (_entries.Count > Capacity)
            {
                _entries.Remove(_entries.MinBy(entry => entry.Value.LastSeen).Key);
            }
        }
    }

    private string ItemName(Guid? itemId)
        => itemId is not { } id ? string.Empty
            : id != Guid.Empty && _library.GetItemById(id) is { } item ? item.Name : "Unknown item";
}
