namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// The kind of endpoint a module covers, which decides the rule its requests are held to.
/// </summary>
public enum ModuleGroup
{
    /// <summary>Video, audio, subtitles and the files that go with them.</summary>
    Media,

    /// <summary>Artwork and profile pictures.</summary>
    Images,

    /// <summary>The user list shown before anyone has signed in.</summary>
    Users,

    /// <summary>Endpoints a client needs before it can sign in.</summary>
    PreLogin,

    /// <summary>Everything else that asks for no login, most of it from other plugins. No module in the registry is one of these.</summary>
    OpenEndpoints
}
