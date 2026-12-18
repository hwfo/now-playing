# Agent guidelines

This file describes how coding agents should work in this repository.

## Project facts

- Windows tray app for Spotify now-playing data.
- .NET 10 WinForms, published as a single file.
- App project: `NowPlaying.csproj`
- Tests: `tests/NowPlaying.Tests/NowPlaying.Tests.csproj` (xUnit v3)
- Installer: `installer/NowPlaying.iss` (Inno Setup 7 or 6, per-user)
- CI: `.github/workflows/ci.yml` (pushes to `master`, pull requests targeting `master`, and manual dispatches)
- Release: `.github/workflows/release.yml` (manual patch/minor/major tagging, plus tags matching `v*.*.*`)

## Source layout and configuration

- Keep one WinForms project. Organize production code by responsibility under `src`, with each class in its own file. Keep settings types in `Properties`, standalone data-only tray models in `Models`, and tray behavior in `Presentation\Tray`.
- Keep `Hosting\Program.cs` to `Main` and startup wiring. Register dependencies in `Hosting\ServiceCollectionExtensions.cs`; keep diagnostics and single-instance behavior in their dedicated classes.
- Put runtime tuning and theme defaults in the embedded `appsettings.json`. Per-user `%APPDATA%\NowPlaying\config.json` overrides only user preferences and connection settings; preserve DPAPI token protection, atomic saves, and corrupt-file recovery.
- Use init-only options with DataAnnotations and field-specific bounds. Register each embedded options section with `ValidateDataAnnotations()` and `ValidateOnStart()` rather than using `ValidateObjectMembers`.

## Build and test

There are no build scripts; use the `dotnet` CLI.

```cmd
dotnet publish NowPlaying.csproj -c Release
dotnet run --project tests\NowPlaying.Tests\NowPlaying.Tests.csproj -c Release
```

- Stop a running `NowPlaying` process before publishing, or the single-file executable cannot be replaced.
- Build the installer after publishing with `dotnet build NowPlaying.csproj -c Release -t:BuildInstaller`. `BuildInstaller` packages `$(PublishDir)NowPlaying.exe`; it refuses to package an exe that is missing, older than its source inputs, or built for a different version, and writes `dist\installer\SHA256SUMS.txt` for both `NowPlaying.exe` and the installer.
- CI and release workflows use actions for checkout, SDK setup, artifacts and the GitHub release, plus single `dotnet` commands for publish/test/installer and one inline PowerShell step that verifies the release checksums. Do not add shell scripts or `shell:` overrides. CI also compiles the installer after publishing.
- The test project is xUnit v3 on Microsoft.Testing.Platform. `global.json` opts into that runner and pins the .NET 10 SDK to the 10.0.4xx feature band (`version` `10.0.400`, `rollForward: latestFeature`), so .NET 10 is selected even when a newer SDK is installed. `<LangVersion>` is pinned to `14.0` in both projects.
- Warnings are errors (`TreatWarningsAsErrors` is on in both projects), so the build fails on any warning.

## Test rules

- Unit tests only. Do not add tests that call the Spotify or Deezer APIs, write to the real registry, depend on a Windows media session, or require an interactive desktop.
- Tests must assert real behavior; do not add placeholder, smoke, or self-test checks.
- There is no `--selftest` mode and no self-test harness. Tests belong in the test project.
- Tests must not touch the user's real settings or cache. Use `TempDirectory` and explicit paths; load settings with `TestSettingsFile.Load(path)` and save with `UserSettings.Save(path)`.
- If `dotnet test` cannot run in a restricted sandbox because of named-pipe IPC, use the `dotnet run` command above; both run the same tests.

## Logging rules

- Every error path must be logged to the current log file (`%APPDATA%\NowPlaying\nowplaying-YYYYMMDD.log`) through the existing Serilog `Log` API. Use `Log.Warning`, `Log.Error` or `Log.Fatal` as appropriate. Do not introduce a separate error log or use `Console`/`Debug`/`Trace` for application errors.
- Treat anything that can fail as an error path: catch blocks, failed I/O, non-success HTTP responses, JSON/parse failures, background-task failures, retries, and exceptions handled at a UI or event boundary. A new `catch` must log the error or rethrow it; never swallow an unexpected exception silently.
- Showing the error to the user (a `MessageBox`, balloon notification, status text or dialog) is not a substitute for logging. Log the error and still show the message.
- Pass the exception and useful context: `Log.Warning(ex, "Could not read the playlist cache")`, not just `ex.Message` or a generic message. If a provider exception may contain credentials, URLs, or raw response text, use `SafeFailureLog` instead of logging the raw exception. Include relevant non-secret identifiers such as a track, playlist or file path.
- Pick the level by impact: `Warning` for recoverable or retried failures that let the app continue, `Error` for failed user-visible operations or data-loss risks, and `Fatal` for unhandled exceptions. Do not downgrade real failures to `Information`.
- High-frequency paths (polls, timers) use `LogThrottle`/`LogOnce` so the first occurrence and each distinct failure are written; reset the throttle or its category when the subsystem recovers. Never throttle or drop `Fatal` errors.
- Logging must never throw into app code. If the log file itself fails, the sink reports it through `Logging.WriteSelfLog` (trace/debugger output), because the file is unavailable.
- Never log secrets: no access or refresh tokens, `Authorization` headers, OAuth codes, client secrets or other credentials. Follow `PRIVACY.md`.
- The only unlogged catches allowed are expected non-error control flow (for example cancellation requested during shutdown or an `ObjectDisposedException` from an already-disposed optional object) and failures of the logging subsystem itself. If a catch could mask an unexpected failure, log it.

## Versioning and releases

- Versions come from Git tags via MinVer. Do **not** hardcode a release version in `NowPlaying.csproj` or `installer/NowPlaying.iss`; the `0.0.0` value in the installer is only a fallback for manual compiler runs.
- Use the manual `Release` workflow (`workflow_dispatch`, patch/minor/major) to release. Its read-only `build` job resolves the version, publishes the app, runs tests, and builds the installer; its `release` job verifies the checksums, creates the annotated tag (manual dispatch only), and publishes the GitHub release. It computes the next version from the latest stable `vMAJOR.MINOR.PATCH` tag. Manual tags still work for prereleases. Do not bump versions on every push to `master`.
- Manual dispatch reruns are idempotent: if a stable tag already points at the checked-out commit (for example after a previous run failed after tag creation), the workflow reuses the highest such tag instead of bumping again. A target tag that exists at a different commit fails the run rather than being reused. The release job's tag step peels annotated tags and tolerates an existing tag at the same commit.
- A tag pushed with the default `GITHUB_TOKEN` does not trigger another workflow run. Keep tag creation, build, and release in the same workflow run unless a PAT is configured.
- When the manual workflow creates the tag after checkout, pass the computed version with `-p:MinVerVersionOverride`; the local checkout does not contain the new tag yet.
- Builds between tags get a development version such as `1.0.1-alpha.0.5`.
- The `BuildInstaller` MSBuild target passes the MinVer version to Inno Setup and writes `SHA256SUMS.txt` for both `NowPlaying.exe` and the installer. Keep it the single place that sets the installer version.
- Release builds need the full Git history and tags. Keep `fetch-depth: 0` in CI/release checkouts.

## UI rules

- Opacity is **0 = invisible, 100 = fully opaque**. The default is 90.
- Use `DarkCheckBox` for settings checkboxes. `FlatStyle.Flat` checkboxes render invisible checkmarks on the dark theme.
- The now-playing card intentionally has no close button. Hide it with `Esc` or the tray icon; exit from the tray menu.
- The card has no menu button: **Pin window**, **Open Spotify**, **Settings** and **About Now Playing** live in the tray menu, so do not add a per-card menu again.
- The library button sits at the top right, aligned with the top of the title block. Its menu starts with Liked Songs, followed by editable playlists. The text column ends at `x = 370` and must not be narrowed.
- The About box reads the version from `Application.ProductVersion` (build metadata stripped) and its project links from `AboutForm.LinkUrls`; keep both in the About form rather than hardcoding them in the tray menu.
- Routine library actions are silent. Reserve `ShowBalloon` for failures and other urgent problems.
- The playlist list comes from `PlaylistCache` and opens from the plus button; do not add a playlist picker to Settings. Only playlists the user owns or can collaborate on are listed.
- The library button becomes a green circle-check when Liked Songs or at least one listed playlist contains the current track. Each confirmed destination carries its own check in the menu. Clicking a checked destination removes the track; clicking an unchecked one adds it. Unknown playlist membership comes from `PlaylistMembershipCache` and disables that row until confirmed.
- Spotify has no "which playlists contain this track" endpoint. Build membership from `GET /playlists/{id}/items`, one playlist per `snapshot_id`, and only when the playlist menu is opened. Never scan every playlist on each poll; development-mode apps are rate limited aggressively.
- Liked Songs needs the `user-library-read`/`user-library-modify` scopes and playlists need the `playlist-*` scopes, so adding a scope means existing connections must reconnect. `SpotifyClient.NeedsReconnect` checks every scope the app uses.
- Use Spotify's generic endpoints: `PUT`/`DELETE /me/library?uris=spotify:track:…`, `GET /me/library/contains?uris=…`, `POST /playlists/{id}/items` for adding, and `DELETE /playlists/{id}/items` with an `{"items":[{"uri":…}]}` body for removing. The per-type `/me/tracks` and `/playlists/{id}/tracks` endpoints answer `403` for development-mode apps since February 2026.
- In Local session mode, `SpotifyClient.FindTrackIdAsync` uses the ID from Spotify's current playback only when it matches the Windows session. Leave library state unknown and retry rather than inferring an ID from a catalog search.
- Match playlist membership from cached track IDs and confirmed recording codes (ISRCs) without waiting for catalog search. Add the playing release and remove the exact release saved in the destination. Check Liked Songs separately; a playlist match does not imply a like.
- A pinned card must come back after a restart: `TrayAppContext.ShouldShowCardAtStartup` shows it at startup, and `NowPlayingForm.EnsureTopMost` re-asserts the `WS_EX_TOPMOST` window style. Do not rely on assigning `Form.TopMost` again — it is a no-op while the property already reads `true`.
- A card shown from the tray or a second instance must take the foreground: `NowPlayingForm.ShowCard` calls `NativeMethods.ActivateForeground`, because Windows refuses `Form.Activate()` from a background process. A card that is only shown never receives `Deactivate`, so clicking elsewhere would no longer hide it.
- A tray double-click is one `MouseClick` plus a `DoubleClick`: the click already toggles the card, so `TrayAppContext.NotifyMouseDoubleClick` only restores the foreground a second press took away. Showing the card there again makes it hide and reappear.
- Clicking the tray icon deactivates the card before the click event arrives, so the deactivation may already have hidden it. `TrayAppContext.NotifyMouseClick` therefore asks `NowPlayingForm.WasJustHiddenByDeactivation` before showing it again, or the card would hide and immediately come back.
- A single left click toggles the card even while it is pinned; unpinning hides a visible inactive card, display changes revalidate the card bounds, and Settings/About suppress card show/activation through `SuppressHide`. Preserve `DecideTrayClick`, `ShouldHideOnUnpin`, `RevalidateDisplayBounds` and `MayShowOrActivate`.
- The card is mouse-only: its buttons must not be tab stops or handle keyboard activation (no Space/Enter activation and no focus ring). `Esc` is the only card keyboard shortcut and hides the card; all commands stay in the tray menu.
- The title block is sized for two lines (`208x52`). Re-measure the title font before reducing that height.
- Preserve the dark theme, owner-drawn controls, and the compact card layout.

## Installer and sandbox notes

- The installer is per-user only (no all-users mode or elevation), installs under `%LOCALAPPDATA%\Programs\NowPlaying`, installs the README and LICENSE, checks for the .NET 10 Desktop Runtime before installing, stops a running copy before replacing or removing files, and preserves settings/cache on uninstall.
- Startup is owned by the app, not the installer: `StartupManager` writes the quoted current executable to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying` and clears or respects Task Manager's disabled flag under `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run\NowPlaying`. The installer neither offers nor writes a startup task; uninstall removes the app-owned Run value (StartupApproved bookkeeping may remain). Do not add a startup task back to `installer/NowPlaying.iss`.
- `BuildInstaller` needs Inno Setup 7 or 6 installed locally; it looks for `ISCC.exe` in the usual per-user and Program Files locations. GitHub's Windows runners include Inno Setup 6, so CI and the release build job compile the installer without an install step. The installer's plain-text UTF-8 `LICENSE` needs Inno Setup 6.3+ (or 7).
- Artifacts are unsigned unless a signing workflow is explicitly added. Do not claim a build is signed when it is not.
- In DSH (or any low-integrity workspace sandbox), the sandbox labels the workspace directory itself with an inheritable Low integrity label. Every file created under it inherits that label, including files built later by a normal-integrity process, so `dist\` artifacts are Low even outside a sandboxed run. Running the installer or app directly from the repo can then fail with access denied for `%TEMP%` or `%APPDATA%`. Copy the artifact to a normal folder such as Downloads/Desktop (a copy outside the labeled tree gets a normal label), publish with `-o` outside the repo, or run the installed copy. Do not weaken app permissions to work around this.
- Build output (`dist/`) is generated and is ignored by Git.

## NuGet

- `NuGet.config` intentionally clears inherited package sources and uses only nuget.org.
- Do not add private or corporate feeds, credentials, or tokens to this repository.
