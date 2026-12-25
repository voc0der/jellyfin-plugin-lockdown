# Handoff: jellyfin-plugin-lockdown

Build a Jellyfin server plugin that puts authentication on the endpoints Jellyfin serves without it. Every group of endpoints is its own module, so an admin can protect none, any mix, or all of them.

Read this whole file before writing code. Section 9 says what to build first.

**Status of this document:** the facts come from reading the Jellyfin v12.4 source and the client source on 24 Dec 2026. Nothing here has been compiled or run. The code blocks are sketches. Anything marked **[verify]** needs proof on a real server before you rely on it.

## 1. Background

- Upstream issue: https://github.com/jellyfin/jellyfin/issues/13984 (split from #5415).
- Endpoints such as `/Videos/{id}/stream` have no `[Authorize]`. Anyone who knows an item ID can stream it. Item IDs are an MD5 of the item type plus its path, so they can be predicted if the path is known.
- Simply requiring a login token breaks official clients. Android TV sends no token on direct play, and its maintainer closed the request to add one: https://github.com/jellyfin/jellyfin-androidtv/issues/5895
- The plugin solves this by also accepting proof that the caller recently made an authenticated `PlaybackInfo` request for that item.

## 2. Goals and non-goals

**Goals**

1. Independent modules, each with its own mode. No module depends on another being enabled.
2. Built-in playback in official clients and Wholphin keeps working with the playback modules enforced.
3. No reverse proxy, server patch or client change needed.
4. An admin can see what would be blocked before blocking anything.
5. A Jellyfin upgrade never silently removes protection.

**Non-goals**

- Replacing Jellyfin login, adding 2FA, or adding SSO.
- Stopping someone who holds a valid login token. A copied URL containing a real `ApiKey` still works until that login is revoked.
- Rate limiting or IP banning.
- Making a public server safe by itself. Say this in the README.

## 3. Project setup

| Item | Value |
|---|---|
| Repo | `jellyfin-plugin-lockdown` |
| Assembly and namespace | `Jellyfin.Plugin.Lockdown` |
| Display name | Lockdown |
| Plugin GUID | `39ab642a-44c3-43b0-8352-a90a9394c4ae` |
| Target framework | `net10.0` |
| Packages | `Jellyfin.Controller` and `Jellyfin.Model` 12.4.0, both `ExcludeAssets=runtime` **[verify the versions are on NuGet]** |
| targetAbi | `12.4.0.0` |
| Licence | GPL-3.0 |
| Tests | xUnit |
| Extra dependencies | None. Use the .NET base library for HMAC and random bytes. |

You cannot reference `Jellyfin.Api`, so match its controllers by name, not type.

Useful references: `lostb1t/Gelato` (global MVC filters from a plugin) and `HolixPlay/jellyfin-plugin-holix` (token checks and item visibility). Learn from the approach. Check their licences before copying code.

## 4. Modules

Match on `ControllerActionDescriptor.ControllerName` and `ActionName`. Do not match on URL text: base URLs, casing and encoding make that easy to bypass. GET and HEAD share the same action, so both are covered.

### Group A: media

Modes: `Off`, `LogOnly`, `Enforce`.

| Module | Controller: actions | Default |
|---|---|---|
| `VideoStreams` | Videos: `GetVideoStream`, `GetVideoStreamByContainer` | LogOnly |
| `AudioStreams` | Audio: `GetAudioStream`, `GetAudioStreamByContainer` | LogOnly |
| `Subtitles` | Subtitle: `GetSubtitle`, `GetSubtitleWithTicks` | LogOnly |
| `Attachments` | VideoAttachments: `GetAttachment` | LogOnly |
| `LegacyHls` | HlsSegment: `GetHlsVideoSegmentLegacy`, `GetHlsAudioSegmentLegacy` | Off |
| `LiveTvFiles` | LiveTv: `GetLiveStreamFile`, `GetLiveRecordingFile` | Off |

### Group B: images

Modes: `Off`, `LogOnly`, `RequireTag`, `RequireLogin`.

| Module | Controller: actions | Default |
|---|---|---|
| `ItemImages` | Image: `GetItemImage`, `GetItemImageByIndex`, `GetItemImage2` | Off |
| `NamedImages` | Image: `GetArtistImage`, and `GetGenreImage`, `GetMusicGenreImage`, `GetPersonImage`, `GetStudioImage` plus the `...ByIndex` version of each of those four | Off |
| `UserImages` | Image: `GetUserImage`, `GetUserImageLegacy`, `GetUserImageByIndexLegacy` | Off |

### Group C: user list

| Module | Controller: actions | Modes | Default |
|---|---|---|---|
| `PublicUsers` | User: `GetPublicUsers` | `Off`, `LogOnly`, `Trim`, `Hide` | Off |

### Group D: pre-login endpoints

Clients call these before they have a token, so requiring a login would lock everyone out. The only blocking mode is restricting them to an IP allow list.

Modes: `Off`, `LogOnly`, `RestrictToNetworks`.

| Module | Controller: actions | Default |
|---|---|---|
| `PasswordLogin` | User: `AuthenticateUserByName`, `AuthenticateUser` | Off |
| `QuickConnect` | QuickConnect: `GetQuickConnectEnabled`, `InitiateQuickConnect`, `GetQuickConnectState`; User: `AuthenticateWithQuickConnect` | Off |
| `PasswordReset` | User: `ForgotPassword`, `ForgotPasswordPin` | Off |
| `ServerInfo` | System: `GetPublicSystemInfo`, `PingSystem`; TimeSync: `GetUtcTime` | Off |
| `Branding` | Branding: `GetBrandingOptions`, `GetBrandingCss`; Image: `GetSplashscreen` | Off |
| `PluginAssets` | Plugins: `GetPluginImage`; Dashboard: `GetDashboardConfigurationPage` | Off |

The settings page must explain that these modules block by network and do not require a login.

### Presets

Buttons on the settings page. They only fill in the form. The admin still presses Save.

- **Everything off**
- **Log only:** every module set to `LogOnly`
- **Recommended:** `VideoStreams`, `AudioStreams`, `Subtitles` and `Attachments` on `Enforce`; `PublicUsers` on `Trim`; the rest unchanged
- **Everything:** groups A to C at their strictest mode, group D on `RestrictToNetworks`. Show a warning first.

## 5. How a request is decided

### 5.1 Registration

Confirmed pattern: Gelato registers global filters this way.

```csharp
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddSingleton<ModuleRegistry>();
        services.AddSingleton<GrantStore>();
        services.AddSingleton<TagSigner>();
        services.AddSingleton<CredentialResolver>();
        services.AddSingleton<LockdownAuthorizationFilter>();
        services.AddSingleton<PlaybackInfoResultFilter>();
        services.AddSingleton<PublicUsersResultFilter>();
        services.AddHostedService<StartupAudit>();
        services.AddHostedService<GrantMaintenance>();

        services.PostConfigure<MvcOptions>(o =>
        {
            o.Filters.AddService<LockdownAuthorizationFilter>();
            o.Filters.AddService<PlaybackInfoResultFilter>();
            o.Filters.AddService<PublicUsersResultFilter>();
        });
    }
}
```

Check lifetimes: if a Jellyfin service you inject is scoped, resolve it from `HttpContext.RequestServices`.

### 5.2 Flow for groups A and B

`LockdownAuthorizationFilter : IAsyncAuthorizationFilter`

1. Not a mapped action, or the module is `Off`: return.
2. Kill switch is on (section 8): return.
3. Caller is in the module's exempt networks (empty by default): allow.
4. Try credentials in this order. The first valid one wins.
   1. **Normal login.** Evaluate Jellyfin's default policy with `IAuthorizationPolicyProvider.GetDefaultPolicyAsync()` and `IAuthorizationService.AuthorizeAsync(httpContext.User, null, policy)`. This keeps Jellyfin's remote access and parental schedule rules.
   2. **Legacy token.** See 5.3.
   3. **`playSessionId`** query value that matches a stored grant for this item.
   4. **Signed `tag`** query value for this item.
   5. **Attachment pass:** the `lockdown` query value, `Attachments` only.
   6. **Image tag:** group B in `RequireTag` only. See 5.7.
   7. **Recent login from the same IP**, only if the admin enabled it. See 5.8.
5. If the credential maps to a user and the route has an item, check the user may see it: `item.IsVisibleStandalone(user)`. Server API keys skip this. This is the same visibility check `PlaybackInfo` makes, so a legitimate client should not be affected.
6. No valid credential: 401. Valid user who cannot see the item: 404.
7. In `LogOnly`, record what would have happened and always allow.

Cache a decision for up to 30 seconds, keyed by a hash of the credential plus the item. Players make many range requests. Never cache a grant past its expiry.

### 5.3 Legacy `api_key`

Jellyfin 12 turns off `EnableLegacyAuthorization`, so it ignores the `api_key` query value and the `X-Emby-Token` and `X-MediaBrowser-Token` headers. The official Chromecast receiver still sends `api_key` for direct streams.

On **group A and B routes only**:

- Read the legacy value and accept only `^[A-Fa-f0-9]{32}$`, to prevent header injection. Jellyfin creates login tokens and API keys as 32-character hex GUIDs.
- Build a `DefaultHttpContext` whose `Authorization` header is `MediaBrowser Client="Lockdown", Token="<value>"` and pass its `Request` to `IAuthorizationContext.GetAuthorizationInfo(HttpRequest)`.
- Send only `Client` and `Token`. Sending `Device` or `Version` makes Jellyfin overwrite the real device record.
- This method does not reject disabled users. Check `PermissionKind.IsDisabled` yourself, then build a `ClaimsPrincipal` with the claims Jellyfin uses and run the default policy on it. Claim names are in `Jellyfin.Api/Constants/InternalClaimTypes.cs`: `Jellyfin-UserId`, `Jellyfin-DeviceId`, `Jellyfin-Device`, `Jellyfin-Client`, `Jellyfin-Version`, `Jellyfin-Token`, `Jellyfin-IsApiKey`, plus the standard name and role claims.

Do not turn legacy authorization back on for the server.

### 5.4 Playback grants

`PlaybackInfoResultFilter` runs on MediaInfo: `GetPlaybackInfo`, `GetPostedPlaybackInfo` and `OpenLiveStream`. The first two return `PlaybackInfoResponse`, the third `LiveStreamResponse`. All three already require a login. On a successful result, store a grant:

- `PlaySessionId`, a random GUID made by the server. For `OpenLiveStream`, take it from the request.
- User ID, or a marker for a server API key.
- Allowed item IDs: the requested item plus every returned media source ID that parses as a GUID.
- `LiveStreamId` values, client IP, and a hash of the login token.
- Expiry: 6 hours by default, configurable. Extend it on successful use and on `ISessionManager.PlaybackProgress`.

A `playSessionId` alone is never enough. The item must match too.

**Revocation:** on use, confirm the user is not disabled and the login still exists. `IDeviceManager.GetDevices(new DeviceQuery { UserId = ... })` returns the user's devices, whose tokens you can hash and compare. Changing a password, signing out or deleting a device should end access within 30 seconds.

Keep the store in memory, capped in size, with expired entries removed.

### 5.5 Signed `tag`

Official Android TV copies `MediaSource.ETag` from `PlaybackInfo` into `tag` on its direct-play URL and sends nothing else useful. Jellyfin accepts `tag` but never validates it.

- For matching clients, replace `ETag` in the response with a signed value. Match on the `Jellyfin-Client` claim, case-insensitive prefix, from a configurable list. Default: `Jellyfin for Android TV`. This is the exact name in its source, and debug builds add ` (debug)`.
- Do not rewrite it for everyone. Swiftfin compares ETags to match media versions.
- Contents: format version, expiry, user ID, item ID, media source ID, and a short hash of the login token. Sign with HMAC-SHA256 and encode as base64url. Compare signatures in constant time.
- Do **not** put the `PlaySessionId` or login token in the tag. It ends up in URLs and proxy logs.
- Make the key from 32 random bytes on first run and store it in the plugin data folder, readable only by the server user where the OS supports it. Do not put it in the plugin configuration, because that is returned by the API. Add a "Rotate key" button.
- Signed tags survive a server restart. In-memory grants do not.

**Do not mutate the media source object in place.** `PlaybackInfo` normally returns copies, but an auto-opened live stream may be a shared object. Clone it, then change the clone.

### 5.6 Attachments

`MediaAttachments[].DeliveryUrl` has no token, and Jellyfin Web uses it for subtitle fonts. When the module is not `Off`, append `?lockdown=<signed value>` in the PlaybackInfo filter, using the same format as 5.5 with a different purpose field so the two cannot be swapped. Subtitle delivery URLs already use a query string with `ApiKey` on the same path in the web client, so this should work. **[verify in the web client with styled ASS subtitles]**

### 5.7 Images

Many clients load images without a login, but most include an image `tag` that came from an authenticated response.

- `RequireTag`: allow a valid login or a correct tag. Compute the expected value with `IImageProcessor.GetImageCacheTag` and compare it to every image of that type on the item. Chapter images and user images have their own overloads.
- For `GetItemImage2` the tag is a route value. For the others it is a query value.
- If the item or image does not exist, let the request through so Jellyfin returns its normal 404.
- `RequireLogin` will cause blank images in several clients. Say so in the UI.
- A tag is weaker than a login: it does not expire until the image changes and is not tied to a user. Do not call it authentication in the UI.
- Wholphin requests profile pictures without a tag, so `UserImages` on `RequireTag` breaks those.
- Reverse proxies and browsers may serve images they cached earlier. Mention this in the README.

### 5.8 Recent login from the same IP

Off by default. When on, a request with no credential is allowed if the same IP made an authenticated request in the last N minutes (default 240), and that user can see the item.

This is the only way to support external players on Android TV and Wholphin, because those URLs contain nothing but IDs. It also lets in everyone behind the same public IP. State that next to the setting.

### 5.9 Public user list

- `Trim`: return new `UserDto` objects with only `Name`, `Id`, `ServerId`, `PrimaryImageTag`, `HasPassword` and `HasConfiguredPassword`. This drops last login and activity times, preferences, and the policy, which currently reveals who is an administrator.
- `Hide`: return an empty list. Users type their name.
- Do nothing until the setup wizard is finished. Jellyfin needs the full list then.
- **[verify]** that Web, Android TV, Wholphin and Swiftfin accept null `Policy` and `Configuration`.

### 5.10 Pre-login modules

- `RestrictToNetworks` uses one shared CIDR list. If the list is empty, refuse to save.
- Before saving a config that restricts `PasswordLogin`, check the admin's current IP is in the list. If not, refuse.
- Use `HttpContext.GetNormalizedRemoteIP()` from `MediaBrowser.Common`.
- Blocked requests get 403.
- Never block Lockdown's own settings page.

## 6. Traps

1. **Subtitle parameter override.** `GetSubtitle` and `GetSubtitleWithTicks` accept obsolete query values `itemId` and `mediaSourceId` that override the route. Check the item that will really be served (query first, then route), or a user could be authorized for one item and fetch another.
2. **Reverse proxies and IP rules.** If Jellyfin's Known Proxies setting is empty, Jellyfin ignores `X-Forwarded-For` and every request appears to come from the proxy. Any LAN or loopback exemption then exempts the whole internet. Keep exemptions empty by default. If a request has `X-Forwarded-For` while Known Proxies is empty, show a warning in the UI and ignore all IP-based allowances for it.
3. **Live TV loopback.** Jellyfin gives ffmpeg a URL to its own `/LiveTv/LiveStreamFiles/...` or `/LiveTv/LiveRecordings/...` with no token. For `LiveTvFiles`, allow requests from the server's own addresses that have no forwarding headers. The URL may use the LAN address, not `127.0.0.1`. Clients may also fetch these URLs directly, so test before recommending `Enforce`. The stream IDs are normally random GUIDs, so the risk of leaving this off is low.
4. **Legacy HLS.** Segments listed by `live.m3u8` carry no token. When DynamicHls: `GetLiveHlsStream` succeeds with a login, store a short grant for that client IP and item, and accept it for `LegacyHls`. Requests through different IPs, such as IPv4 and IPv6, will fail. Segment names are hard to guess, so this stays off by default.
5. **Acting for another user in `PlaybackInfo`.** An admin or API key can request playback info for another user. Bind the grant to the authenticated caller, not the `userId` parameter.
6. **`[Authorize]` routes stay untouched.** Never let a grant or tag unlock an endpoint Jellyfin already protects.
7. **Errors.** In `Enforce`, an unexpected exception returns 503 and logs an error. In `LogOnly`, it logs and allows. Never let an exception turn into an allow in `Enforce`.
8. **Secrets in logs.** Never log tokens, tags, `playSessionId` or full query strings.

## 7. What each client sends

From source, for direct play:

| Client | What it sends | Expected with group A enforced |
|---|---|---|
| Jellyfin Web, and wrappers for webOS, Tizen, desktop | `ApiKey` | Works |
| Swiftfin | `ApiKey` and `tag` | Works |
| Android phone app, built-in player | `Authorization` header | Works |
| Android phone app, external player | `playSessionId` | Works through a grant |
| Roku video | `Authorization` header | Works |
| Kodi add-on | `ApiKey` | Works |
| Android TV, built-in player | `tag` only | Works through the signed tag |
| Android TV, external player | IDs only | Blocked unless 5.8 is on |
| Wholphin, built-in player | `playSessionId` and `tag` | Works through a grant |
| Wholphin, external player | IDs only | Blocked unless 5.8 is on |
| Wholphin, videos in photo slideshows | Item ID only | Blocked unless 5.8 is on |
| Chromecast | `api_key` | Works through 5.3 |
| DLNA devices | Probably nothing | Needs an exempt network |

Put a user-facing version of this table in the README, updated with real test results.

## 8. Settings page and safety

**Settings page**

- One row per module: name, plain description, mode, and known client impact.
- Presets, exempt networks per group, pre-login allow list, grant lifetime, signed-tag client list, recent-IP toggle, rotate key.
- **Activity table:** the last 500 blocked or would-be-blocked requests with time, module, client name or user agent, IP, item name, reason and count. Group repeats. Keep it in memory only. Admins only.
- **Audit panel:** results of the startup audit below.
- The plugin's own API endpoints need Jellyfin's elevated policy (`RequiresElevation`).
- Send `Authorization: MediaBrowser Token="..."` from the page. Legacy headers do not work on Jellyfin 12.

**Startup audit**

At startup, read `IActionDescriptorCollectionProvider` and:

1. For every action in section 4 that no longer exists, mark its module **"Not protecting"** in red and log a warning.
2. List every endpoint that has no authorization and is not in a module, including those from other plugins, as **"Unclassified open endpoint"**. Lockdown does not block these. It only shows them.

This is what stops a Jellyfin upgrade from quietly removing protection.

**Kill switch**

If the environment variable `JELLYFIN_LOCKDOWN_DISABLED=true` is set, or a file named `lockdown.disabled` exists in the plugin data folder, allow everything and log it clearly at startup. Check the file at most every 10 seconds, so an admin can recover without a restart. Document it at the top of the README.

## 9. Build order

Stop and report after stages 0 and 2.

- **Stage 0: prove it works.** Smallest possible plugin on a real Jellyfin 12.4 container. Show that (a) a global filter registered by a plugin can return 401 on `/Videos/{id}/stream`, (b) a `PlaybackInfo` result can be changed, and (c) the changed `ETag` comes back as `tag` from Android TV, or from a scripted request if no device is available. If any of these fails, stop and report. The design depends on them.
- **Stage 1:** module registry, configuration, kill switch, startup audit, `LogOnly` for every module, activity table.
- **Stage 2:** `VideoStreams`, `AudioStreams`, `Subtitles`, `Attachments` with credentials 1 to 5, item visibility and revocation.
- **Stage 3:** `PublicUsers` and group B.
- **Stage 4:** `LegacyHls`, `LiveTvFiles`, group D, recent-IP option.
- **Stage 5:** README, `build.yaml`, `manifest.json`, CI build, release zip.

Suggested layout:

```
Jellyfin.Plugin.Lockdown/
  Plugin.cs
  ServiceRegistrator.cs
  Configuration/   PluginConfiguration.cs, configPage.html
  Modules/         ModuleRegistry.cs, ModuleDefinition.cs, ModuleMode.cs
  Credentials/     CredentialResolver.cs, LegacyTokenReader.cs, GrantStore.cs, TagSigner.cs, ImageTagVerifier.cs
  Filters/         LockdownAuthorizationFilter.cs, PlaybackInfoResultFilter.cs, PublicUsersResultFilter.cs
  Diagnostics/     StartupAudit.cs, ActivityLog.cs
  Api/             LockdownController.cs
tests/
  Jellyfin.Plugin.Lockdown.Tests/
  integration/     docker-compose.yml plus a scripted test run
```

Adding a module should mean adding one `ModuleDefinition`, with no change to the filter.

## 10. Acceptance tests

Run against a real Jellyfin 12.4 container with two users, where user B cannot see library X.

**Every module**

- [ ] `Off` behaves exactly like stock Jellyfin.
- [ ] `LogOnly` never changes a response and records the would-be block.
- [ ] Turning one module on has no effect on the others.
- [ ] Changing a mode works without a restart.

**Media, enforced**

- [ ] No credential: 401 for GET and HEAD, on both the plain and `.{container}` routes.
- [ ] Same result with a base URL, different casing, and encoded characters in the path.
- [ ] Valid `Authorization` header, `ApiKey`, and legacy `api_key`: 200, or 206 with a range header.
- [ ] Legacy `api_key` still gets 401 on `/Items`.
- [ ] `playSessionId` works for its own item and fails for any other.
- [ ] Signed `tag` works for its own item and fails when expired, altered, or used on another item.
- [ ] An attachment pass does not work as a `tag`, and the reverse.
- [ ] User B gets 404 for an item in library X with a valid token.
- [ ] Subtitle request with an allowed route item and a forbidden `itemId` query value: denied.
- [ ] After sign-out, or after the user is disabled, old grants and tags stop within 30 seconds.
- [ ] Seeking and pausing for longer than the cache time work.
- [ ] Transcoding still works, including subtitles.

**Images and users**

- [ ] `RequireTag` allows a correct tag and denies a wrong or missing one.
- [ ] Missing images still return 404.
- [ ] `Trim` returns no policy, configuration or activity dates.
- [ ] The setup wizard still works on a fresh server with every module on.

**Safety**

- [ ] The kill switch works without a restart.
- [ ] Saving a login restriction that excludes the admin's own IP is refused.
- [ ] With Known Proxies empty and `X-Forwarded-For` present, IP allowances are ignored.
- [ ] A forced exception gives 503 in `Enforce` and allows in `LogOnly`.
- [ ] A fake missing action is reported as "Not protecting".
- [ ] No secrets in the logs at debug level.

**Real devices, done by a person:** Web, Android TV, Wholphin, Chromecast, the Android phone app and Live TV. Mark untested clients as untested in the README.

## 11. Rules for whoever builds this

- Do not claim a client works unless it was tested. "Expected from source" is a valid status.
- Do not weaken a check to make a test pass. Report the conflict.
- If the source disagrees with this document, trust the source and note the difference.
- Do not publish a release or add the plugin to any repository list without the owner's approval.

## 12. Source versions read

Server facts are from tag `v12.4`. Client facts are from the latest commit on 24 Dec 2026: jellyfin-androidtv `befa516`, Wholphin `993188d`, jellyfin-web `e0b2c7b`, jellyfin-chromecast `c267782`. Plugin references: Gelato `94416d7`, Holix `2ad32c8`.
