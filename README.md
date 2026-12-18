# Now Playing

[![Build](https://github.com/hwfo/now-playing/actions/workflows/ci.yml/badge.svg)](https://github.com/hwfo/now-playing/actions/workflows/ci.yml)
[![Release](https://github.com/hwfo/now-playing/actions/workflows/release.yml/badge.svg)](https://github.com/hwfo/now-playing/actions/workflows/release.yml)

A small Windows tray app that shows the Spotify track that is currently playing.

Repository: <https://github.com/hwfo/now-playing>

![Now Playing card](docs/now-playing.png)

The card shows the album cover, song title, artist, album, release year (when it can be resolved), playback state, and progress. Podcast episodes use the show's art, show name and publisher instead of album/artist; when the API identifies a non-track item, library actions stay disabled. It stays out of the way in the notification area, and the tray icon can show the album art too.

## Features

- Lives in the Windows notification area (system tray); no browser tab or console window.
- With the Spotify API as the source, everything comes from the Spotify Web API: metadata, covers, progress, and controls. This works with the **web player** and playback on your **phone**, not just the desktop app.
- **Settings → Source & display** chooses between **Spotify API** (used while connected) and **Local session**. **Local session** stops Spotify playback polling but keeps the connected account for when you switch back. While connected, the card resolves each local song through the Web API while it plays so Liked Songs and playlist membership follow the exact release Spotify is playing; liking, adding and removing still work on demand.
- While the API source is active, polls the Web API every 5 seconds while the card is visible and every 10 seconds while hidden, and honours Spotify’s `Retry-After` and rate-limit backoff (capped at one hour). In **Local session** mode it reads the Windows media session every second while the card is visible and every 5 seconds while hidden, in addition to immediate media-session events.
- Disk cache for covers, title, artist, album and release year, keyed by track. Repeated tracks do not re-download covers or re-resolve metadata, including after a restart.
- Windows media-session events trigger immediate updates for the desktop app. Spotify’s Web API has no push/webhook events, so phone and web-player changes are detected by the API poll.
- If the API is rate-limited or temporarily unavailable, the card falls back to the local Windows media session and labels itself **`LOCAL`** instead of going blank. **`RATE LIMITED`** is shown only when there is no local session to fall back to.
- Without a Spotify connection, or with **Local session** selected, it uses the local Windows media session (desktop app only).
- Shows album art, song, artist, album, playback progress, and playback state.
- Previous, play/pause, and next buttons, using the Web API or the local media session according to the selected source. They are disabled when Spotify reports that the action is not available.
- A heart button saves the current track to **Liked Songs** and fills in green when it is saved; clicking it again removes the track. The saved state is read once when a track starts and refreshed when the card or playlist menu is shown (a failed or unknown check can retry on a later poll); it is not polled continuously. A plus button opens a cached list of your editable playlists; choosing one adds the current track, and choosing a playlist that already contains it removes the track from that playlist. The list follows every page of your editable playlists (up to 100 pages / 5000 playlists; a listing that fails or exceeds that guard keeps the cached list rather than truncating). When at least one of those playlists already contains the track, the plus becomes a green circle with a check, and every playlist that contains it carries the same green sign in the list. Until membership is known, entries are disabled and labelled `(checking…)`. Liking, adding and removing are silent: the heart and the plus show the result, and Windows notifications are reserved for failures and other urgent problems. A like or playlist result is applied only if the track and connection are still current, so a slow response cannot change the heart or playlist state of a newly playing track.
- When the Web API is the source, the exact release date and highest-resolution album cover come from the Spotify API. In **Local session** mode, the release date of a playback matched by the Web API is also used, so a cached year from another release of the same song is not kept.
- In local mode, when the Web API cannot identify the current playback (for example when disconnected), release-year lookup uses Deezer's public API (on by default, no account) with the song title and artist; the album is matched locally.
- The tray menu holds every command: **Pin window** keeps the window above other windows, prevents click-away hiding, and restores it if Windows tries to minimize it; a pinned card is also shown again and kept on top when the app starts; **Open Spotify** launches Spotify; **Settings** opens the settings dialog, including the now-playing source; **About Now Playing…** shows the version, project links, and privacy policy.
- Adjustable window opacity from **0% (invisible) to 100% (fully opaque)** with a live-preview slider in Settings.
- Album art as the tray icon, with a pause overlay.
- Drag the card where you want it, or let it hide when it loses focus. A pinned card hides on `Esc` or a tray click like an unpinned one; unpinning a visible inactive card hides it.
- On first run the card appears once. Later launches stay in the tray unless the card is pinned or `--show` is passed. **Start with Windows** is an app-owned per-user startup entry (Settings or tray) that writes the quoted path of the current executable and respects Task Manager's disabled state; a pinned card is restored on screen at sign-in.
- Single instance: launching it again brings the card back; `--settings` opens Settings instead. A launch while the first copy is exiting can take over.
- The card is mouse-operated: Previous, Play/Pause, Next, Heart and Plus are not tab stops and do not respond to keyboard activation; their accessible names and states remain available to screen readers. `Esc` still hides the card.

## Requirements

- Windows 10 or Windows 11 (build 19041 or newer).
- A Spotify account and playback on any device — desktop app, web player, or phone. Playback control requires Spotify Premium.
- .NET 10 Desktop Runtime (x64) for the app. The installer checks for it before installing and links to the download if it is missing; installing the .NET 10 SDK includes the runtime.
- To build from source, the .NET 10 SDK in the 10.0.4xx feature band (the repository pins it in `global.json`).

## Run it

Download the latest release from [Releases](https://github.com/hwfo/now-playing/releases) — either the portable single-file `NowPlaying.exe` or the installer — or build it first (below). `dist\` is generated and ignored by Git, so a fresh clone has no `dist\NowPlaying.exe`.

Click the tray icon once to show the card, and click it again to hide it; the left click toggles the card even when it is pinned. Right-click for the tray menu. A double-click only activates a card that is already visible (the first click of a double-click has already toggled it). `Esc` hides the card. The card has previous, play/pause, and next buttons; they are disabled when Spotify reports that the action is not available. The right edge of the card holds the heart (Liked Songs) and the plus (add to a playlist). Every command, including **Pin window**, **Open Spotify**, **Settings** and **About Now Playing**, is in the tray menu.

To build it yourself:

```cmd
dotnet publish NowPlaying.csproj -c Release
```

The single-file output is `dist\NowPlaying.exe`; run it from there. Builds use the .NET 10 SDK pinned by `global.json` (10.0.4xx). `--show` shows the card on launch and `--settings` opens Settings; a second launch signals the running copy (see [Diagnostics](#diagnostics)).

## Tests

The unit tests live in `tests\NowPlaying.Tests` and use xUnit v3. They cover the OAuth/PKCE flow and loopback callback handling; Spotify requests, response parsing, search matching, cover URL/redirect/size checks, library and playlist mutations and pagination, track resolution, and token/rate-limit behavior; Deezer release-year matching, caching and pacing; config load/save, corrupt-file backups, DPAPI token storage and credential persistence; the media cache and its eviction, migration and path checks; playlist list/membership caches, snapshots, tri-state membership and account scoping; logging limits, throttling and shared output; startup planning, startup arguments, the startup registry helpers and second-instance policy; settings/connection UI and sync policy, like-state races, and shutdown order; the now-playing card's layout, high-DPI scaling, tray/pin interaction, accessibility and contrast; the media-session reader's cover-retry state machine; and the small model/theme/poll/progress helpers. There are no integration tests; network, registry, media-session, desktop and real user profile access are kept out of the test project.

Run all tests with:

```cmd
dotnet run --project tests\NowPlaying.Tests\NowPlaying.Tests.csproj -c Release
```

CI runs the same tests, publishes the app and compiles the installer on every push to `master`, on pull requests targeting `master`, and on manual dispatches.

## Installer

Build a standalone Inno Setup installer (Inno Setup 7 or 6 must be installed locally; GitHub's Windows runners include Inno Setup 6, so CI and release builds need no install step):

```cmd
dotnet publish NowPlaying.csproj -c Release
dotnet build NowPlaying.csproj -c Release -t:BuildInstaller
```

Output:

`dist\installer\NowPlaying-Setup-<version>.exe` plus `dist\installer\SHA256SUMS.txt`, which lists the SHA-256 hashes of both `NowPlaying.exe` and the installer (`<hash>  <filename>` per line).

`BuildInstaller` packages the app from `PublishDir` (the default is `dist\`; pass the same `-p:PublishDir=...` to both commands to publish elsewhere). It refuses to build the installer if the published exe is missing, older than the source files, or was built for a different version; re-run `dotnet publish` after changing source or the version override.

The version comes from the current git tag, not from the project file. See [Releases](#releases).

The installer:

- is per-user only (no administrator rights and no all-users option), installs to `%LOCALAPPDATA%\Programs\NowPlaying`, creates a Start menu entry, offers a desktop shortcut that is unchecked by default, installs `README.md` and `LICENSE`, shows the license, and registers a standard uninstaller;
- checks for the .NET 10 Desktop Runtime (x64) before installing and aborts with a download link if it is missing;
- does not offer or write a startup task. Startup is owned by the app (**Start with Windows** in Settings or the tray), which writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying` with the quoted path of the current executable and respects Task Manager's disabled state in `StartupApproved`;
- stops a running Now Playing copy before replacing or removing files (it matches by image name; an upgrade aborts with a message if the copy cannot be stopped, and uninstall warns);
- on uninstall removes the app-owned Run value (Task Manager's `StartupApproved` bookkeeping may remain) and preserves settings, caches and logs under `%APPDATA%`/`%LOCALAPPDATA%`.

If an older installer created `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying`, that value now belongs to the app: an entry pointing at the current executable appears as **Start with Windows** enabled, and turning it off removes it. Upgrades leave the value alone.

Windows SmartScreen will warn that the installer is from an **unknown publisher** because it is not code-signed. Click **Run anyway**.

## Releases

Versions are derived from git tags by [MinVer](https://github.com/adamralph/minver); do not edit a version number in the project. A push to `master`, a pull request targeting `master`, or a manual dispatch runs the **Build** workflow: a read-only `test` job runs the unit tests, and a read-only `build` job publishes the single-file app, compiles the installer and uploads the app artifact. Actions are pinned to full commit SHAs, and Dependabot checks the Actions and NuGet packages weekly.

The **Release** workflow runs for a manual dispatch and for tags matching `v*.*.*`.

To publish a release:

1. Merge the changes you want to ship into `master`.
2. Open **Actions → Release → Run workflow**, choose **patch**, **minor**, or **major**, and run it on `master`. A manual run from another branch is refused.
3. The [release workflow](.github/workflows/release.yml) runs two jobs:
   - `build` (read-only, `contents: read`) resolves the version from the latest stable `vMAJOR.MINOR.PATCH` tag, publishes the app, runs the tests, builds the installer, and uploads the app, installer, `SHA256SUMS.txt` and `LICENSE` artifacts.
   - `release` (`contents: write` to create the tag and release, `actions: read` to download artifacts) downloads the artifacts, verifies that `SHA256SUMS.txt` covers both `NowPlaying.exe` and the installer, creates an annotated tag when the run was dispatched manually, and publishes the GitHub release. It does not build or run repository code.

Each release attaches `NowPlaying.exe`, `NowPlaying-Setup-<version>.exe`, `SHA256SUMS.txt` (covering both) and `LICENSE`; release notes are generated. A version containing a prerelease suffix is published as a prerelease.

If a manual release run fails after the tag is created, re-run it: the version resolver reuses the highest stable tag already at the checked-out commit instead of bumping again, the release job reuses an existing tag at the same commit, and artifact uploads overwrite previous artifacts. A target tag that exists at a different commit fails the run rather than being reused.

The workflow creates the tag itself; do not create it first when using the button. For a prerelease, create and push the tag manually, for example:

```cmd
git tag -a v1.2.0-beta.1 -m "Now Playing 1.2.0-beta.1"
git push origin v1.2.0-beta.1
```

The same release workflow builds and publishes manually pushed tags; a tag with a prerelease suffix is published as a prerelease. A tag pushed with the default `GITHUB_TOKEN` does not trigger another workflow run, which is why tag creation and release publishing stay in the same workflow run.

The tag must be valid SemVer after the `v` prefix (`v1.0.1`, `v1.1.0`, `v1.1.0-beta.1`). Builds from commits after a tag get the next pre-release version automatically (`1.0.1-alpha.0.5`), which is useful for local testing but is not a release.

Workflows use pinned actions and single `dotnet` commands; there are no repository shell scripts or `shell:` overrides. The release job's checksum verification is one inline PowerShell step.

## Code signing

Builds are currently unsigned. Windows SmartScreen may show an “Unknown publisher” warning; click **Run anyway**. Removing that warning requires a trusted code-signing certificate; self-signed certificates do not satisfy SmartScreen.

## The tray menu

- **Show now playing** — show the card.
- **Connect Spotify… / Reconnect Spotify…** — shown when no account is connected, when the stored connection lacks one of the scopes this version uses, or after an unrecoverable sign-in failure; opens Settings.
- **Pin window** — keep the card visible and on top.
- **Album art as tray icon** — use the cover instead of the app icon.
- **Refresh now** — force an immediate playback refresh and show the card.
- **Settings…** — Spotify connection, now-playing source, year lookup, tray icon, and startup.
- **Start with Windows** — app-owned per-user startup entry.
- **Open Spotify** — opens the Spotify app.
- **About Now Playing…** — version, project links (repository, releases, privacy policy, license).
- **Exit**.

Drag the card by its cover or text to move it. Press `Esc`, or click the tray icon, to hide it; a single left click toggles the card even while it is pinned. A double-click only activates an already-visible card. Unpinning hides the card if it is visible and inactive. If the display configuration changes, a visible card that is still mostly on screen keeps its position and an off-screen card is moved back near the tray. While **Settings** or **About Now Playing** is open, tray clicks do not show or activate the card.

## Spotify connection (recommended)

Connecting Spotify makes the app use the Web API by default for **all** now-playing data and controls. That is what lets it see playback in the web player or on a phone. The local Windows session is used while no Spotify account is connected, when **Local session** is selected in **Settings**, or when the API is unavailable; the connection and its encrypted token are kept in all cases.

The first connection needs a one-time Client ID:

1. Open <https://developer.spotify.com/dashboard> and create an app (any name; "Now Playing" is fine).
2. Open the app's **Settings** and add this exact redirect URI:
   `http://127.0.0.1:8765/callback`
3. If the app is in development mode, add your Spotify account under **User Management**.
4. Copy the app's **Client ID**.
5. Open **Now Playing → Settings**, paste the Client ID, and click **Connect Spotify**.
6. Approve the requested scopes in the browser. The app receives a refresh token and stores it encrypted with Windows DPAPI for your user account.

The **Copy** button copies the redirect URI and reports success or failure in the status line. If the login window does not complete, the app ignores idle or unrelated requests on the callback port, times out after three minutes without changing anything, and shows a clear message.

The app requests:

- `user-read-currently-playing`
- `user-read-playback-state`
- `user-modify-playback-state` (for previous/play-pause/next)
- `user-read-private`
- `user-library-read` and `user-library-modify` (for Liked Songs)
- `playlist-read-private`, `playlist-read-collaborative`, `playlist-modify-public` and `playlist-modify-private` (for the playlist list and adding to a playlist)

Playback control requires **Spotify Premium**. Reading the current track, Liked Songs and playlists work for free accounts.

The app uses Spotify's generic library endpoint (`/me/library`) and the playlist items endpoint (`/playlists/{id}/items`). The older per-type endpoints (`/me/tracks`, `/playlists/{id}/tracks`) were replaced by Spotify in February 2026 and now answer `403` for apps in development mode, so do not switch back to them.

If you connected Spotify with an older build, reconnect once so Spotify grants every scope this version uses. `NeedsReconnect` checks all of them, not only playback. While a reconnect is needed, the tray menu shows **Reconnect Spotify…** instead of **Connect Spotify…**, the Settings status line says **Reconnect to grant the new permissions**, and the card tooltips ask you to reconnect.

An unrecoverable sign-in failure (`invalid_grant`, `invalid_client` or `unauthorized_client` from the token endpoint — for example a revoked login or a Client ID that no longer matches) stops automatic refresh instead of retrying in a loop. The app clears the unusable refresh token, keeps the Client ID and scopes, falls back to the local Windows media session, and marks the connection as needing a reconnect; the tray menu offers **Reconnect Spotify…**, and Settings reports **Reconnect required · login expired** or **Reconnect required · check Client ID**. Reconnect once to restore API mode. Temporary token-endpoint failures (429, 5xx, network errors and malformed responses) back off separately (honouring `Retry-After` when present and backing off exponentially otherwise) and fall back to the local session until another attempt is allowed. While a rate-limit backoff is active, Settings shows a rate-limited status.

**Disconnect** in Settings removes the stored refresh token, Client ID and scopes and clears the account-scoped playlist caches; closing Settings afterwards cannot write the old Client ID back. The media cache, covers and logs are not cleared.

## Release year and album cover

When the Spotify Web API is the now-playing source, the exact release date and the largest available album cover come directly from the Spotify API.

With the local Windows media session (no connection, or **Local session** selected), Windows exposes the song, artist, album, and cover, but not the release year. When the Web API can identify the playback, the card uses that item's exact release date, so different releases of the same song do not inherit each other's year. Otherwise (for example when disconnected) the app queries [Deezer](https://www.deezer.com/) with the song title and artist only to find the album; it matches the album name Windows reports against the results locally, then asks Deezer for that album's release date. If the combined title-and-artist search returns results but none match (for example when Deezer ranks the artist's other tracks above the song), it retries with the title alone and still matches the artist and album locally. This can be turned off in **Settings** (`Look up release year online (Deezer)`).

Deezer lookup outcomes are cached in memory only: 12 hours for a hit, 15 minutes for a miss and 5 minutes for an error, with at most 256 entries. A resolved year is also stored per track in the media cache (see [Caching](#caching)), so later plays and restarts reuse it without another Deezer request. Lookups are spaced at least 1.1 seconds apart, and a lookup is cancelled when the track or source changes.

## Caching

The app keeps a disk cache in `%LOCALAPPDATA%\NowPlaying\cache` (or `%APPDATA%\NowPlaying` if that cache directory cannot be created):

- Cover images, stored once per unique image under a content-addressed name: a hash of the image bytes plus the format suffix detected from the file signature (`.jpg`, `.png`, `.gif`, `.bmp`, `.webp`; `.img` when the format is not recognized). Identical covers are shared by every track that uses them and count once against the size cap.
- The title, artist, album, release year, and cover file/URL.

Entries are keyed by track and persist across restarts. The cache is capped at 300 tracks / 200 MB; entries are evicted oldest-first by last use, and access recency is saved when the app exits, so a replay-only session still counts as recent after a restart. The cache avoids re-downloading covers and re-resolving year metadata. It does **not** remove the need to poll the API to detect a track change; the Web API remains the live source.

The cache key format changed from earlier builds, so entries written by an older build are a one-time miss; their covers and rows are kept until trimmed or re-cached. The cover URL and high-resolution cover from the Spotify API are kept across switches to Local and back, so a local thumbnail does not replace them. Corrupt, missing or all-invalid `index.json` content preserves the cover files; the stale temporary/orphan sweep only runs after a valid index load. A valid load also migrates legacy cover names and drops duplicate or missing rows. The media cache is **not** account-scoped and is kept across Disconnect and reconnect; only the playlist caches below are cleared when the connection changes.

The playlist list shown by the plus button is cached separately in `%APPDATA%\NowPlaying\playlists.json` for up to an hour (or until **Refresh list**). Only playlists you own or can collaborate on are listed. The listing follows every page; a failed listing, a broken pagination chain, or one exceeding 100 pages / 5000 playlists keeps the cached list instead of truncating it. A corrupt or missing playlist cache never prunes membership; only a complete fetched list can prune entries for playlists that no longer exist.

Which playlists contain a track is kept in `%APPDATA%\NowPlaying\playlist-membership.json`. Spotify has no endpoint that answers that question, so each editable playlist is read from `GET /playlists/{id}/items` when the playlist menu is opened, once per `snapshot_id`, with the item fields needed to collect track ids. If Spotify rejects the filtered request (`400`), the rest of that scan uses unfiltered requests. Reads are paced at least 1.5 seconds apart, including failed reads. Membership is tri-state: a playlist is unknown until a complete read for its current snapshot (or a local add/remove overlay) answers; unknown entries are disabled and labelled `(checking…)`, and the plus stays `+`. Add/remove actions record an overlay immediately, so the checks follow the action before the next read, and a scan that started before the action is discarded. A read is capped at 400 pages × 50 items (20,000 items); reaching the cap, a short or inconsistent page, or a failed read leaves the playlist unknown and is never applied as complete. A track change does not start a fresh playlist scan.

`playlists.json` and `playlist-membership.json` are **account-scoped**: they are cleared in memory and on disk when the connection changes (new login, Disconnect, an auth failure requiring reconnect, or a scope refresh), and a cached list or scan from the old account is discarded. Because no account id is stored, changing the configured account while the app is closed (for example by editing or copying `config.json`) can show a fresh playlist cache for up to an hour after startup; in-app connection changes clear it immediately.

Deezer lookup outcomes are cached in memory only, not in these files; resolved release years are part of the media cache. See [Release year and album cover](#release-year-and-album-cover).

## Diagnostics

The build keeps four diagnostic modes for local verification and for refreshing the screenshots in `docs/`. They are developer commands: close the tray app before using them.

| Command | Default output | What it does |
|---|---|---|
| `--preview [path]` | `preview.png` plus `preview.txt` | Renders the card from the Windows media session. `--api` reads the Web API instead when connected, `--sample` uses the synthetic sample track, `--year` performs a Deezer lookup, and `--playing` forces the playing state. |
| `--compare [path]` | `compare.txt` | Writes the API and local views of the current playback side by side. |
| `--settings-preview [path]` | `settings.png` | Renders the Settings dialog. |
| `--about-preview [path]` | `about.png` | Renders the About box. |

Default paths are under the app directory (`AppContext.BaseDirectory`), so run from the folder that contains the executable or pass a path. The optional output path is only the argument immediately after the mode flag, and only when that argument is present, non-blank and does not start with `--`. Flags are order-insensitive: `--preview --sample` uses the default `preview.png`, a path before the mode or separated from it by another flag is ignored, and duplicate modes use the first occurrence. If more than one mode is given, precedence is `--preview` > `--compare` > `--settings-preview` > `--about-preview`.

Diagnostics never show a dialog. They take the same `Local\NowPlaying.SingleInstance` lock as the tray app before loading settings, tokens, cache or UI and hold it for the run. If the tray app or another diagnostic is running, they write a message to stderr and the log, create no output, and exit with code 2. Close the tray app and run them one at a time. Diagnostics do not get a read-only view: they load and may migrate or tidy the media cache, can create a corrupt-config backup; `--preview --api` and `--compare` can call Spotify, refresh tokens and save settings, and `--year` calls Deezer. They append to the same log as the tray app.

`--show` and `--settings` are normal-launch flags, not diagnostics: `--show` shows the card on launch and `--settings` opens Settings. A second normal launch signals the running app to show the card or open Settings. If the first copy is exiting and releases the lock shortly after the signal, the second takes over with the same intent. If it cannot signal the running copy (for example a diagnostic holds the lock), it retries for about 5 seconds and then logs the reason, writes stderr, shows one message box on a normal launch, and exits with code 2.

## Privacy

See [PRIVACY.md](PRIVACY.md) for the full policy and the complete list of local files.

- Setting up Spotify talks to `accounts.spotify.com`; while connected, the Web API source sends playback, library and playlist requests to `api.spotify.com` using your access token. Covers are fetched from public HTTPS image URLs without the token (HTTPS only, redirects re-validated, 8 MiB cap).
- In **Local session** mode now-playing metadata comes from the Windows media session and the app does not poll Spotify for playback. While an account is connected it still uses Spotify on demand to resolve local tracks (and search by title and artist when needed), read or change Liked Songs, and load or change playlists. With no connection the app makes no Spotify requests.
- In local mode, if **Look up release year online (Deezer)** is enabled, the song title and artist are sent to `deezer.com`; the album is matched locally. Lookup outcomes are cached in memory only; a resolved year is stored per track in the media cache.
- The Spotify Client ID and settings are stored in `%APPDATA%\NowPlaying\config.json`; the refresh token is encrypted with Windows DPAPI for your user account. **Disconnect** clears the token, Client ID and scopes; an auth failure clears the unusable refresh token but keeps the Client ID.
- `%APPDATA%\NowPlaying` also holds `playlists.json`, `playlist-membership.json` and plain-text logs that include listening history (track titles/artists, resolved track IDs, like and playlist actions) and diagnostics. The playlist caches are cleared when the connection changes; logs are local and not uploaded.
- `%LOCALAPPDATA%\NowPlaying\cache` (or `%APPDATA%\NowPlaying` as a fallback) holds the media cache: covers, metadata and release years. It is not account-scoped and is kept across Disconnect.
- **Start with Windows** is an app-owned per-user `HKCU` Run entry (with the quoted current executable) plus Task Manager's `StartupApproved` bookkeeping.
- No analytics, telemetry, advertising, or crash reporting; no data is sent to the author.

## Project layout

```text
.github/workflows/       CI and release workflows
.github/dependabot.yml   weekly GitHub Actions and NuGet updates
.gitattributes           line-ending normalization
.gitignore               build output, diagnostics and other ignored files
AGENTS.md                coding-agent build/test/release guidelines
LICENSE                  MIT
README.md                this file
PRIVACY.md               privacy policy
NowPlaying.csproj        .NET 10 WinForms project (single-file publish, installer target)
global.json              .NET 10 SDK version selection (10.0.4xx) and Microsoft.Testing.Platform runner opt-in
NuGet.config             package sources for restore
installer/NowPlaying.iss Inno Setup definition
assets/icon.ico          application icon
docs/now-playing.png     screenshot
src/
  Program.cs             startup, single instance, diagnostics
  TrayAppContext.cs      tray icon, menu, polling, connection/account sync, shutdown
  NowPlayingForm.cs      compact now-playing card
  AboutForm.cs           about box with version and project links
  SettingsForm.cs        settings dialog
  MediaSessionReader.cs  Windows media session + album art
  SpotifyClient.cs       PKCE OAuth + Spotify Web API playback, library and playlist calls
  ReleaseYearLookup.cs   Deezer release-year lookup
  AppConfig.cs           JSON settings + DPAPI token storage
  Logging.cs             log setup, limits, throttle, SelfLog
  MediaCache.cs          cover/metadata disk cache
  PlaylistCache.cs       cached list of the user's editable playlists
  PlaylistMembershipCache.cs  track ids per playlist, used for the green checks
  PollPolicy.cs          poll intervals and event throttling
  ProgressProjection.cs  local progress interpolation between polls
  StartupManager.cs      HKCU Run + StartupApproved startup entry
  Models.cs              track/playlist models and playback item kinds
  TrayIconFactory.cs     tray icons
  UiControls.cs          small owner-drawn WinForms controls
  Theme.cs               colors, fonts, helpers
  NativeMethods.cs       Win32/DWM helpers
  app.manifest           elevation and OS compatibility manifest
tests/NowPlaying.Tests/  xUnit v3 unit tests
```

## Troubleshooting

**"Nothing playing" / "Spotify not detected"**
Start playback on any Spotify device (desktop app, web player, or phone). With Spotify connected, the app follows the account's active playback. Without a connection it only sees the local desktop app. If a track recently changed, wait a moment: the app polls every 5 seconds in API mode (10 seconds while the card is hidden) and every second in Local mode while the card is visible.

**Playback buttons do nothing**
Playback control requires Spotify Premium and an active device. If you connected before playback-control support was added, or the connection needs a fresh login, open **Settings** and click **Reconnect Spotify** to grant the scope again.

**The heart or plus button is greyed out**
Both need a connected account with the library and playlist scopes, and they only work for tracks. If the stored token is older, the Settings status line says **Reconnect to grant the new permissions**; click **Reconnect Spotify** once — no changes to the Spotify dashboard app are needed. If Spotify revoked the login or the Client ID no longer matches, Settings reports **Reconnect required · login expired** or **Reconnect required · check Client ID** instead; reconnect with the same Client ID. For podcast episodes, ads, or API local files, the buttons stay disabled on purpose when the API identifies them as non-tracks. The Windows media session does not report an item kind, so in **Local session** mode a podcast or ad looks like a track and is not blocked; if the API reports a matching non-track while resolving that local song, the action fails safely without searching.

**“Couldn't find this song on Spotify”**
In **Local session** mode Windows gives no Spotify track id, so the app asks the Web API for the current item and matches it; if that fails, it searches Spotify and accepts only a strong match. The id is resolved for each local playback and is not reused from the metadata cache, because different releases of the same song can share title, artist, album and duration while having different Spotify ids and different Liked Songs/playlist state. Matching is conservative: the title must match exactly or as a recognized annotation (feat., live, remaster, edit, and similar), with artist agreement and duration or album evidence; weak, ambiguous or tied candidates are rejected. Make sure the same playback is visible to the Spotify API, or play the track in the desktop app so the API can identify it, then try the action again. Episodes, ads and API local files are not resolved or searched for.

**The card says “LOCAL”**
The app is reading the Windows media session rather than the Web API. This happens when **Local session** is selected in **Settings**, when Spotify is not connected, when the stored connection needs a reconnect, or while the Web API is rate-limited or unavailable. If it is not intentional, set the source in **Settings → Source & display** to **Spotify API** and make sure the connection is healthy. While the API is temporarily limited or unreachable, the card switches back to **`API`** automatically when requests are allowed again and a local session is not in use.

**Spotify rate limit / card says “RATE LIMITED”**
Spotify rejects API requests with HTTP 429. The app honours the `Retry-After` header (short values as sent, long values capped at one hour); when the header is absent it backs off exponentially from 60 seconds up to an hour. Token-endpoint 429/5xx and network failures back off separately with the same rules. If the local desktop app is playing, the card keeps showing it with the LOCAL badge; **`RATE LIMITED`** appears only when there is no local session to fall back to. Playback on the phone or web player resumes when the limit clears. Avoid spamming **Refresh now** while rate-limited.

**Text and cover do not match, or the track looks stale**
Use **Refresh now** in the tray menu. The app keeps API and local frames separate, so a cover cannot be carried across sources; when the API briefly reports no playback while the desktop app is still playing the same track, the card keeps the current frame instead of blanking. If the card still looks stale, send a screenshot with the status badge visible.

Make sure the Spotify account connected to the app is the same account playing on the desktop, phone, or web player. The API follows the connected account, not whatever another Spotify account is showing in its desktop window.

**No album art**
Some ads, podcasts, or local files have no cover. With Spotify connected, the app uses the largest cover returned by the API. In Local mode it uses the Windows media-session thumbnail.

**No release year**
In Spotify-connected mode the year comes directly from the album's release date. In local mode, Deezer may not find a match; only the song title and artist are sent and the album is matched locally.

**Spotify login window does not complete**
Port `8765` must be free and the redirect URI in the Spotify app must exactly match `http://127.0.0.1:8765/callback`. Close anything else using that port and try again. The login times out after three minutes without changing anything.

**The app does not start with Windows**
Turn on **Start with Windows** in **Settings** or the tray menu. The app writes the quoted path of the current executable to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying` and clears Task Manager's disabled flag. If Windows Task Manager → Startup Apps shows Now Playing disabled, the app also shows it off; enabling it in the app repairs a stale, unquoted or disabled entry. Turning it off removes both the Run value and the `StartupApproved` state. The installer does not write a startup entry; an entry created by an older installer appears as the app's enabled setting and is removed when you turn it off or uninstall.

**The card is missing after sign-in**
By design the app starts quietly in the tray after sign-in unless the card is pinned. On first run the card appears once. Tick **Pin window** in the tray menu; a pinned card is restored on screen at the next sign-in and is kept above other windows. If the card was shown at sign-in and then covered or hidden, the log (`%APPDATA%\NowPlaying`) records when it was shown, hidden, and when a lost topmost style was restored.

**Settings or About is open and the card will not come up**
While either dialog is open, tray clicks do not show or activate the card, so the dialog keeps the foreground. Close the dialog first.

**Settings could not be saved, or settings could not be read**
A failed save is reported (for pin and window-position changes only the log records it); when you close Settings it keeps the dialog (and its controls) open unless you choose to close without saving. When the app exits, including while Settings is open, it makes a best-effort save with no save-failure prompt. If `config.json` cannot be read or parsed, the app starts with defaults, leaves the unreadable file in place and saves a copy as `config.json.corrupt-<timestamp>` beside it when possible, and skips the first-run onboarding; a later settings save writes a fresh `config.json`. Reconnect Spotify in Settings if the connection was lost. Writes use a temporary file and leave the previous file in place if the save fails.

**Logs**
Logs are plain text in `%APPDATA%\NowPlaying\nowplaying-*.log`. Each day has its own file (`nowplaying-YYYYMMDD.log`) and size rolls add numbered suffixes (`nowplaying-YYYYMMDD_001.log`, `_002`, …). A file rolls at 10 MB; one whole event may push it slightly over. At most 7 files are kept in total, including the current one, so retention is by file count and the files may cover fewer than 7 days; the worst case is roughly 70 MB. Diagnostics and second launches append to the same current file. The first occurrence of a warning is logged and an identical repeat is written at most once per minute; distinct failures and recoveries are logged promptly. Lines carry a timestamp, a level (`INF`, `WRN`, `ERR`, `FTL`) and a message; exceptions and stack traces follow the line that reported them. The log contains track titles/artists, resolved Spotify track ids, like and playlist actions, and operational details, never tokens, Authorization headers or OAuth codes. Logging's internal diagnostics go to trace/debugger output, not a file. Configuration is in `%APPDATA%\NowPlaying\config.json`.

## Notes

This is a tray application, not a Windows service. A service cannot display a tray icon or interact with the signed-in user's desktop, so the app runs in the user session and uses the startup entry to keep itself available after sign-in.

Known follow-up: `<ApplicationHighDpiMode>` in `NowPlaying.csproj` is currently ineffective; the app sets per-monitor DPI mode in `Program.cs`.
