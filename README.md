<p align="center">
  <img src="icon.png" alt="jellyfin-plugin-lockdown icon" width="180" />
</p>

# Jellyfin Lockdown

<p align="center">
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown">
    <img src="https://img.shields.io/badge/since-12%2F24%2F2026-2563EB?style=flat-square&logo=github&logoColor=white" alt="Since" />
  </a>
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown/releases/latest">
    <img src="https://img.shields.io/github/v/release/voc0der/jellyfin-plugin-lockdown?label=&style=flat-square&logo=github" alt="Release" />
  </a>
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown/blob/main/manifest.json">
    <img src="https://img.shields.io/badge/jellyfin-12.4%2B-AA5CC3?style=flat-square&logo=jellyfin" alt="Jellyfin Version" />
  </a>
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown/tree/main/tests">
    <img src="https://img.shields.io/badge/coverage-100%25-brightgreen?style=flat-square&logo=dotnet" alt="Coverage" />
  </a>
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown/actions/workflows/codeql.yml">
    <img src="https://img.shields.io/github/actions/workflow/status/voc0der/jellyfin-plugin-lockdown/codeql.yml?branch=main&label=codeql&style=flat-square&logo=githubactions" alt="CodeQL" />
  </a>
  <a href="https://github.com/voc0der/jellyfin-plugin-lockdown/issues">
    <img src="https://img.shields.io/github/issues/voc0der/jellyfin-plugin-lockdown?color=DAA520&style=flat-square&logo=github" alt="Issues" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/github/license/voc0der/jellyfin-plugin-lockdown?label=&color=97CA00&style=flat-square&logo=opensourceinitiative" alt="License" />
  </a>
</p>

A Jellyfin plugin that puts authentication on the endpoints Jellyfin serves without it, and hides your plugins from
people who are not signed in.

> [!TIP]
> **Locked out?** Create an empty file called `lockdown.disabled` in the `lockdown` folder inside
> Jellyfin's data folder (`/config/data/lockdown/lockdown.disabled` in the official container). Lockdown
> stops blocking within 10 seconds, with no restart. Delete the file to turn it back on. Starting
> Jellyfin with the environment variable `JELLYFIN_LOCKDOWN_DISABLED=true` does the same.

> Tested on a throwaway server, in a browser and on emulated Android devices, but not on a real television,
> phone or Chromecast. [Clients](#clients) says what was tried. Start with Log only.

> [!IMPORTANT]
> Lockdown does not make a public server safe by itself. It does not replace Jellyfin's login, it does
> not limit password guessing, and a copied URL with a real `ApiKey` in it works until that login is
> revoked.

<p align="center">
  <img src="docs/images/lockdown-settings.png" alt="The top of Lockdown's settings page, with a mode and the known impact for each module" width="880" />
</p>
<p align="center">
  <em>Each module has its own mode, and says what it is known to break</em>
</p>

<p align="center">
  <img src="docs/images/lockdown-activity.png" alt="Lockdown's activity table, listing blocked requests with their client, address, item and reason" width="880" />
</p>
<p align="center">
  <em>What was blocked, or would have been, and why</em>
</p>

## Why

Anyone who knows an item's ID can stream it from a Jellyfin server without logging in
([jellyfin#13984](https://github.com/jellyfin/jellyfin/issues/13984)). Requiring a login on those
endpoints breaks official clients: Jellyfin for Android TV sends none with its video requests.
Lockdown also accepts proof that the caller has just asked Jellyfin, with a login, to play that item,
so those clients keep working with no reverse proxy, server patch or client change.

## Installation

Requires Jellyfin 12.4. Add this repository under **Dashboard > Plugins > Repositories**, install **Lockdown**
from the catalog, and restart.

```
https://raw.githubusercontent.com/voc0der/jellyfin-plugin-lockdown/main/manifest.json
```

Then open **Dashboard > Plugins > Lockdown**. To begin with it blocks nothing: the four playback modules only log.

### Manual

1. Download the ZIP from the [releases page](https://github.com/voc0der/jellyfin-plugin-lockdown/releases)
2. Extract it into `<jellyfin-data>/plugins/`
3. Restart Jellyfin

To build the ZIP yourself, run `./build.sh`. It runs the tests and writes the archive to `artifacts/`.

### Removing it

Uninstall it from the dashboard and restart, and Jellyfin behaves as it did before. Its settings stay in
`plugins/configurations`, and its key in the `lockdown` folder, in case you install it again. You can delete both.

## What it protects

Each module is set on its own, under Dashboard, Plugins, Lockdown. A change takes effect at once.

| Module | Covers | Can be set to | Starts as |
| --- | --- | --- | --- |
| Video streams | films and episodes, played directly | Off, Log only, Enforce | Log only |
| Audio streams | music, played directly | Off, Log only, Enforce | Log only |
| Subtitles | subtitle files | Off, Log only, Enforce | Log only |
| Attachments | files inside a video, such as subtitle fonts | Off, Log only, Enforce | Log only |
| Live HLS segments | pieces of a live TV transcode, or of any transcode for some old clients | Off, Log only, Enforce | Off |
| Live TV files | open live streams, and recordings in progress | Off, Log only, Enforce | Off |
| Item images, people, genre and studio images, profile pictures | artwork | Off, Log only, Require an image tag, Require a login | Off |
| Public user list | the users on the sign-in screen | Off, Log only, Trim, Hide | Off |
| Password sign-in, Quick Connect, password reset, server information, branding, plugin pages | what clients need before anyone has signed in | Off, Log only, Restrict to networks | Off |

- **Log only** lets every request through and lists those that would have been refused. Use your
  clients for a few days, then read the activity table before choosing anything stricter.
- **Enforce** answers 401 to anyone who cannot show who they are, and 404 to a user who may not see
  the item.
- **Require an image tag** also lets a picture through to anyone who has its tag. Jellyfin puts that tag in the
  picture's address when it tells a signed-in client about an item. It is weaker than a login: it stays the
  same until the picture changes, and anyone who is sent the address can open it.
- **Require a login** takes no tag. Several clients then show no artwork.
- **Trim** keeps the names and pictures on the user list. It leaves out who is an administrator, when each
  user was last active, and their settings. **Hide** sends an empty list, so users type their name.
- **Restrict to networks** answers 403 to anyone who is not on the pre-login allow list. It asks for no
  login, because nobody has one yet. See [Restricting sign-in to your networks](#restricting-sign-in-to-your-networks).

The buttons at the top of the page fill in the form for you, and change nothing until you save.
**Recommended** is Enforce for the media modules and Trim for the user list. **Everything** picks the strictest
mode of each module, and warns you first: expect blank artwork, and nobody outside the allow list can connect.
Both also [hide your plugins](#hiding-plugins) and set the [other open endpoints](#other-open-endpoints) that Lockdown
knows. **Log only** and **Everything off** do the opposite.

At startup Lockdown compares its modules with the endpoints the server really has. If a Jellyfin
upgrade renames one, its module is marked **Not protecting** on the settings page and in the log. The
page also lists any other endpoint that asks for no login, including those of other plugins.

## Clients

With every media module on Enforce, on Jellyfin 12.4.0, playing a film:

| Client | Status | What identifies it |
| --- | --- | --- |
| Jellyfin Web | works, tested, with styled subtitles and their fonts | its login |
| Jellyfin for Android 2.7.3, integrated player | works, tested | its login |
| Jellyfin for Android 2.7.3, web player | works, tested | its login |
| Jellyfin for Android TV 0.20.3 | works, tested | a tag Lockdown signs for it |
| Wholphin 1.1.2 | works, tested | its playback session |
| Jellyfin for Android, external player | not tested; expected to work | its playback session |
| webOS, Tizen and desktop apps built on Jellyfin Web | not tested; expected to work | their login |
| Swiftfin, Kodi add-on, Roku | not tested; expected to work | their login |
| Chromecast | not tested; expected to work | its login, sent the old way (`api_key`) |
| Android TV and Wholphin, external players | expected not to work, unless [recent sign-ins](#recent-sign-ins) are on | nothing: the address holds only IDs |
| Wholphin, videos in photo slideshows | expected not to work | nothing |
| DLNA devices | not tested; expected to need an exempt network | nothing |

The same settings, watching live TV:

| Client | Tuner in your network | Tuner on the internet |
| --- | --- | --- |
| Jellyfin Web | works, tested | not tested; expected to work |
| Jellyfin for Android 2.7.3, both built-in players | works, tested | not tested; expected to work |
| Jellyfin for Android TV 0.20.3 | works, tested | works, tested, but the server has to transcode |
| Wholphin 1.1.2 | works, tested | works, tested, but the server has to transcode |
| Any other client | not tested | not tested |

Android TV and Wholphin first ask for an internet channel without a login. When that is refused, they ask the
server to transcode it, which takes a few seconds and is expected to fail for a user who may not transcode. With
[recent sign-ins](#recent-sign-ins) on they play it directly.

The same clients with the user list on Trim and all three image modules on Require an image tag:

| Client | Artwork | Sign-in screen | With Require a login instead |
| --- | --- | --- | --- |
| Jellyfin Web | works, tested | works, tested | expected to be blank |
| Jellyfin for Android 2.7.3 | works, tested | works, tested | expected to be blank |
| Jellyfin for Android TV 0.20.3 | works, tested | works, tested | expected to be blank |
| Wholphin 1.1.2 | works, tested | works, tested, with initials in place of profile pictures | artwork expected to work: it sends its login |
| Swiftfin | not tested | not tested; expected to work | not tested |

"Expected" comes from reading each client's source code, or from what it was seen to send, not from trying
it. "Tested" means the released app, in a browser or an Android emulator, played a film directly, without
transcoding, while Lockdown refused the same request from anyone else. For live TV it means that the channel
played, and for pictures that the app received every one it asked for. No real television, phone or Chromecast
has been tried.

## Restricting sign-in to your networks

The last six modules cover what a client needs before anyone has signed in, so they cannot ask for a login.
Restrict to networks lets only the addresses on the **pre-login allow list** use them. The list is one for all six.

| Module | What people elsewhere lose |
| --- | --- |
| Password sign-in | signing in with a password; devices that are signed in already stay so |
| Quick Connect | signing in with a code |
| Password reset | asking for a new password |
| Server information | everything: clients cannot connect at all, even if they are signed in |
| Branding | the sign-in screen's message, custom CSS and splash screen |
| Plugin pages | the settings pages of plugins, except Lockdown's own |

Lockdown does not save an empty list for a module that is restricted, and does not save a list without your own
address if it restricts password sign-in or server information. The settings page shows the address you are at.
If your address changes later and you are shut out, use the file at the top of this page.

## Recent sign-ins

Off unless you turn it on. Some players say nothing about who is asking, such as those opened from Android TV or
Wholphin. With this on, Lockdown lets such a request through if someone who may see the item was signed in at
the same address in the last 4 hours, or as long as you set.

It cannot tell people at one address apart. Everyone behind the same public address, such as a household, an office
or a mobile network, gets in as well. API keys do not count as someone signed in.

The activity table lists each player let in this way, with its address and the user whose sign-in it was, unless its
module is on Log only. [Notifications](#notifications) include them too.

## Hiding plugins

Off unless you turn it on. With **Hide plugins from strangers** on, nobody can tell from outside which plugins you have:

- every address of a plugin answers like one that does not exist, whether it is open or asks for a login;
- so do the settings pages and icons of plugins, Lockdown's included, and the list of Jellyfin's API at `/api-docs`;
- Jellyfin Web's page comes without the scripts and styles that plugins add to it.

A stranger is anyone who sends no valid login, from an address where nobody was signed in during the last 24 hours.
Browsers send no login with scripts, styles and pictures, so the address has to count as well. Everyone behind the same
public address as someone who is signed in sees plugins, and so do the addresses on the pre-login allow list.

- **Signing in** still works with SSO Authentication, from its buttons and automatically. The addresses that needs stay
  visible. After a password or Quick Connect from a new address, Jellyfin Web loads its page once more, and then has
  everything that plugins add.
- **The sign-in screen** has nothing from plugins for strangers, such as the animations of Seasonals.
- **An endpoint that has to answer strangers**, such as one that another server calls or one of another sign-in plugin,
  can be left visible in the list of [other open endpoints](#other-open-endpoints). The activity table lists each open
  endpoint that a stranger was not shown.
- **Behind a reverse proxy**, add it to Known Proxies in Jellyfin's networking settings first, and restart Jellyfin.
  Lockdown does not save this setting while it cannot tell your own address, and says which address Jellyfin has instead.
- **After Jellyfin restarts**, an address is known again as soon as someone signed in there uses it.

The sign-in screen still shows that this is a Jellyfin server, and your own login message and custom CSS.

## Other open endpoints

The settings page also lists every other endpoint that answers without a login. Jellyfin 12.4 has none of its own left
there, so these come from your other plugins. Tick one, and Lockdown answers it only for people who are signed in and
for API keys. Nothing is ticked until you do it.

Many have to stay open. Nobody is signed in yet when a sign-in page loads, and browsers send no login with scripts,
styles and pictures. [Hiding plugins](#hiding-plugins) keeps strangers from those as well. The page says what to do with
the ones below, and **Recommended** and **Everything** set them for you:

| Plugin | Endpoints | With a login required |
| --- | --- | --- |
| Wholphin | the check whether the plugin is there | works, so the presets tick it |
| Seerr Proxy | requests to Seerr | works, so the presets tick it |
| Arr Calendar | the script | there is no Calendar |
| | artwork | pictures stay blank |
| JavaScript Injector | public scripts | they do not run |
| | the settings page's style and editor | the page loses its layout and its code editor |
| Seasonals | settings and files | there are no animations |
| Seerr Integration | the script | there are no Requests |
| SSO Authentication | OpenID and SAML sign-in | nobody can sign in with them |
| | provider names, and the pages | nobody can link an account |
| ytdl-material | the script | **Show all libraries** is gone from the user settings |
| | the video stream | videos do not play. The plugin answers only Jellyfin itself |

Newer versions of Arr Calendar, Seerr Integration and ytdl-material ask for a login with their scripts and artwork
themselves, and those are then no longer listed. The presets leave any endpoint that is not in the table as it is. To see
what one does with a login required, tick it, use your clients, and look for its path in the activity table.

Lockdown remembers a tick even while the plugin is not installed. If a plugin renames an endpoint, the settings page and
the server log say that the old one is no longer protected.

## Notifications

With Jellyfin's [Webhook](https://github.com/jellyfin/jellyfin-plugin-webhook) plugin installed, Lockdown can tell you
when it blocks something, or lets in a player on a [recent sign-in](#recent-sign-ins). Open **Dashboard > Plugins >
Webhook**, add a destination, and tick **Plugin Alerts** among its notification types. For a service that takes JSON,
such as Apprise, use a Generic destination with the request header `Content-Type: application/json` and this template:

```handlebars
{"title": "{{{Name}}}", "body": "{{{Description}}}", "type": "warning"}
```

> **Blocked by Lockdown**<br>
> Jellyfin Android TV at 192.168.1.20 was refused Big Buck Bunny (Video streams). The tag is not one Lockdown signed for
> this item, or has expired. 2 other kinds of request were blocked too.

> **Let in by Lockdown**<br>
> VLC/3.0.21 at 192.168.1.20 was given Big Buck Bunny (Video streams). Nothing says who is asking, but alice was signed
> in at this address.

- Nothing is sent for modules on Log only.
- A message goes out within 10 seconds, and then at most one of each kind every 5 minutes. The same client, blocked or
  let in at the same address for the same reason, is sent once a day. The activity table has the rest.
- Templates can also use `Module`, `ClientName`, `RemoteEndPoint` (the address), `Item`, `Reason`, `Others` (how many
  other kinds of request were blocked or let in), `ServerName`, `ServerId`, `ServerVersion`, `Timestamp`,
  `UtcTimestamp` and `Level`. `NotificationType` is `LockdownBlocked` or `LockdownLetIn`, to tell them apart in a
  template that other events share. Other plugins may send theirs under Plugin Alerts as well.
- If you remove Lockdown, Webhook keeps its destinations and goes on sending its other events.

## Good to know

- **Signing out** ends access within 30 seconds, and so does a new password, a disabled user or a
  hidden library. A stream that is already running is not cut off.
- **Restarting Jellyfin** ends playback sessions, so Wholphin has to reopen what it was playing. Signed
  tags survive a restart. Adding `Wholphin` to the clients that get a signed tag should avoid this, but
  has not been tested.
- **Signed tags last 6 hours** from when playback starts, or as long as you set. Seeking after that, on
  Android TV, needs the film to be reopened.
- **Exempt networks and reverse proxies.** Add your proxy to Known Proxies in Jellyfin's networking settings
  first. Without that every request seems to come from the proxy, and exempting the proxy's address would
  exempt everyone. Lockdown goes by the address that Jellyfin works out, unless the `X-Forwarded-For` header
  says that this address passed the request on for another. Exempt networks, the allow list and recent sign-ins
  then ignore the request, which covers proxies that send the header but are not listed.
- **Several proxies in a row** work if the last one passes on the caller's address, as nginx does with
  `set_real_ip_from` and `real_ip_header`. Only that last one has to be under Known Proxies. Otherwise add every one.
- **A proxy on Jellyfin's own machine** should send `X-Forwarded-For`. Jellyfin reads live TV from itself without a
  login, so Lockdown lets the server's own addresses do that, and a proxy that sends no such header looks the same.
- **Live TV is tied to an address.** The pieces of a channel carry no login in Jellyfin Web, so Lockdown lets the
  address that was given the playlist fetch them, for 15 minutes after the last one. A client that switches
  between IPv4 and IPv6 while it plays stops.
- **Cached pictures.** Browsers, apps and reverse proxies keep pictures for up to a year. They may go on showing
  one they already have after Lockdown would refuse it. Clear a proxy's cache when you turn an image module on.
- **Profile pictures and the user list.** Jellyfin gives the tags of profile pictures to anyone who asks for the
  user list, and Trim keeps them so that sign-in screens work. Hide the list to keep them private.
- **Missing pictures** are still answered 404 with Require an image tag, so a stranger who guesses an item's ID
  or a person's name can tell whether there is a picture. Require a login does not tell them.
- **Log only is not entirely passive.** While a media module is on, Lockdown adds a pass to the addresses
  of attachments, and gives a signed tag to the clients on the list. Without them it could not tell
  which requests Enforce would refuse.
- The key that signs tags is in the `lockdown` folder, readable only by the server. **Rotate key** on the settings
  page replaces it.

## Development

See [CONTRIBUTING.md](CONTRIBUTING.md) for building and testing, and
[tests/e2e/README.md](tests/e2e/README.md) for the harness that runs the clients above.

## License

[GPL-3.0](LICENSE)
