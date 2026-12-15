#define MyAppName "Now Playing"
#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef MyFileVersion
  #define MyFileVersion "0.0.0.0"
#endif
#define MyAppPublisher "hwfo"
#define MyAppUrl "https://github.com/hwfo/now-playing"
#define MyAppExeName "NowPlaying.exe"
; BuildInstaller passes /DMyAppSource=<absolute PublishDir\NowPlaying.exe>.
#ifndef MyAppSource
  #define MyAppSource "..\dist\NowPlaying.exe"
#endif
#define MyAppId "{{8F1C9A9E-6F62-4C7B-9F10-6A0D8F7B2C41}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
DefaultDirName={localappdata}\Programs\NowPlaying
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; Installation is per-user only: paths, shortcuts, and the startup entry all
; belong to the installing user. Do not add
; PrivilegesRequiredOverridesAllowed=dialog (all-users mode would write to the
; wrong profile).
PrivilegesRequired=lowest
OutputDir=..\dist\installer
OutputBaseFilename=NowPlaying-Setup-{#MyAppVersion}
SetupIconFile=..\assets\icon.ico
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=no
RestartApplications=no
AllowNoIcons=yes
SetupLogging=yes
VersionInfoVersion={#MyFileVersion}
VersionInfoDescription={#MyAppName} installer
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyFileVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoCopyright=Copyright © 2026 hwfo

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

; "Start with Windows" is owned by the app (Settings > Start with Windows),
; which writes HKCU\...\Run\NowPlaying. The installer does not offer a startup
; task or write that value, so upgrades and uninstalls never change the user's
; app-controlled choice (uninstall removes the app-owned value).
[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#MyAppSource}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  StartupRunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupValueName = 'NowPlaying';
  DesktopRuntimeKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  DotNetDownloadUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0';

{ The app is framework-dependent (win-x64), so it needs the .NET 10 Desktop
  Runtime. Depending on which installer registered the runtime, it appears in
  the 64-bit or the 32-bit registry view; also accept a runtime in the standard
  Program Files location. }
function NamesHaveVersion10(const Names: TArrayOfString): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(Names) - 1 do
    if Pos('10.', Names[I]) = 1 then
    begin
      Result := True;
      Exit;
    end;
end;

function RegistryHasDesktopRuntime10(RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
begin
  Result := False;
  { Current .NET installers record each shared framework version as a value
    under the framework key; older layouts used subkeys, so accept either. }
  if RegGetValueNames(RootKey, DesktopRuntimeKey, Names) then
    if NamesHaveVersion10(Names) then
    begin
      Result := True;
      Exit;
    end;
  if RegGetSubkeyNames(RootKey, DesktopRuntimeKey, Names) then
    if NamesHaveVersion10(Names) then
      Result := True;
end;

function DirectoryHasDesktopRuntime10(const Directory: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(Directory + '\10.*', FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function HasDotNet10DesktopRuntime: Boolean;
begin
  Result :=
    RegistryHasDesktopRuntime10(HKLM64) or
    RegistryHasDesktopRuntime10(HKLM32) or
    DirectoryHasDesktopRuntime10(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App'));
end;

function InitializeSetup: Boolean;
begin
  Result := HasDotNet10DesktopRuntime;
  if not Result then
    SuppressibleMsgBox(
      'Now Playing requires the .NET 10 Desktop Runtime (x64), which was not found on this computer.'
      + #13#10 + #13#10
      + 'Install it from ' + DotNetDownloadUrl + ' and run Setup again.',
      mbCriticalError, MB_OK, IDOK);
end;

{ Stop any running Now Playing process so the single-file exe can be replaced
  on upgrade and removed on uninstall. taskkill matches by image name; this
  per-user install owns NowPlaying.exe and Pascal Script cannot filter by
  executable path, so an unrelated process with the same image name is the
  only thing this could also stop. Exit code 128 means no matching process was
  running (nothing to stop). }
function StopRunningApp: String;
var
  ResultCode: Integer;
begin
  Result := '';
  if not Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExeName} /F', '',
              SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := 'Setup could not run taskkill to stop Now Playing. Close Now Playing from the tray menu and run Setup again.'
  else if (ResultCode <> 0) and (ResultCode <> 128) then
    Result := 'Setup could not stop a running Now Playing process (taskkill exit code '
      + IntToStr(ResultCode) + '). Close Now Playing from the tray menu and run Setup again.';
end;

procedure RemoveStartupEntry;
begin
  if RegValueExists(HKCU, StartupRunKey, StartupValueName) then
    if not RegDeleteValue(HKCU, StartupRunKey, StartupValueName) then
      SuppressibleMsgBox(
        'Now Playing could not remove its startup entry from HKCU\Software\Microsoft\Windows\CurrentVersion\Run. Remove "NowPlaying" manually if it remains.',
        mbError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { The installer never writes the startup Run value: the app owns it through
    Settings > Start with Windows. Upgrading therefore leaves the user's
    startup choice untouched; uninstall removes the app-owned value. }
  Result := StopRunningApp;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StopError: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopError := StopRunningApp;
    if StopError <> '' then
      SuppressibleMsgBox(StopError, mbError, MB_OK, IDOK);
    RemoveStartupEntry;
  end;
end;
