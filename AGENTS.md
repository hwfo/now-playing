# Agent guidelines

This file describes how coding agents should work in this repository.

## Project facts

- Windows tray app for Spotify now-playing data.
- .NET 10 WinForms, published as a single file.
- App project: `NowPlaying.csproj`
- Tests: `tests/NowPlaying.Tests/NowPlaying.Tests.csproj` (xUnit v3)
- Installer: `installer/NowPlaying.iss` (Inno Setup 7, per-user)
- CI: `.github/workflows/ci.yml` (pushes to `master`, and pull requests targeting `master`)
- Release: `.github/workflows/release.yml` (tags matching `v*.*.*`)

## Build and test

```powershell
.\build.ps1 -Test          # publish the app and run all unit tests
.\build-installer.ps1      # build the app and installer
.\build-installer.ps1 -SkipBuild
```

Useful test-only command:

```powershell
dotnet run --project tests\NowPlaying.Tests\NowPlaying.Tests.csproj -c Release
```

- `build.ps1` stops a running `NowPlaying` process and deletes `dist`, `bin`, and `obj` before building.
- The test project is xUnit v3 on Microsoft.Testing.Platform. `global.json` configures the runner.
- Keep the build at zero warnings.

## Test rules

- Unit tests only. Do not add tests that call the Spotify or Deezer APIs, write to the real registry, depend on a Windows media session, or require an interactive desktop.
- Tests must assert real behavior; do not add placeholder, smoke, or self-test checks.
- There is no `--selftest` mode and no self-test harness. Tests belong in the test project.
- Tests must not touch the user's real settings or cache. Use `TempDirectory` and the internal `Load(path)`/`Save(path)` seams.
- If `dotnet test` cannot run in a restricted sandbox because of named-pipe IPC, use the `dotnet run` command above; both run the same tests.

## Versioning and releases

- Versions come from Git tags via MinVer. Do **not** hardcode a release version in `NowPlaying.csproj` or `installer/NowPlaying.iss`; the `0.0.0` value in the installer is only a fallback for manual compiler runs.
- To release, tag a commit with `vMAJOR.MINOR.PATCH` (for example `v1.1.0`). Do not bump versions on every push to `master`.
- Builds between tags get a development version such as `1.0.1-alpha.0.5`.
- The installer reads its version from the published exe. Keep `build-installer.ps1` as the single place that passes the version to Inno Setup.
- Release builds need the full Git history and tags. Keep `fetch-depth: 0` in CI/release checkouts.

## UI rules

- Opacity is **0 = invisible, 100 = fully opaque**. The default is 90.
- Use `DarkCheckBox` for settings checkboxes. `FlatStyle.Flat` checkboxes render invisible checkmarks on the dark theme.
- The now-playing card intentionally has no close button. Hide it with `Esc` or the tray icon; exit from the tray menu.
- Keep **Always on top** and **Settings** in the single top-right card menu instead of adding separate icon buttons.
- The title block is sized for two lines (`208x52`). Re-measure the title font before reducing that height.
- Preserve the dark theme, owner-drawn controls, and the compact card layout.

## Installer and sandbox notes

- The installer is per-user, installs under `%LOCALAPPDATA%\Programs\NowPlaying`, and preserves settings/cache on uninstall.
- Artifacts are unsigned unless a signing workflow is explicitly added. Do not claim a build is signed when it is not.
- In DSH (or any low-integrity workspace sandbox), files created in the repo inherit a Low integrity label. Running the installer or app directly from the repo can then fail with access denied for `%TEMP%` or `%APPDATA%`. Copy the artifact to a normal folder such as Downloads/Desktop, or run the installed copy. Do not weaken app permissions to work around this.
- Build output (`dist/`) is generated and is ignored by Git.

## NuGet

- `NuGet.config` intentionally clears inherited package sources and uses only nuget.org.
- Do not add private or corporate feeds, credentials, or tokens to this repository.
