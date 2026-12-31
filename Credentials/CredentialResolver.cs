using System.Text.RegularExpressions;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Whether a request shows who is asking.
/// </summary>
/// <param name="Caller">Who is asking, or <c>null</c> if it does not.</param>
/// <param name="Problem">What is wrong with what it sent, for an admin to read, or <c>null</c> if it sent nothing.</param>
/// <param name="Expires">When the credential ends, if it does.</param>
public sealed record Resolution(Caller? Caller, string? Problem = null, DateTimeOffset? Expires = null);

/// <summary>
/// Tries everything a request may use to show who is asking. The first that is valid wins.
/// </summary>
public sealed class CredentialResolver
{
    /// <summary>The name of the query value that holds an attachment pass.</summary>
    public const string PassName = "lockdown";

    // Clients name themselves in the same header before anyone has signed in, with no token or an empty one.
    private static readonly Regex _tokenInHeader = new(@"\bToken=""?[^"",\s]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly LoginRules _logins;
    private readonly LegacyTokenReader _legacy;
    private readonly GrantStore _grants;
    private readonly TagSigner _tags;
    private readonly PlaylistGrants _playlists;
    private readonly ClientAddress _addresses;
    private readonly SettingsStore _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="CredentialResolver"/> class.
    /// </summary>
    /// <param name="logins">Jellyfin's own rules.</param>
    /// <param name="legacy">Reads old kinds of token.</param>
    /// <param name="grants">Playback sessions.</param>
    /// <param name="tags">Signed tags.</param>
    /// <param name="playlists">Old HLS playlists.</param>
    /// <param name="addresses">Finds out where a request comes from.</param>
    /// <param name="configuration">The settings.</param>
    public CredentialResolver(
        LoginRules logins,
        LegacyTokenReader legacy,
        GrantStore grants,
        TagSigner tags,
        PlaylistGrants playlists,
        ClientAddress addresses,
        SettingsStore configuration)
    {
        _logins = logins;
        _legacy = legacy;
        _grants = grants;
        _tags = tags;
        _playlists = playlists;
        _addresses = addresses;
        _configuration = configuration;
    }

    /// <summary>
    /// Finds out who is asking.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="wanted">What it asks for.</param>
    /// <param name="accepts">What it may use.</param>
    /// <returns>Who, or why that is not known.</returns>
    public async Task<Resolution> ResolveAsync(HttpContext http, MediaRequest wanted, CredentialKinds accepts)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(wanted);
        string? problem = null;

        if (accepts.HasFlag(CredentialKinds.Login) && Caller.From(http.User) is { } signedIn)
        {
            if (await _logins.AllowAsync(http.User).ConfigureAwait(false))
            {
                return new Resolution(signedIn);
            }

            problem ??= "Jellyfin does not let this user in from here, or at this hour";
        }
        else if (accepts.HasFlag(CredentialKinds.Login) && SendsLogin(http.Request))
        {
            problem ??= "The login token is not valid";
        }

        string?[] tokens =
        [
            accepts.HasFlag(CredentialKinds.LegacyToken) ? LegacyTokenReader.Find(http.Request) : null,
            accepts.HasFlag(CredentialKinds.ApiKeyHeader) ? LegacyTokenReader.FindApiKeyHeader(http.Request) : null
        ];
        foreach (var token in tokens.OfType<string>())
        {
            if (await _legacy.SignInAsync(token).ConfigureAwait(false) is { } principal
                && await _logins.AllowAsync(principal).ConfigureAwait(false))
            {
                return new Resolution(Caller.From(principal));
            }

            problem ??= "The login token is not valid";
        }

        if (accepts.HasFlag(CredentialKinds.Grant) && wanted.PlaySessionId is { } session)
        {
            if (_grants.Find(session) is not { } grant)
            {
                problem ??= "The playback session is unknown or has ended";
            }
            else if (!grant.Covers(wanted))
            {
                problem ??= "The playback session is for something else";
            }
            else if (!await _logins.StillAllowAsync(http, grant.Caller).ConfigureAwait(false))
            {
                problem ??= "The login that started this playback no longer works";
            }
            else
            {
                _grants.Renew(session, _configuration.Current.GrantLifetime);
                return new Resolution(grant.Caller, Expires: grant.Expires);
            }
        }

        if (accepts.HasFlag(CredentialKinds.Tag) && MediaRequest.Query(http.Request, "tag") is { } tag)
        {
            var signed = await ReadTagAsync(http, tag, TagPurpose.Playback, wanted).ConfigureAwait(false);
            if (signed.Caller is not null)
            {
                return signed;
            }

            problem ??= signed.Problem;
        }

        if (accepts.HasFlag(CredentialKinds.AttachmentPass) && MediaRequest.Query(http.Request, PassName) is { } pass)
        {
            var signed = await ReadTagAsync(http, pass, TagPurpose.Attachment, wanted).ConfigureAwait(false);
            if (signed.Caller is not null)
            {
                return signed;
            }

            problem ??= signed.Problem;
        }

        // By address and not by anything the client sent, so failing here is no problem with what it sent.
        if (accepts.HasFlag(CredentialKinds.Playlist)
            && wanted.Playlist is { } playlist
            && _addresses.Trusted(http) is { } address
            && _playlists.Find(address, playlist, wanted.ItemId) is { } given
            && await _logins.StillAllowAsync(http, given.Caller).ConfigureAwait(false))
        {
            _playlists.Renew(address, playlist);
            return new Resolution(given.Caller, Expires: given.Expires);
        }

        return new Resolution(null, problem);
    }

    private static bool SendsLogin(HttpRequest request)
        => MediaRequest.Query(request, "ApiKey") is not null || _tokenInHeader.IsMatch(request.Headers.Authorization.ToString());

    private async Task<Resolution> ReadTagAsync(HttpContext http, string tag, TagPurpose purpose, MediaRequest wanted)
    {
        // While a transcode is running, Jellyfin serves that instead of the media source the tag names.
        if (wanted.RunsAnotherSource || _tags.Read(tag, purpose, wanted) is not var (caller, expires))
        {
            return new Resolution(null, "The tag is not one Lockdown signed for this item, or has expired");
        }

        return await _logins.StillAllowAsync(http, caller).ConfigureAwait(false)
            ? new Resolution(caller, Expires: expires)
            : new Resolution(null, "The login this tag was made for no longer works");
    }
}
