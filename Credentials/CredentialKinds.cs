namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// What can show who is asking.
/// </summary>
[Flags]
public enum CredentialKinds
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>A login or API key, sent the way Jellyfin 12 expects.</summary>
    Login = 1,

    /// <summary>A login or API key sent one of the ways Jellyfin 12 ignores.</summary>
    LegacyToken = 2,

    /// <summary>The session ID of a playback this server set up.</summary>
    Grant = 4,

    /// <summary>A tag this plugin signed.</summary>
    Tag = 8,

    /// <summary>The pass this plugin adds to attachment addresses.</summary>
    AttachmentPass = 16,

    /// <summary>The address a signed-in caller was just given an HLS playlist at.</summary>
    Playlist = 32,

    /// <summary>A login sent as <c>X-Api-Key</c>, which Seerr Proxy takes from apps that make requests.</summary>
    ApiKeyHeader = 64
}
