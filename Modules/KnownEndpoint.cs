namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// Whether an open endpoint can ask for a login.
/// </summary>
public enum EndpointAdvice
{
    /// <summary>Nothing is known about it.</summary>
    Unknown,

    /// <summary>Everything that calls it still works with a login required.</summary>
    RequireLogin,

    /// <summary>Something that calls it sends no login, and stops working.</summary>
    KeepOpen,

    /// <summary>People sign in with it, so strangers need it too.</summary>
    SignIn
}

/// <summary>
/// What is known about an open endpoint of another plugin. The settings page shows it, and its presets go by it.
/// Add one only after trying it with a login required, with every client that calls it.
/// </summary>
/// <param name="Advice">Whether it can ask for a login.</param>
/// <param name="Note">Why, for an admin.</param>
public sealed record KnownEndpoint(EndpointAdvice Advice, string Note)
{
    private const string Script = "Keep open. Jellyfin Web loads this script without a login. Newer versions of the plugin ask for one.";
    private const string LinkingPage = "Keep open. The page where people link their account asks for it without a login.";
    private const string InjectorPage = "Keep open. The plugin's settings page loads it without a login.";
    private const string Animations = "Keep open. Jellyfin Web asks for it without a login, also on the sign-in screen.";

    private static readonly KnownEndpoint _unknown = new(EndpointAdvice.Unknown, string.Empty);

    /// <summary>
    /// Gets the known endpoints by the name that <see cref="OpenEndpoint.IdOf"/> gives them.
    /// </summary>
    public static IReadOnlyDictionary<string, KnownEndpoint> All { get; } = new Dictionary<string, KnownEndpoint>(StringComparer.Ordinal)
    {
        ["Jellyfin.Plugin.ArrCalendar/ArrCalendar.GetClientFile"] = Open(Script),
        ["Jellyfin.Plugin.ArrCalendar/ArrCalendar.GetImage"] = Open("Keep open. Browsers load pictures without a login. Newer versions of the plugin ask for one."),
        ["Jellyfin.Plugin.JavaScriptInjector/JavaScriptInjector.GetConfigPageStylesheet"] = Open(InjectorPage),
        ["Jellyfin.Plugin.JavaScriptInjector/JavaScriptInjector.GetPublicScript"] = Open("Keep open. It holds the scripts that are set to run without a login."),
        ["Jellyfin.Plugin.JavaScriptInjector/JavaScriptInjector.GetVendorAsset"] = Open(InjectorPage),
        ["Jellyfin.Plugin.Seasonals/Seasonals.GetConfig"] = Open(Animations),
        ["Jellyfin.Plugin.Seasonals/Seasonals.GetResource"] = Open(Animations),
        ["Jellyfin.Plugin.SeerrIntegration/SeerrIntegration.GetClientFile"] = Open(Script),
        ["Jellyfin.Plugin.SeerrProxy/SeerrProxy.ForwardApiRequest"] = new(EndpointAdvice.RequireLogin, "Can be ticked. It asks for a login itself, and Lockdown keeps those without one from reaching it."),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.OidAuth"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.OidChallenge"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.OidPost"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.OidProviderNames"] = Open(LinkingPage),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.SamlAuth"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.SamlChallenge"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.SamlPost"] = SignIn(),
        ["Jellyfin.Plugin.SsoAuthentication/SSO.SamlProviderNames"] = Open(LinkingPage),
        ["Jellyfin.Plugin.SsoAuthentication/SSOViews.GetView"] = new(EndpointAdvice.SignIn, "Keep open. Automatic sign-in and the page where people link their account come from it."),
        ["Jellyfin.Plugin.Wholphin/Wholphin.Public"] = new(EndpointAdvice.RequireLogin, "Can be ticked. Wholphin sends its login."),
        ["Jellyfin.Plugin.YtdlMaterial/Stream.GetStream"] = Open("Keep open. Jellyfin fetches videos from it. It answers nobody else."),
        ["Jellyfin.Plugin.YtdlMaterial/UserSettings.GetClientScript"] = Open(Script)
    };

    /// <summary>
    /// Finds what is known about an endpoint.
    /// </summary>
    /// <param name="id">The name it is saved under.</param>
    /// <returns>What is known, which may be nothing.</returns>
    public static KnownEndpoint Find(string id) => All.GetValueOrDefault(id, _unknown);

    private static KnownEndpoint Open(string note) => new(EndpointAdvice.KeepOpen, note);

    private static KnownEndpoint SignIn() => new(EndpointAdvice.SignIn, "Keep open. People sign in with it.");
}
