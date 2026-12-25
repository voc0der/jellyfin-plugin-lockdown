using Jellyfin.Plugin.Lockdown.Modules;

namespace Jellyfin.Plugin.Lockdown.Tests;

public class ModuleRegistryTests
{
    // The tables in section 4 of HANDOFF.md, written out again so that a slip in one shows.
    [Theory]
    [InlineData("VideoStreams", ModuleMode.LogOnly, "Videos.GetVideoStream Videos.GetVideoStreamByContainer")]
    [InlineData("AudioStreams", ModuleMode.LogOnly, "Audio.GetAudioStream Audio.GetAudioStreamByContainer")]
    [InlineData("Subtitles", ModuleMode.LogOnly, "Subtitle.GetSubtitle Subtitle.GetSubtitleWithTicks")]
    [InlineData("Attachments", ModuleMode.LogOnly, "VideoAttachments.GetAttachment")]
    [InlineData("LegacyHls", ModuleMode.Off, "HlsSegment.GetHlsVideoSegmentLegacy HlsSegment.GetHlsAudioSegmentLegacy")]
    [InlineData("LiveTvFiles", ModuleMode.Off, "LiveTv.GetLiveStreamFile LiveTv.GetLiveRecordingFile")]
    [InlineData("ItemImages", ModuleMode.Off, "Image.GetItemImage Image.GetItemImageByIndex Image.GetItemImage2")]
    [InlineData("NamedImages", ModuleMode.Off, "Image.GetArtistImage Image.GetGenreImage Image.GetGenreImageByIndex Image.GetMusicGenreImage Image.GetMusicGenreImageByIndex Image.GetPersonImage Image.GetPersonImageByIndex Image.GetStudioImage Image.GetStudioImageByIndex")]
    [InlineData("UserImages", ModuleMode.Off, "Image.GetUserImage Image.GetUserImageLegacy Image.GetUserImageByIndexLegacy")]
    [InlineData("PublicUsers", ModuleMode.Off, "User.GetPublicUsers")]
    [InlineData("PasswordLogin", ModuleMode.Off, "User.AuthenticateUserByName User.AuthenticateUser")]
    [InlineData("QuickConnect", ModuleMode.Off, "QuickConnect.GetQuickConnectEnabled QuickConnect.InitiateQuickConnect QuickConnect.GetQuickConnectState User.AuthenticateWithQuickConnect")]
    [InlineData("PasswordReset", ModuleMode.Off, "User.ForgotPassword User.ForgotPasswordPin")]
    [InlineData("ServerInfo", ModuleMode.Off, "System.GetPublicSystemInfo System.PingSystem TimeSync.GetUtcTime")]
    [InlineData("Branding", ModuleMode.Off, "Branding.GetBrandingOptions Branding.GetBrandingCss Image.GetSplashscreen")]
    [InlineData("PluginAssets", ModuleMode.Off, "Plugins.GetPluginImage Dashboard.GetDashboardConfigurationPage")]
    public void AModuleCoversWhatTheHandoffSays(string id, ModuleMode mode, string actions)
    {
        var registry = new ModuleRegistry();
        var module = registry.All.Single(candidate => candidate.Id == id);

        Assert.Equal(mode, module.Default);
        Assert.Equal(actions.Split(' '), module.Actions.Select(action => $"{action.Controller}.{action.Action}"));
        Assert.All(module.Actions, action => Assert.Same(module, registry.Find(action.Controller, action.Action)));
    }

    [Fact]
    public void ThereAreNoOthers() => Assert.Equal(16, new ModuleRegistry().All.Count);

    [Fact]
    public void AModuleHasTheModesOfItsGroupStrictestLast()
    {
        foreach (var module in new ModuleRegistry().All)
        {
            ModuleMode[] blocking = module.Id switch
            {
                "VideoStreams" or "AudioStreams" or "Subtitles" or "Attachments" or "LegacyHls" or "LiveTvFiles" => [ModuleMode.Enforce],
                "ItemImages" or "NamedImages" or "UserImages" => [ModuleMode.RequireTag, ModuleMode.RequireLogin],
                "PublicUsers" => [ModuleMode.Trim, ModuleMode.Hide],
                _ => [ModuleMode.RestrictToNetworks]
            };
            Assert.Equal([ModuleMode.Off, ModuleMode.LogOnly, .. blocking], module.Modes);
            Assert.Contains(module.Default, module.Modes);
            // Without this, a correct tag would be refused.
            Assert.Equal(module.Group == ModuleGroup.Images, module.LocateImage is not null);
        }
    }

    [Fact]
    public void AnythingElseIsNobodys()
    {
        var registry = new ModuleRegistry();

        Assert.Null(registry.Find("Items", "GetItems"));
        Assert.Null(registry.Find("Audio", "GetVideoStream"));
    }
}
