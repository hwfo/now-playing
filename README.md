# Now Playing

[![Build](https://github.com/hwfo/now-playing/actions/workflows/ci.yml/badge.svg)](https://github.com/hwfo/now-playing/actions/workflows/ci.yml)
[![Release](https://github.com/hwfo/now-playing/actions/workflows/release.yml/badge.svg)](https://github.com/hwfo/now-playing/actions/workflows/release.yml)

A small Windows tray app that shows the Spotify track that is currently playing.

Repository: <https://github.com/hwfo/now-playing>

![Now Playing card](docs/now-playing.png)

The card shows the album cover, song title, artist, album, release year (when it can be resolved), playback state, and progress. It stays out of the way in the notification area, and the tray icon can show the album art too.

## Features

- Lives in the Windows notification area (system tray); no browser tab or console window.
- With the Spotify API as the source, everything comes from the Spotify Web API: metadata, covers, progress, and controls. This works with the **web player** and playback on your **phone**, not just the desktop app.
- **Settings → Source & display** chooses between **Spotify API (when connected)** and **Local session**. Choosing Local stops API polling for metadata but keeps the connected account for when you switch back. The card resolves each local song once through the Web API and caches its Spotify id, so Liked Songs and playlist membership can be shown without searching for the same song again on later plays; liking, adding and removing still work on demand.
- While the API source is active, polls the Web API every 5 seconds while the card is visible and every 10 seconds while hidden, and honours Spotify’s rate-limit backoff.
- Disk cache for album covers, title, artist, album, and release year, keyed by track. Repeated tracks do not re-download covers or re-resolve metadata, including after a restart.
- Windows media-session events trigger immediate updates for the desktop app. Spotify’s Web API has no push/webhook events, so phone and web-player changes are detected by the API poll.
- If the API is rate-limited or temporarily unavailable, the card falls back to the local Windows media session and labels itself **`LOCAL`** instead of going blank.
- Without a Spotify connection, or with **Local session** selected, it uses the local Windows media session (desktop app only).
- Shows album art, song, artist, album, playback progress, and playback state.
- Previous, play/pause, and next buttons, using the Web API or the local media session according to the selected source.
- A heart button saves the current track to **Liked Songs** and fills in green when it is saved; clicking it again removes the track. The saved state is read once when a song starts and again when the card or playlist menu is shown, not polled continuously. A plus button opens a cached list of your playlists; choosing one adds the current track, and choosing a playlist that already contains it removes the track from that playlist. When at least one of those playlists already contains the track, the plus becomes a green circle with a check, and every playlist that contains it carries the same green sign in the list. Liking, adding and removing are silent: the heart and the plus show the result, and Windows notifications are reserved for failures and other urgent problems.
- When the Web API is the source, the exact release date and highest-resolution album cover come from the Spotify API.
- In local mode, release-year lookup uses Deezer's public API (on by default, no account).
- The tray menu holds every command: **Pin window** keeps the window above other windows, prevents click-away hiding, and restores it if Windows tries to minimize it; a pinned card is also shown again and kept on top when the app starts; **Open Spotify** launches Spotify; **Settings** opens the settings dialog, including the now-playing source; **About Now Playing…** shows the version, project links, and privacy policy.
- Adjustable window opacity from **0% (invisible) to 100% (fully opaque)** with a live-preview slider in Settings.
- Album art as the tray icon, with a pause overlay.
- Drag the card where you want it, or let it hide when it loses focus.
- Optional start with Windows. A card that is pinned with **Pin window** is restored on screen at sign-in; an unpinned card starts quietly in the tray.
- Single instance: launching it again just brings the card back.

## Requirements

- Windows 10 or Windows 11 (build 19041 or newer).
- A Spotify account and playback on any device — desktop app, web player, or phone. Playback control requires Spotify Premium.
- .NET 10 Desktop Runtime for the published single-file executable. If you install the .NET 10 SDK, the runtime is included.

## Run it

The quickest path is the prebuilt single executable:

```cmd
dist\NowPlaying.exe
```

Or download the latest installer from [Releases](https://github.com/hwfo/now-playing/releases).

Click the tray icon once to show the card, click it again to hide it. Right-click for the tray menu. The card has previous, play/pause, and next buttons; they are disabled when Spotify reports that the action is not available. The right edge of the card holds the heart (Liked Songs) and the plus (add to a playlist). Every command, including **Pin window**, **Open Spotify**, **Settings** and **About Now Playing**, is in the tray menu.

To build it yourself:

```cmd
dotnet publish NowPlaying.csproj -c Release
```

The single-file output is `dist\NowPlaying.exe`.

## Tests

The unit tests live in `tests\NowPlaying.Tests` and use xUnit v3. They cover the OAuth/PKCE and Spotify response parsing, Deezer release-year matching, theme text helpers, settings persistence and DPAPI token storage, the media cache, logging, tray icons, UI controls, and the now-playing card's presentation logic. There are no integration tests; network, registry, and media-session access are kept out of the test project.

Run all tests with:

```cmd
dotnet run --project tests\NowPlaying.Tests\NowPlaying.Tests.csproj -c Release
```

CI runs the tests on every push to `master` and on pull requests targeting `master`.

## Installer

Build a standalone Inno Setup installer (Inno Setup 7 or 6 must be installed locally; GitHub's Windows runners already include it):

```cmd
dotnet publish NowPlaying.csproj -c Release
dotnet build NowPlaying.csproj -t:BuildInstaller
```

Output:

`dist\installer\NowPlaying-Setup-<version>.exe` plus `dist\installer\SHA256SUMS.txt`

The version comes from the current git tag, not from the project file. See [Releases](#releases).

The installer is per-user (no administrator rights), installs to `%LOCALAPPDATA%\Programs\NowPlaying`, creates a Start menu entry, offers a desktop shortcut, offers “Start with Windows”, stops an older running copy, and registers a standard uninstaller. Settings and the media cache under `%APPDATA%`/`%LOCALAPPDATA%` are preserved on uninstall.

Windows SmartScreen will warn that the installer is from an **unknown publisher** because it is not code-signed. Click **Run anyway**.

## Releases

Versions are derived from git tags by [MinVer](https://github.com/adamralph/minver); do not edit a version number in the project. A normal push to `master` only runs CI.

To publish a release:

1. Merge the changes you want to ship into `master`.
2. Open **Actions → Release → Run workflow**, choose **patch**, **minor**, or **major**, and run it on `master`.
3. The [release workflow](.github/workflows/release.yml) calculates the next version from the latest stable `vMAJOR.MINOR.PATCH` tag, creates an annotated tag, runs the tests, builds the app and installer, and publishes the GitHub release.

The workflow creates the tag itself; do not create it first when using the button. For a prerelease, create and push the tag manually, for example:

```cmd
git tag -a v1.2.0-beta.1 -m "Now Playing 1.2.0-beta.1"
git push origin v1.2.0-beta.1
```

The same release workflow builds and publishes manually pushed tags; a tag with a prerelease suffix is published as a prerelease.

The tag must be valid SemVer after the `v` prefix (`v1.0.1`, `v1.1.0`, `v1.1.0-beta.1`). Builds from commits after a tag get the next pre-release version automatically (`1.0.1-alpha.0.5`), which is useful for local testing but is not a release.

## Code signing

Builds are currently unsigned. Windows SmartScreen may show an “Unknown publisher” warning; click **Run anyway**. Removing that warning requires a trusted code-signing certificate; self-signed certificates do not satisfy SmartScreen.

## The tray menu

- **Show now playing** — show the card.
- **Connect Spotify… / Reconnect Spotify…** — shown until the Web API is connected with playback-control permission.
- **Refresh now** — force an immediate playback-state refresh.
- **Pin window** — keep the card visible and on top.
- **Album art as tray icon** — use the cover instead of the app icon.
- **Settings…** — Spotify connection, now-playing source, year lookup, tray icon, and startup.
- **Start with Windows** — per-user startup entry.
- **Open Spotify** — opens the Spotify app.
- **About Now Playing…** — version, project links (repository, releases, privacy policy, license).
- **Exit**.

Drag the card by its cover or text to move it. Press `Esc`, or click the tray icon, to hide it.

## Spotify connection (recommended)

Connecting Spotify makes the app use the Web API by default for **all** now-playing data and controls. That is what lets it see playback in the web player or on a phone. The local Windows session is used while no Spotify account is connected, or when **Local session** is selected in **Settings**; either way, the connection and its encrypted token are kept.

The first connection needs a one-time Client ID:

1. Open <https://developer.spotify.com/dashboard> and create an app (any name; "Now Playing" is fine).
2. Open the app's **Settings** and add this exact redirect URI:
   `http://127.0.0.1:8765/callback`
3. If the app is in development mode, add your Spotify account under **User Management**.
4. Copy the app's **Client ID**.
5. Open **Now Playing → Settings**, paste the Client ID, and click **Connect Spotify**.
6. Approve the requested scopes in the browser. The app receives a refresh token and stores it encrypted with Windows DPAPI for your user account.

The app requests:

- `user-read-currently-playing`
- `user-read-playback-state`
- `user-modify-playback-state` (for previous/play-pause/next)
- `user-read-private`
- `user-library-read` and `user-library-modify` (for Liked Songs)
- `playlist-read-private`, `playlist-read-collaborative`, `playlist-modify-public` and `playlist-modify-private` (for the playlist list and adding to a playlist)

Playback control requires **Spotify Premium**. Reading the current track, Liked Songs and playlists work for free accounts.

The app uses Spotify's generic library endpoint (`/me/library`) and the playlist items endpoint (`/playlists/{id}/items`). The older per-type endpoints (`/me/tracks`, `/playlists/{id}/tracks`) were replaced by Spotify in February 2026 and now answer `403` for apps in development mode, so do not switch back to them.

If you connected Spotify with an older build, reconnect once so Spotify grants the scopes this version uses. The app offers **Reconnect Spotify…** in the tray menu and marks the missing permissions in **Settings**.

## Release year and album cover

When the Spotify Web API is the now-playing source, the exact release date and the largest available album cover come directly from the Spotify API.

With the local Windows media session (no connection, or **Local session** selected), Windows exposes the song, artist, album, and cover, but not the release year. In that mode the app queries [Deezer](https://www.deezer.com/) with the song title, artist, and album to find the album release date. This can be turned off in **Settings**. It sends only those three pieces of now-playing metadata, and results are cached.

## Caching

The app keeps a disk cache in `%LOCALAPPDATA%\NowPlaying\cache` (or `%APPDATA%\NowPlaying` if the local profile is not writable):

- Cover image bytes
- Title, artist, and album
- Release year
- The resolved Spotify track id for local-session songs

Entries are keyed by track. The cache persists across restarts, is capped at 300 tracks / 200 MB, and is trimmed oldest-first. It avoids re-downloading covers, re-resolving year metadata, and searching for the same local song's Spotify id on later plays. It does **not** remove the need to poll the API to detect a track change; the Web API remains the live source. Cover files are named by a hash of the image bytes plus the format detected from the file signature (`.jpg`, `.png`, `.gif`, `.bmp`, `.webp`; `.img` when the format is not recognized). Identical covers are stored once and shared by every track that uses them, and the size cap counts each shared file once.

The playlist list shown by the plus button is cached separately in `%APPDATA%\NowPlaying\playlists.json` for an hour, with a **Refresh list** item in the menu. Only playlists you own or can collaborate on are listed, because Spotify refuses additions to followed playlists.

Which playlists contain a track is kept in `%APPDATA%\NowPlaying\playlist-membership.json`. Spotify has no endpoint that answers that question, so each editable playlist is read once per `snapshot_id` from `GET /playlists/{id}/items`. The first read happens when the playlist menu is opened; after that the green signs and the plus button are answered from the local cache, and a track change does not start a fresh playlist scan. A successful add or removal is recorded immediately, so the checks follow the action before the next read. A replay also reuses the cached Spotify id, so it does not search for the song again. The read is deliberately slow (one request every 1.5 seconds) so it cannot starve the now-playing poll, and a very large playlist collection is indexed in batches that continue on the next menu open.

## Privacy

See [PRIVACY.md](PRIVACY.md) for the full policy.

- With the Spotify Web API as the source, now-playing data and control requests go to `api.spotify.com` using your token.
- With the local Windows media session (no connection, or **Local session** selected), now-playing data stays on the machine.
- In local mode, if **Look up release year online** is enabled, the song title, artist, and album are sent to `deezer.com`.
- The Spotify refresh token is encrypted with Windows DPAPI under your user account; the config file is `%APPDATA%\NowPlaying\config.json`.
- The playlist membership cache stores the Spotify track ids of your editable playlists in `%APPDATA%\NowPlaying\playlist-membership.json`.
- No analytics or telemetry.

## Project layout

```text
.github/workflows/       CI and release workflows
AGENTS.md                coding-agent build/test/release guidelines
LICENSE                  MIT
PRIVACY.md               privacy policy
NowPlaying.csproj        .NET 10 WinForms project (single-file publish)
global.json              .NET 10 test runner opt-in (Microsoft.Testing.Platform, no SDK pin)
NuGet.config             package sources for restore
tests/NowPlaying.Tests/  xUnit v3 unit tests
installer/NowPlaying.iss Inno Setup definition
src/
  Program.cs             startup, single instance, preview diagnostics
  TrayAppContext.cs      tray icon, menu, polling
  NowPlayingForm.cs      compact now-playing card
  AboutForm.cs           about box with version and project links
  SettingsForm.cs        settings dialog
  MediaSessionReader.cs  Windows media session + album art
  SpotifyClient.cs       PKCE OAuth + Spotify Web API playback metadata/controls
  ReleaseYearLookup.cs   Deezer release-year lookup
  AppConfig.cs           JSON settings + DPAPI token storage
  PlaylistCache.cs       cached list of the user's editable playlists
  PlaylistMembershipCache.cs  track ids per playlist, used for the green checks
  TrayIconFactory.cs     tray icons
  UiControls.cs          small owner-drawn WinForms controls
  Theme.cs               colors, fonts, helpers
  NativeMethods.cs       Win32/DWM helpers
assets/icon.ico          application icon
docs/now-playing.png     screenshot
```

## Troubleshooting

**"Nothing playing" / "Spotify not detected"**
Start playback on any Spotify device (desktop app, web player, or phone). With Spotify connected, the app follows the account's active playback. Without a connection it only sees the local desktop app. If a track recently changed, wait a second; the app polls once per second.

**Playback buttons do nothing**
Playback control requires Spotify Premium and an active device. If you connected before playback-control support was added, open **Settings** and click **Reconnect Spotify** to grant the new scope.

**The heart or plus button is greyed out**
Both need a connected account with the library and playlist scopes. Open **Settings**: the status line says **Reconnect to grant the new permissions** when the stored token is older. Click **Reconnect Spotify** once; no changes to the Spotify dashboard app are needed.

**“Couldn't find this song on Spotify”**
In **Local session** mode Windows gives no Spotify track id, so the app asks the Web API for the current track and matches it by title, artist and length; if that fails it searches Spotify and only accepts a close match. Make sure the Spotify source or the same playback is reachable, then try again.

**The card says “LOCAL”**
The app is reading the Windows media session rather than the Web API. This happens when **Local session** is selected in **Settings**, when Spotify is not connected, or while the Web API is rate-limited/unavailable. If it is not intentional, set the source in **Settings → Source & display** to **Spotify API (when connected)**. While the API is temporarily limited, it will switch back to **`API`** automatically when Spotify allows requests again.

**Spotify rate limit / card says “RATE LIMITED”**
Spotify temporarily rejects API requests with HTTP 429. The app now polls every 5 seconds instead of every second and backs off progressively, so this should clear on its own. If the local desktop app is playing, the card keeps showing it with the LOCAL badge. Playback on the phone or web player needs the API and will resume when the limit clears. Avoid spamming **Refresh now** while rate-limited.

**Text and cover do not match, or the track looks stale**
Use **Refresh now** in the tray menu. The app now keeps API and local frames separate, so a cover cannot be carried across sources. If the card still looks stale, send a screenshot with the status badge visible.

Make sure the Spotify account connected to the app is the same account playing on the desktop, phone, or web player. The API follows the connected account, not whatever another Spotify account is showing in its desktop window.

**No album art**
Some ads, podcasts, or local files have no cover. With Spotify connected, the app uses the largest cover returned by the API.

**No release year**
In Spotify-connected mode the year comes directly from the album's release date. In local fallback mode, Deezer may not find an exact match.

**Spotify login window does not complete**
Port `8765` must be free and the redirect URI in the Spotify app must exactly match `http://127.0.0.1:8765/callback`. Close anything else using that port and try again.

**App does not start with Windows**
Open **Settings** and toggle **Start with Windows**. The startup entry is per-user under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying`.

**The card is missing after sign-in**
By design the app starts quietly in the tray after sign-in unless the card is pinned. Tick **Pin window** in the tray menu; a pinned card is restored on screen at the next sign-in and is kept above other windows. If the card was shown at sign-in and then covered or hidden, the log (`%APPDATA%\NowPlaying`) records when it was shown, hidden, and when a lost topmost style was restored.

**Logs**
Each day gets its own file, `%APPDATA%\NowPlaying\nowplaying-YYYYMMDD.log`, and the last seven days are kept. Lines carry a timestamp, a level (`INF`, `WRN`, `ERR`, `FTL`) and a message; exceptions and stack traces follow the line that reported them. Configuration is in `%APPDATA%\NowPlaying\config.json`.

## Notes

This is a tray application, not a Windows service. A service cannot display a tray icon or interact with the signed-in user's desktop, so the app runs in the user session and uses the startup entry to keep itself available after sign-in.
