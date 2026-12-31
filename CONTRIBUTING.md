# Contributing to *jellyfin-plugin-lockdown*

Issues and pull requests are welcome!

## Getting Started

1. Fork the repository
2. Create a feature branch from `main`
3. Make your changes
4. Submit a pull request

## How it is put together

- `Modules/ModuleRegistry.cs` lists every module. Adding one is adding a `ModuleDefinition` there: the
  filter, the settings page and the startup audit all read that list. A module offers only the modes
  that work, because one that does nothing would tell an admin they are protected.
- `Filters/LockdownAuthorizationFilter.cs` runs before every action in the server. It finds the module
  that covers the action and asks the rule for that kind of module, in `Rules/`.
- `Modules/MediaRequest.cs` works out what Jellyfin will really serve, which can differ from the item
  in the path. Check the item it returns and never the path.
- `Modules/ImageRequest.cs` does the same for pictures, and `Credentials/ImageTagVerifier.cs` compares the
  tag. When part of an address cannot be read, refuse it: never take it for a picture that is missing.
- `Filters/PlaybackInfoFilter.cs` notes what each client was offered to play, and hands out signed tags.
- `Filters/LivePlaylistFilter.cs` notes who was given the playlist of a live transcode. Its segments have
  addresses with no credentials in them, and Jellyfin ignores the item in such an address, so
  `MediaRequest.FromSegment` asks Jellyfin which transcode the segment belongs to.
- `Filters/RecentLoginFilter.cs` notes at which address each user was signed in, if recent sign-ins are on or plugins are
  hidden.
- `Rules/NetworkRule.cs` judges the pre-login modules by address alone. `Rules/ClientAddress.cs` is the only place
  that decides whether an address can be believed. A module that could shut an admin out sets `LocksOut`, and
  is then not saved without that admin's own address on the list.
- `Filters/PublicUsersResultFilter.cs` cuts down the user list. Android clients cannot read a user without
  every field that their SDK calls required, so check there before leaving out another.
- `Notifications/ActivityNotifier.cs` reads the activity table now and then and hands what is new to the Webhook plugin,
  through `Notifications/WebhookBridge.cs`. `Filters/WebhookPageFilter.cs` offers the event on Webhook's settings page.
  Never have Webhook save an event type it does not have itself: it would lose all its settings at the next start.
- `Modules/OpenEndpoint.cs` finds the open endpoints that no module covers. `Rules/LoginRule.cs` asks a login for those an
  admin has ticked. They are saved by assembly, controller and action name, so a tick outlives a missing plugin.
- `Modules/KnownEndpoint.cs` says which of them can ask for a login, for the settings page and its presets. Try an endpoint
  with every client that calls it before adding it, and add its plugin to `tests/e2e/harness/plugins.mjs`. What people
  sign in with is `SignIn`, and is never hidden.
- `Rules/Strangers.cs` decides whom plugins are hidden from. `Filters/HiddenEndpointPolicy.cs` takes a plugin's endpoints
  out of routing, so the server gives the answer it has for an address that does not exist: never write that answer
  here, or it can be told apart. `Filters/HiddenPluginPageFilter.cs` does settings pages and icons.
- `Filters/StrangerPage.cs` runs before everything that other plugins put in front of the server, and takes what they added
  out of Jellyfin Web's page. `Filters/strangerPage.js` loads the page again once someone has signed in.
- `KillSwitch.cs` is the way back in for an admin who is locked out. Nothing may refuse a request before it is asked.
- `Credentials/` checks everything a caller can use to show who they are.

Except in Log only, a failure must refuse the request. Never log a token, tag, playback session or query string.

## Building

```bash
dotnet build --configuration Release
```

## Testing

Three layers. The C# tests live outside the plugin project's directory so that `dotnet build` at
the repository root still resolves to the plugin alone, so give them an explicit path:

```bash
dotnet test tests/Jellyfin.Plugin.Lockdown.Tests --configuration Release
```

`tests/e2e` runs the plugin in a real Jellyfin, compares every module with the same server without the
plugin, signs in, plays films and watches a channel in Jellyfin Web, and sets up a new server. CI runs it for every change
to the plugin's code.

`tests/e2e/devices.mjs` plays a film and live TV in the released Jellyfin for Android, Jellyfin for Android TV
and Wholphin, in Android emulators. CI does not run it. Run it yourself after any change to what is
refused, or to what PlaybackInfo returns: the television apps send no login with a video request,
so they are the first to break. See [tests/e2e/README.md](tests/e2e/README.md).

## Fuzzing

The fuzz tests ask for everything the media, image and sign-in modules protect the way a stranger
would, with thousands of addresses, tags, tokens and headers that are almost right, and expect a
refusal every time. They also feed the signed tags and the allow lists variations of real ones. A
plain `dotnet test` runs 64 inputs per test; the **Fuzz** workflow runs 2,000, and 10,000 weekly.
To run or replay a campaign:

```bash
FUZZ_SEED=7331 FUZZ_ITERATIONS=2000 dotnet test tests/Jellyfin.Plugin.Lockdown.Tests \
  --configuration Release --filter 'Category=Fuzz'
```

A failure writes the input, seed and iteration to `artifacts/fuzz/<target>.json` (or
`FUZZ_ARTIFACTS`), and the workflow keeps them as an artifact. Fix the check, then add the input as
a unit test beside the others it belongs with.

## Coverage

Lint fails when line coverage is below **100%** (`coverage-minimum` in
`.github/workflows/lint.yml`), counted from a Release run with no exclusions and no rounding.

```bash
dotnet test tests/Jellyfin.Plugin.Lockdown.Tests \
  --configuration Release \
  --collect:"XPlat Code Coverage" \
  --results-directory /tmp/lockdown-coverage
```

The figure is the top-level `line-rate` attribute of the `coverage.cobertura.xml` written under that
directory.

## Plugin GUID Safety

Before the first release, and any time plugin metadata changes, verify that the plugin GUID is
consistent and not already used by a known catalog:

Lint and every release run the shared check. To run it yourself, with
[voc0der/jellyfin-plugins](https://github.com/voc0der/jellyfin-plugins) checked out beside this repository:

```bash
GUID_FILES="Plugin.cs" \
  ../jellyfin-plugins/plugin-ci/check-guid.sh --remote
```

Do not copy GUIDs from Jellyfin's plugin template or from another plugin repository.

## Linting

Run lint checks locally before opening a PR:

```bash
dotnet format whitespace --verify-no-changes
dotnet format style --verify-no-changes --severity warn
dotnet format tests/Jellyfin.Plugin.Lockdown.Tests/Jellyfin.Plugin.Lockdown.Tests.csproj whitespace --verify-no-changes
dotnet format tests/Jellyfin.Plugin.Lockdown.Tests/Jellyfin.Plugin.Lockdown.Tests.csproj style --verify-no-changes --severity warn
```

## Reporting Issues

- Search existing issues before opening a new one
- Include the Jellyfin version, and the name and version of the client
- Leave out anything after `ApiKey=`, `api_key=` or `tag=` in a URL, and any `Authorization` header:
  they are logins

## Rules

- Keep branches, commits, and PRs focused. Do not mix unrelated local changes into the same PR.
- Use semantic names by default.

## Naming

- Branches: `fix/<scope>-<summary>`, `feat/<scope>-<summary>`, `refactor/<scope>-<summary>`
- Commits: `fix(scope): summary`, `feat(scope): summary`, `refactor(scope): summary`
- PR titles: `fix(scope): summary`, `feat(scope): summary`, `refactor(scope): summary`

## Pull Requests

- Keep changes focused and minimal
- Test against a running Jellyfin instance before submitting
- Describe what your PR changes and why
- Merging to `main` does not publish anything by itself. Add the `release` label before merging to cut a new tag and release; unlabelled changes go out with the next labelled merge

## Release Metadata

- `manifest.json` is updated by the release workflow when a new version is published.

## CI

The workflows in `.github/workflows` call the shared plugin workflows in
[voc0der/jellyfin-plugins](https://github.com/voc0der/jellyfin-plugins/blob/main/plugin-ci/README.md),
which build, test, scan and release every plugin in the catalogue the same way. This repository
supplies their inputs, and `build.sh`, which runs the tests, builds the plugin and packages the
installable archive into `artifacts/`:

```bash
./build.sh                  # versioned as the project file says
VERSION=1.0.0.1 ./build.sh  # what a release does
```

Every pull request's **Build and Release** run keeps a develop build as an artifact, versioned
`0.0.0.<pull request>` so it can never outrank a release, for trying it on a server before it
merges. `<JellyfinTargetAbi>` is the Jellyfin ABI the archive and the catalogue declare; revisit
it whenever the Jellyfin packages move.
