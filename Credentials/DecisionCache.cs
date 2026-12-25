using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Common.Extensions;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Remembers for a moment that a caller was let through, because players fetch a file in many pieces.
/// Refusals are not kept, and saving the settings ends whatever was decided under the old ones.
/// </summary>
public sealed class DecisionCache
{
    /// <summary>The most decisions kept.</summary>
    public const int Capacity = 10_000;

    // A login that ends must stop working within 30 seconds.
    private static readonly TimeSpan _lifetime = TimeSpan.FromSeconds(20);

    private static readonly string[] _queryCredentials = ["ApiKey", "api_key", "playSessionId", "params", "tag", CredentialResolver.PassName];
    private static readonly string[] _headerCredentials = ["Authorization", "X-Emby-Token", "X-MediaBrowser-Token", "X-Emby-Authorization"];

    private readonly ConcurrentDictionary<string, Decision> _decisions = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="DecisionCache"/> class.
    /// </summary>
    /// <param name="clock">The time.</param>
    public DecisionCache(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>
    /// Makes a key from everything a decision depends on.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="module">The module that covers it.</param>
    /// <param name="wanted">What it asks for.</param>
    /// <param name="trusted">Where it comes from, or <c>null</c> if that cannot be relied on.</param>
    /// <returns>A hash, because the parts include tokens.</returns>
    public static string Key(HttpRequest request, ModuleDefinition module, MediaRequest wanted, IPAddress? trusted)
    {
        // Each part goes in with its length, so that no two requests can add up to the same text.
        var text = new StringBuilder();
        void Add(string? part) => text.Append(part?.Length ?? -1).Append(':').Append(part);

        Add(module.Id);
        Add(trusted?.ToString());
        // Jellyfin's remote access rule goes by this one, whatever it is worth.
        Add(request.HttpContext.GetNormalizedRemoteIP().ToString());
        Add(wanted.ItemId?.ToString());
        Add(wanted.MediaSourceId);
        Add(wanted.LiveStreamId);
        Add(wanted.PlaySessionId);
        Add(wanted.RunningSourceId);
        Add(wanted.Playlist);
        foreach (var name in _queryCredentials)
        {
            Add(request.Query[name]);
        }

        foreach (var name in _headerCredentials)
        {
            Add(request.Headers[name]);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>
    /// Checks whether a request like this one was let through a moment ago.
    /// </summary>
    /// <param name="key">The request's key.</param>
    /// <param name="settings">The settings it is judged by.</param>
    /// <returns><c>true</c> if it was, by the same settings.</returns>
    public bool Has(string key, LockdownSettings settings)
        => _decisions.TryGetValue(key, out var decision) && ReferenceEquals(decision.Settings, settings) && decision.Until > _clock.GetUtcNow();

    /// <summary>
    /// Remembers that a request was let through.
    /// </summary>
    /// <param name="key">The request's key.</param>
    /// <param name="settings">The settings it was judged by.</param>
    /// <param name="credentialExpires">When its credential ends, if it does.</param>
    public void Add(string key, LockdownSettings settings, DateTimeOffset? credentialExpires)
    {
        var now = _clock.GetUtcNow();
        if (_decisions.Count >= Capacity)
        {
            foreach (var (old, decision) in _decisions)
            {
                if (decision.Until <= now)
                {
                    _decisions.TryRemove(old, out _);
                }
            }

            if (_decisions.Count >= Capacity)
            {
                return;
            }
        }

        var expires = now + _lifetime;
        _decisions[key] = new Decision(settings, credentialExpires < expires ? credentialExpires.Value : expires);
    }

    /// <summary>
    /// Forgets everything.
    /// </summary>
    public void Clear() => _decisions.Clear();

    private sealed record Decision(LockdownSettings Settings, DateTimeOffset Until);
}
