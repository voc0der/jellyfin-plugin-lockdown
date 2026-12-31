using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Credentials;

namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// Every module, and the action names that lead to each.
/// </summary>
public sealed class ModuleRegistry
{
    private const CredentialKinds Playback =
        CredentialKinds.Login | CredentialKinds.LegacyToken | CredentialKinds.Grant | CredentialKinds.Tag;

    private static readonly ModuleMode[] _enforceable = [ModuleMode.Off, ModuleMode.LogOnly, ModuleMode.Enforce];
    private static readonly ModuleMode[] _tagged = [ModuleMode.Off, ModuleMode.LogOnly, ModuleMode.RequireTag, ModuleMode.RequireLogin];
    /// <summary>The module for plugins' settings pages and pictures.</summary>
    public const string PluginAssets = "PluginAssets";

    private static readonly ModuleMode[] _restrictable = [ModuleMode.Off, ModuleMode.LogOnly, ModuleMode.RestrictToNetworks];

    private readonly Dictionary<(string Controller, string Action), ModuleDefinition> _byAction;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleRegistry"/> class with every module.
    /// </summary>
    public ModuleRegistry()
        : this(BuiltIn())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleRegistry"/> class.
    /// </summary>
    /// <param name="modules">The modules.</param>
    public ModuleRegistry(IEnumerable<ModuleDefinition> modules)
    {
        All = modules.ToArray();
        _byAction = All
            .SelectMany(module => module.Actions, (module, action) => (Key: (action.Controller, action.Action), Module: module))
            .ToDictionary(entry => entry.Key, entry => entry.Module);
    }

    /// <summary>Gets every module, in the order an admin sees them.</summary>
    public IReadOnlyList<ModuleDefinition> All { get; }

    /// <summary>
    /// Finds the module that covers an action.
    /// </summary>
    /// <param name="controller">The controller's name.</param>
    /// <param name="action">The action's name.</param>
    /// <returns>The module, or <c>null</c> if none does.</returns>
    public ModuleDefinition? Find(string controller, string action) => _byAction.GetValueOrDefault((controller, action));

    private static ModuleAction[] Actions(string controller, params string[] names)
        => names.Select(name => new ModuleAction(controller, name)).ToArray();

    private static IEnumerable<ModuleDefinition> BuiltIn() =>
    [
        new()
        {
            Id = "VideoStreams",
            Name = "Video streams",
            Description = "Films, episodes and other video files, as clients play them directly.",
            ClientImpact = "Players opened outside Android TV and Wholphin stop working, and so do videos in Wholphin's photo slideshows: their addresses say nothing about who is asking. DLNA devices need an exempt network.",
            Group = ModuleGroup.Media,
            Actions = Actions("Videos", "GetVideoStream", "GetVideoStreamByContainer"),
            Modes = _enforceable,
            Default = ModuleMode.LogOnly,
            Accepts = Playback,
            Locate = MediaRequest.FromStream
        },
        new()
        {
            Id = "AudioStreams",
            Name = "Audio streams",
            Description = "Music and other audio files, as clients play them directly.",
            ClientImpact = "DLNA devices need an exempt network.",
            Group = ModuleGroup.Media,
            Actions = Actions("Audio", "GetAudioStream", "GetAudioStreamByContainer"),
            Modes = _enforceable,
            Default = ModuleMode.LogOnly,
            Accepts = Playback,
            Locate = MediaRequest.FromStream
        },
        new()
        {
            Id = "Subtitles",
            Name = "Subtitles",
            Description = "Subtitle files, including those taken out of a video.",
            ClientImpact = "Players opened outside Android TV and Wholphin may show no subtitles.",
            Group = ModuleGroup.Media,
            Actions = Actions("Subtitle", "GetSubtitle", "GetSubtitleWithTicks"),
            Modes = _enforceable,
            Default = ModuleMode.LogOnly,
            Accepts = Playback,
            Locate = MediaRequest.FromSubtitle
        },
        new()
        {
            Id = "Attachments",
            Name = "Attachments",
            Description = "Files inside a video, such as the fonts that styled subtitles need.",
            ClientImpact = "A client that builds these addresses itself, instead of using the one Jellyfin gives it, shows styled subtitles in a plain font.",
            Group = ModuleGroup.Media,
            Actions = Actions("VideoAttachments", "GetAttachment"),
            Modes = _enforceable,
            Default = ModuleMode.LogOnly,
            Accepts = Playback | CredentialKinds.AttachmentPass,
            Locate = MediaRequest.FromAttachment
        },
        new()
        {
            Id = "LegacyHls",
            Name = "Live HLS segments",
            Description = "Pieces of a live TV transcode, or of any transcode for some old clients. Their names are hard to guess.",
            ClientImpact = "A player may fetch the segments of a playlist that its address was given a moment ago. One that switches between IPv4 and IPv6 stops.",
            Group = ModuleGroup.Media,
            Actions = Actions("HlsSegment", "GetHlsVideoSegmentLegacy", "GetHlsAudioSegmentLegacy"),
            Modes = _enforceable,
            Accepts = CredentialKinds.Login | CredentialKinds.LegacyToken | CredentialKinds.Grant | CredentialKinds.Playlist,
            Locate = MediaRequest.FromSegment
        },
        new()
        {
            Id = "LiveTvFiles",
            Name = "Live TV files",
            Description = "Open live streams and recordings in progress. Stream IDs are normally random.",
            ClientImpact = "Jellyfin's own requests are let through. Android TV and Wholphin ask for a channel here without a login if its tuner is on the internet. Refused, they have the server transcode it, unless recent sign-ins are on.",
            Group = ModuleGroup.Media,
            Actions = Actions("LiveTv", "GetLiveStreamFile", "GetLiveRecordingFile"),
            Modes = _enforceable,
            Permission = PermissionKind.EnableLiveTvAccess,
            ServesItself = true
        },
        new()
        {
            Id = "ItemImages",
            Name = "Item images",
            Description = "Posters, backdrops and other artwork in a library.",
            ClientImpact = "Require an image tag: a client that leaves the tag out shows blanks; the ones tested send it. Require a login: artwork is blank in Jellyfin Web, Jellyfin for Android and Android TV, which send none with pictures.",
            Group = ModuleGroup.Images,
            Actions = Actions("Image", "GetItemImage", "GetItemImageByIndex", "GetItemImage2"),
            Modes = _tagged,
            Locate = MediaRequest.FromItem,
            LocateImage = ImageRequest.OfItem
        },
        new()
        {
            Id = "NamedImages",
            Name = "People, genre and studio images",
            Description = "Artwork found by name: artists, genres, music genres, people and studios.",
            ClientImpact = "The clients tested find these pictures by ID instead, which Item images covers.",
            Group = ModuleGroup.Images,
            Actions = Actions(
                "Image",
                "GetArtistImage",
                "GetGenreImage",
                "GetGenreImageByIndex",
                "GetMusicGenreImage",
                "GetMusicGenreImageByIndex",
                "GetPersonImage",
                "GetPersonImageByIndex",
                "GetStudioImage",
                "GetStudioImageByIndex"),
            Modes = _tagged,
            LocateImage = ImageRequest.OfName
        },
        new()
        {
            Id = "UserImages",
            Name = "Profile pictures",
            Description = "Users' profile pictures.",
            ClientImpact = "Require an image tag: Wholphin leaves it out, so its user list shows initials. Require a login: no sign-in screen shows pictures, because nobody has signed in yet.",
            Group = ModuleGroup.Images,
            Actions = Actions("Image", "GetUserImage", "GetUserImageLegacy", "GetUserImageByIndexLegacy"),
            Modes = _tagged,
            LocateImage = ImageRequest.OfUser
        },
        new()
        {
            Id = "PublicUsers",
            Name = "Public user list",
            Description = "The users on the sign-in screen. Jellyfin also says who is an administrator and when each was last active.",
            ClientImpact = "Trim: none known. Hide: sign-in screens list nobody, so users type their name.",
            Group = ModuleGroup.Users,
            Actions = Actions("User", "GetPublicUsers"),
            Modes = [ModuleMode.Off, ModuleMode.LogOnly, ModuleMode.Trim, ModuleMode.Hide]
        },
        new()
        {
            Id = "PasswordLogin",
            Name = "Password sign-in",
            Description = "Signing in with a user name and password.",
            ClientImpact = "Elsewhere, nobody can sign in with a password. Devices that are signed in already stay so.",
            Group = ModuleGroup.PreLogin,
            Actions = Actions("User", "AuthenticateUserByName", "AuthenticateUser"),
            Modes = _restrictable,
            LocksOut = true
        },
        new()
        {
            Id = "QuickConnect",
            Name = "Quick Connect",
            Description = "Signing in with a code approved on another device.",
            ClientImpact = "Elsewhere, sign-in screens do not offer Quick Connect.",
            Group = ModuleGroup.PreLogin,
            Actions =
            [
                .. Actions("QuickConnect", "GetQuickConnectEnabled", "InitiateQuickConnect", "GetQuickConnectState"),
                .. Actions("User", "AuthenticateWithQuickConnect")
            ],
            Modes = _restrictable
        },
        new()
        {
            Id = "PasswordReset",
            Name = "Password reset",
            Description = "Asking for a password reset, and using its PIN.",
            ClientImpact = "Elsewhere, nobody can ask for a password reset.",
            Group = ModuleGroup.PreLogin,
            Actions = Actions("User", "ForgotPassword", "ForgotPasswordPin"),
            Modes = _restrictable
        },
        new()
        {
            Id = "ServerInfo",
            Name = "Server information",
            Description = "The server's name, version and clock.",
            ClientImpact = "Elsewhere, clients cannot connect at all, even if they are signed in.",
            Group = ModuleGroup.PreLogin,
            Actions =
            [
                .. Actions("System", "GetPublicSystemInfo", "PingSystem"),
                .. Actions("TimeSync", "GetUtcTime")
            ],
            Modes = _restrictable,
            LocksOut = true
        },
        new()
        {
            Id = "Branding",
            Name = "Branding",
            Description = "The sign-in message, custom CSS and splash screen.",
            ClientImpact = "Elsewhere, sign-in screens go without their message, custom CSS and splash screen.",
            Group = ModuleGroup.PreLogin,
            Actions =
            [
                .. Actions("Branding", "GetBrandingOptions", "GetBrandingCss"),
                .. Actions("Image", "GetSplashscreen")
            ],
            Modes = _restrictable
        },
        new()
        {
            Id = PluginAssets,
            Name = "Plugin pages and images",
            Description = "Plugins' settings pages and pictures.",
            ClientImpact = "Elsewhere, plugins' settings pages do not open, except this one.",
            Group = ModuleGroup.PreLogin,
            Actions =
            [
                .. Actions("Plugins", "GetPluginImage"),
                .. Actions("Dashboard", "GetDashboardConfigurationPage")
            ],
            Modes = _restrictable,
            NeverRefuses = request => string.Equals(MediaRequest.Query(request, "name"), Plugin.PageName, StringComparison.OrdinalIgnoreCase)
        }
    ];
}
