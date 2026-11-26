# Code signing with SignPath Foundation

This repository is prepared for **SignPath Foundation** code signing. SignPath Foundation signs qualifying open-source Windows projects with a publicly trusted certificate; the published publisher name is **SignPath Foundation**.

## 1. Apply

1. Make sure this repository is public and carries the MIT license.
2. Confirm the **Code signing policy** and **Privacy policy** sections in [README.md](../README.md) and [PRIVACY.md](../PRIVACY.md) are current.
3. Apply through <https://signpath.org/>.
4. Install the [SignPath GitHub App](https://github.com/apps/signpath) and grant it access to `hwfo/now-playing`.
5. In SignPath, create a project for the repository and a release signing policy.
6. Create an artifact configuration for the application executable and one for the installer executable.
7. Install the SignPath trusted build system for GitHub.com if it is not already linked to the organization.

Approval and the exact project configuration are controlled by SignPath Foundation, not by this repository.

## 2. Artifact configuration

`actions/upload-artifact` stores each uploaded file as a ZIP. The SignPath artifact configuration therefore needs a `<zip-file>` root containing the PE file.

Application configuration (suggested slug: `app-exe`):

```xml
<artifact-configuration xmlns="http://signpath.io/artifact-configuration">
  <zip-file>
    <pe-file path="NowPlaying.exe" />
  </zip-file>
</artifact-configuration>
```

Installer configuration (suggested slug: `installer-exe`):

```xml
<artifact-configuration xmlns="http://signpath.io/artifact-configuration">
  <zip-file>
    <pe-file path="NowPlaying-Setup-*.exe" />
  </zip-file>
</artifact-configuration>
```

Use the exact slugs from your SignPath project in the repository variables below. If SignPath’s artifact configuration uses different path matching, adjust those files and the workflow copy steps accordingly.

The app and installer set the product name **Now Playing** and product version **1.0.0**. Add SignPath file-metadata restrictions for those values if your policy requires them.

## 3. GitHub configuration

Create an environment named **`release-signing`** under **Settings → Environments** and add required reviewers. The workflow uses that environment for signing.

Repository secrets:

- `SIGNPATH_API_TOKEN`
- `SIGNPATH_ORGANIZATION_ID`

Repository variables:

- `SIGNPATH_PROJECT_SLUG`
- `SIGNPATH_SIGNING_POLICY_SLUG`
- `SIGNPATH_APP_ARTIFACT_CONFIGURATION_SLUG`
- `SIGNPATH_INSTALLER_ARTIFACT_CONFIGURATION_SLUG`

The SignPath API token should belong to a user with submitter permission for this project/policy. Do not put the token in a workflow file.

## 4. Signing workflow

The manual workflow is `.github/workflows/signpath.yml`. It is dormant until all six values above exist; without them it logs a notice and exits successfully.

When configured, it:

1. Builds and tests the app.
2. Uploads `NowPlaying.exe` and requests an app signature.
3. Replaces `dist/NowPlaying.exe` with the signed version.
4. Builds the Inno Setup installer around the signed app.
5. Uploads the installer and requests an installer signature.
6. Uploads both signed files as the `NowPlaying-signed` artifact.

Run **Actions → Sign and release → Run workflow**, approve the `release-signing` environment if required, then download `NowPlaying-signed`.

The normal tag workflow (`release.yml`) still produces **unsigned** release assets until signing is integrated into a tag workflow after SignPath approval.

## 5. Release

Once the signed artifacts are verified:

1. Create a GitHub release from the signed `NowPlaying-Setup-*.exe` and `NowPlaying.exe`.
2. Mention the signature publisher and the SignPath Foundation code-signing policy in the release notes.
3. Verify the files on the released download:

```powershell
Get-AuthenticodeSignature .\NowPlaying.exe
Get-AuthenticodeSignature .\NowPlaying-Setup-1.0.0.exe
```

Both should report `Valid` and `SignPath Foundation`.

## SmartScreen note

SignPath Foundation’s signature establishes a trusted publisher and protects against tampering, but SmartScreen reputation is still independent. A new binary can still warn until it builds reputation; SignPath Foundation’s certificate may already carry reputation from other signed open-source projects.

Self-signed certificates do not solve SmartScreen and are not part of this workflow.
