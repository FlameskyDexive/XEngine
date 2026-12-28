; XEngine Windows installer (Inno Setup).
; Build via Installer/Windows/build-installer.ps1, which publishes the win-x64 layout first:
;   <SourceDir>/XEngine/            editor (self-contained) + tools/ (xengine-cli) + harness/skills/ + dotnet/ + payloads/
; Version-scoped AppId + versioned DefaultDirName enable side-by-side installs:
; each engine version is its own ARP entry, start-menu group, and folder. User state
; (%LOCALAPPDATA%\XEngine\EditorModules\<version> + PlatformSDKs) is per-user and survives
; uninstall unless the user opts into the cleanup prompts at uninstall time.

#ifndef Version
  #define Version "1.0.0a1"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\Build\Installer\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\Build\Installer"
#endif

[Setup]
AppId=XEngine_Editor_{#Version}
AppName=XEngine {#Version}
AppVersion={#Version}
AppPublisher=XEngine
AppPublisherURL=https://github.com/FlameskyDexive/XEngine
AppUpdatesURL=https://github.com/FlameskyDexive/XEngine/releases
; {autopf} resolves per the privileges the user picks at the dialog: Program Files (admin) or
; %LOCALAPPDATA%\Programs (per-user, no elevation).
DefaultDirName={autopf}\XEngine {#Version}
DefaultGroupName=XEngine {#Version}
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=XEngineSetup-{#Version}-win-x64
SetupIconFile=..\..\XEngine.Editor\xengine.ico
UninstallDisplayIcon={app}\XEngine.Editor.exe
UninstallDisplayName=XEngine {#Version}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequiredOverridesAllowed=dialog
LicenseFile=..\..\LICENSE

[Files]
Source: "{#SourceDir}\XEngine\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "addcli"; Description: "Add 'xengine' CLI to user PATH (recommended)"; GroupDescription: "{cm:AdditionalIcons}"

[Icons]
Name: "{group}\XEngine {#Version}"; Filename: "{app}\XEngine.Editor.exe"
Name: "{group}\Uninstall XEngine {#Version}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\XEngine {#Version}"; Filename: "{app}\XEngine.Editor.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\tools\xengine.exe"; Parameters: "cli install --engine-root ""{app}"""; StatusMsg: "Registering xengine CLI in user PATH..."; Flags: runhidden; Tasks: addcli

[Code]
function InitializeSetup(): Boolean;
begin
  Result := True;
end;

// Uninstall-time cleanup prompts. Editor modules and platform SDKs live in the user profile and
// are shared BY VERSION across installs on this machine; deleting them is the user's call.
// Silent uninstalls (/VERYSILENT) never prompt — scripted MsgBoxes are NOT suppressed by
// /SUPPRESSMSGBOXES, so gate on UninstallSilent() and keep user data instead of hanging.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ModulesDir: string;
  SdksDir: string;
begin
  if CurUninstallStep <> usUninstall then
    exit;
  if UninstallSilent() then
    exit;
  ModulesDir := ExpandConstant('{localappdata}') + '\XEngine\EditorModules';
  SdksDir := ExpandConstant('{localappdata}') + '\XEngine\PlatformSDKs';
  if DirExists(ModulesDir) then
  begin
    if MsgBox(
        'Delete the editor module store for all XEngine versions on this user?' + #13#10 +
        ModulesDir + #13#10#13#10 +
        'These are the platform build modules installed from the launcher Settings page.',
        mbConfirmation, MB_YESNO) = IDYES then
      DelTree(ModulesDir, True, True, True);
  end;
  if DirExists(SdksDir) then
  begin
    if MsgBox(
        'Delete the platform SDK cache for all XEngine versions on this user?' + #13#10 +
        SdksDir + #13#10#13#10 +
        'These include large toolchains (Android JDK/SDK/NDK, OpenHarmony SDK) that were ' +
        'downloaded through the managed installers and would need to be re-downloaded.',
        mbConfirmation, MB_YESNO) = IDYES then
      DelTree(SdksDir, True, True, True);
  end;
end;
