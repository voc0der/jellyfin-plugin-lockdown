# End-to-end harness

Signs in, looks at artwork, plays films and watches live TV in real clients, from a real Jellyfin with this repository's
build of the plugin, in throwaway containers and emulators.

| Client | Run by | In CI |
| --- | --- | --- |
| scripted requests, for every module and mode | `modes.spec.mjs` | yes |
| scripted requests, with the media modules on Enforce | `media.spec.mjs` | yes |
| scripted requests, for every kind of picture | `images.spec.mjs` | yes |
| scripted requests for live TV, and Jellyfin Web watching a channel | `livetv.spec.mjs` | yes |
| scripted requests from other networks, and Jellyfin Web's sign-in screen from one | `networks.spec.mjs` | yes |
| scripted requests, across a restart | `restart.spec.mjs` | yes |
| the user list, Jellyfin Web's sign-in screen, and the setup wizard of a new server | `users.spec.mjs` | yes |
| Jellyfin Web, and the settings page | `web.spec.mjs` | yes |
| asking a login for another plugin's endpoint, from the settings page | `endpoints.spec.mjs` | yes |
| what a stranger can tell about the plugins that are installed, and signing in from a new address | `hiding.spec.mjs` | yes |
| the settings page of the Webhook plugin, what it sends, and what is left when Lockdown is removed | `webhook.spec.mjs` | yes |
| Jellyfin for Android 2.7.3, both built-in players | `devices.mjs android` | no |
| Jellyfin for Android TV 0.20.3 | `devices.mjs android-tv` | no |
| Wholphin 1.1.2 | `devices.mjs wholphin` | no |

## What a pass means

The server is asked first without the plugin, then with it, so a difference between the two is the
plugin's doing. `harness/probes.mjs` has a request for every module, made with no login. With a module
off or only logging, its answers must match the first ones in status, headers and body.

Each client then signs in through its own screens, plays a film and watches a channel, while every media module
refuses strangers. The Android apps also pick their user from a trimmed list, and every picture needs its tag.
With a film, each must:

- be seen playing by Jellyfin itself, moving forward, and playing the file directly. A client that is
  refused may quietly ask for a transcode instead; Android TV does, so a film on the screen is not
  enough;
- have been answered 200 or 206 on every stream request;
- have sent exactly the credentials it is expected to send. If a new version of a client changes
  them, the run fails and says what it sent;
- where it sent a `tag` or `playSessionId`, have sent one that PlaybackInfo gave it;
- have been refused nothing else, on the wire or by Lockdown's own activity table. What a client is
  known to lose is listed with it, and the run fails if it was not refused;
- have received every picture it asked for, unless there is none.

The same request is then repeated without its credentials, and with only the ETag Jellyfin itself
made. Both must get 401.

With a channel, each must be seen playing it by Jellyfin, in the way it is expected to, and have sent exactly the
credentials it is expected to send, which for most segments is none. The television apps watch a second channel
as well, whose tuner Jellyfin takes to be on the internet. They ask for that one without a login, must be refused,
and must then play a transcode of it.

What a client sent is read off the wire by `harness/recorder.mjs`, a proxy between it and Jellyfin,
and not asked of the plugin.

## Running

Needs Docker, the .NET 10 SDK and Node.

```bash
cd tests/e2e
npm ci
npx playwright install chromium
npx playwright test
```

A run builds the plugin, makes its media with Jellyfin's own ffmpeg (cached in `.cache/media`), starts
Jellyfin and runs the tests. About four minutes once the image is cached; name a file to run
only that one, as in `npx playwright test media`. The specs share one server and change its settings, so
they run one after another.

There are three libraries: films, a private one that only the admin sees, and music. One film is H.264
and one VP9, because Playwright's Chromium cannot play H.264. A third has styled subtitles and the font
they name, and the private film is a copy of it. The private library also has a short film with chapters,
because Jellyfin takes pictures of those. Films, people, genres, studios, artists and users get a picture
each, and all of them are the same one: tags do not depend on what is in it.

The Webhook plugin, and those whose open endpoints Lockdown knows, are the released ones, pinned by SHA-256 in
`webhook.spec.mjs` and `harness/plugins.mjs`, and are kept in `.cache`. Webhook sends to
`harness/receiver.pl`, which runs in Jellyfin's container.

Live TV comes from `harness/tuner.pl`, which runs in Jellyfin's container and sends a test pattern to whoever
connects. A spec that needs it calls `addLiveTv`, and only a user made with `{ tv: true }` may watch.

`networks.spec.mjs` and `restart.spec.mjs` have Jellyfin trust the harness as a proxy, so that a request can come
from any address by saying so in `X-Forwarded-For`.

| Variable | Effect |
| --- | --- |
| `HARNESS_KEEP=1` | leave Jellyfin running, with what the harness knows about it in its `/tmp/lockdown-e2e.json` |
| `LOCKDOWN_E2E` | use that Jellyfin instead of starting one: `LOCKDOWN_E2E="$(docker exec lockdown-e2e-jellyfin cat /tmp/lockdown-e2e.json)"` |
| `HARNESS_BIND` | the address the published port listens on and tests connect to (default `127.0.0.1`); set it to the Docker host's address on your container's network when running the harness from inside a container |
| `JELLYFIN_IMAGE` | another Jellyfin image (default `jellyfin/jellyfin:12.4`) |

The admin is `admin` / `harness-admin-pw`. Every client gets a new user, because watching a film
changes what an app's home screen shows. Those users see the films, live TV if a test says so, and nothing else. A test that puts one
on the sign-in screen deletes it afterwards, because every other test would see it there. Jellyfin logs at
debug level, so that `restart.spec.mjs` can look for secrets in the log.

## The Android apps

```bash
cd tests/e2e
ANDROID_HOME=~/Android/Sdk node devices.mjs                       # all three
ANDROID_HOME=~/Android/Sdk node devices.mjs android-tv wholphin   # only these
```

Needs KVM and the Android SDK: platform tools, emulator, command-line tools, and the system images
`system-images;android-36;google_apis;x86_64` and `system-images;android-36;android-tv;x86_64`. It
takes about five minutes, and longer the first time, when it downloads the apps and creates the
emulators. The phone and the television run side by side, and Wholphin follows Android TV on the
television. Both are removed first: Wholphin puts films on the television's home screen, which goes on asking for
their pictures, with the tags of an earlier server.

The apps are the released APKs, pinned by SHA-256 in `harness/android.mjs`, `harness/android-tv.mjs`
and `harness/wholphin.mjs`, and are installed fresh each time. To test a newer one, change its `url`
and `sha256` there.

| Variable | Effect |
| --- | --- |
| `ANDROID_HOME` | the Android SDK (required) |
| `ANDROID_KEEP=1` | leave the emulators running for the next run |

The harness keeps its virtual devices, adb key and adb server to itself, in `.cache/android` and on
ports 5047, 5576 and 5578. It does not touch your own.

## What a run leaves

`test-results/evidence/` has files for each client listing its requests for streams, channels and pictures: the
URL without its credentials, the names of the credentials it carried, and the answer.
`test-results/devices/` has a screenshot of any app that failed, and beside it what Android said was on
the screen. Jellyfin's log is saved to `test-results/` when it is removed. A
Playwright trace of a failed browser test holds the login of a throwaway server.
