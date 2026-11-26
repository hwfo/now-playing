# Agent guidelines

This file describes how coding agents should work in this repository, with emphasis on the SignPath Foundation signing process.

## Project facts

- Windows tray app for Spotify now-playing data.
- .NET 10 WinForms, single-file publish.
- Main project: `NowPlaying.csproj`
- Tests: `NowPlaying.Tests.csproj`
- Installer definition: `installer/NowPlaying.iss`
- Signing setup: `docs/SIGNING.md`
- Signing workflow: `.github/workflows/signpath.yml`
- Normal CI: `.github/workflows/ci.yml`
- Release workflow: `.github/workflows/release.yml`

## Build and test

```powershell
dotnet build NowPlaying.csproj -c Release
dotnet build NowPlaying.Tests.csproj -c Release
.\dist\tests\NowPlaying.Tests.exe
.\build.ps1 -Test
.\build-installer.ps1
```

CI expects all self-tests to pass. Do not merge changes that break the self-tests.

## SignPath: important rules

1. **The SignPath Foundation application is per project.**
   - A new application is required only if the project/repository/ownership changes.
   - A new version does **not** require reapplying to SignPath Foundation.
   - Each new version is a new **signing request**, and SignPath Foundation requires manual approval of each release/signing request.

2. **Never claim a build is signed unless it is.**
   - Unsigned artifacts must be labelled unsigned.
   - The normal tag release workflow currently produces unsigned artifacts.
   - Signed artifacts are produced by the manual **Sign and release** workflow (`.github/workflows/signpath.yml`) after SignPath is configured.

3. **Signing order is mandatory.**
   - Sign `NowPlaying.exe` first.
   - Replace `dist/NowPlaying.exe` with the signed executable.
   - Build the Inno Setup installer around that signed executable.
   - Sign `NowPlaying-Setup-*.exe` afterwards.
   - Never sign an installer that embeds an unsigned app.
   - If the installer embeds a changed app, both artifacts must be signed again.

4. **Manual approval is part of the process.**
   - The `release-signing` GitHub environment may require reviewer approval.
   - SignPath may require approval of the signing request itself.
   - Do not remove approval requirements or automate approval to bypass this.

5. **Do not commit signing credentials.**
   - Never commit `SIGNPATH_API_TOKEN`, certificates, private keys, `.pfx`, `.cer`, or generated tokens.
   - Secrets live in GitHub repository/environment secrets.
   - Project and policy slugs live in repository variables.

6. **Only sign binaries built from this repository.**
   - Do not sign third-party binaries, downloaded executables, or locally modified builds outside the workflow.
   - Do not fake or manipulate the unsigned artifact upload.

7. **Keep product metadata consistent.**
   - Product name: **Now Playing**
   - Product version must match the version in `NowPlaying.csproj` and `installer/NowPlaying.iss`.
   - Bump all version locations together.

## Required SignPath configuration

Once SignPath Foundation accepts the project, configure:

Environment:

- `release-signing`

Secrets:

- `SIGNPATH_API_TOKEN`
- `SIGNPATH_ORGANIZATION_ID`

Repository variables:

- `SIGNPATH_PROJECT_SLUG`
- `SIGNPATH_SIGNING_POLICY_SLUG`
- `SIGNPATH_APP_ARTIFACT_CONFIGURATION_SLUG`
- `SIGNPATH_INSTALLER_ARTIFACT_CONFIGURATION_SLUG`

Artifact configurations are described in `docs/SIGNING.md`. Update the artifact-configuration slugs and the workflow copy paths if SignPath uses a different artifact layout.

## Release checklist

For each version after SignPath approval:

1. Bump the version consistently in `NowPlaying.csproj` and `installer/NowPlaying.iss`.
2. Run the app and test build; ensure all self-tests pass.
3. Build the unsigned app.
4. Submit the app for SignPath signing; approve the request.
5. Put the signed app back at `dist/NowPlaying.exe`.
6. Build the Inno Setup installer.
7. Submit the installer for SignPath signing; approve the request.
8. Verify both files:

   ```powershell
   Get-AuthenticodeSignature .\dist\NowPlaying.exe
   Get-AuthenticodeSignature .\dist\installer\NowPlaying-Setup-*.exe
   ```

   Both should report `Valid`.

9. Publish only the signed app and installer in the release.
10. Keep the code-signing policy line in the release notes:

    > Free code signing provided by SignPath.io, certificate by SignPath Foundation.

11. Never publish a release labelled signed if either artifact is still unsigned.

## Before SignPath approval

- Do not claim SignPath signing is active.
- The release page must say the current build is unsigned and that the SignPath Foundation application is pending.
- Do not invent reputation, download counts, stars, or coverage.
- If SignPath declines, do not bypass the decision or sign with an unauthorized certificate.

## Repository/CI expectations

- Keep `.github/workflows/ci.yml` green.
- Keep `Directory.Build.props` test-project isolation in place; restoring the test project must not overwrite the app's NuGet assets.
- Keep the Inno installer per-user (`PrivilegesRequired=lowest`) and preserve user data on uninstall.
- Do not add analytics, telemetry, or unexpected network calls without updating `PRIVACY.md` and the in-app disclosures.

## SmartScreen note

Signing removes the unknown-publisher warning but does not guarantee immediate SmartScreen reputation. Do not describe a signed build as automatically trusted; reputation builds over time. Self-signed certificates are not a substitute for SignPath Foundation/public trust.
