; XHub Windows installer (Inno Setup) — XHub plan §5/§9 (N9).
; XHub ships independently of editor releases: this installer publishes the win-x64 XHub
; payload, registers the .xengine file association (per-user HKCU, no elevation needed for
; the association itself), and leaves version state (%LOCALAPPDATA%\XEngine\XHub) untouched
; on uninstall.
; Build via Installer/Windows/build-xhub-installer.ps1, which publishes the win-x64 layout:
;   <SourceDir>/XHub/            XHub.exe + dependencies (self-contained)

#ifndef Version
  #define Version "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\Build\Installer\xhub-publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\Build\Installer"
#endif

[Setup]
; Version-scoped AppId: XHub installs side-by-side with editor releases and never collides
; with the XEngine_Editor_* entries from XEngine.iss.
AppId=XEngine_XHub_{#Version}
AppName=XHub {#Version}
AppVersion={#Version}
AppPublisher=XEngine
AppPublisherURL=https://github.com/FlameskyDexive/XEngine
AppUpdatesURL=https://github.com/FlameskyDexive/XEngine/releases
; Per-user by default (no elevation); the dialog still allows machine-wide.
DefaultDirName={autopf}\XEngine\XHub
DefaultGroupName=XEngine
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=XHubSetup-{#Version}-win-x64
SetupIconFile=..\..\XHub\Assets\xhub.ico
UninstallDisplayIcon={app}\XHub.exe
UninstallDisplayName=XHub {#Version}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequiredOverridesAllowed=dialog

[Files]
Source: "{#SourceDir}\XHub\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
; .xengine association (§5): HKCU per-user by default; HKLM when elevated.
Name: "fileassoc"; Description: "{cm:AssocFileExtension,XHub,.xengine}"; GroupDescription: "{cm:AdditionalIcons}"

[Icons]
Name: "{group}\XHub"; Filename: "{app}\XHub.exe"
Name: "{autodesktop}\XHub"; Filename: "{app}\XHub.exe"; Tasks: desktopicon

[Registry]
; File association rooted per-user so a per-user install needs no elevation. The command goes
; through XHub's --open handler (planning doc §4.3).
Root: HKCU; Subkey: "Software\Classes\.xengine"; ValueType: string; ValueName: ""; ValueData: "XEngine.Project"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKCU; Subkey: "Software\Classes\XEngine.Project"; ValueType: string; ValueName: ""; ValueData: "XEngine Project"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKCU; Subkey: "Software\Classes\XEngine.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\XHub.exe,0"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKCU; Subkey: "Software\Classes\XEngine.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\XHub.exe"" --open ""%1"""; Flags: uninsdeletekey; Tasks: fileassoc

[Run]
Filename: "{app}\XHub.exe"; Description: "{cm:LaunchProgram,XHub}"; Flags: nowait postinstall skipifsilent
