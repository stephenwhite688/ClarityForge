; ClarityForge installer - Inno Setup 6
; Packages the self-contained win-x64 publish output (workstation UI + CLI).
;
; Build steps:
;   1. installer\publish.ps1   (dotnet publish UI + CLI, self-contained single-file)
;   2. ISCC installer\ClarityForge.iss        (from repo root)
;
; Output: installer\Output\ClarityForge-Setup-1.0.0.exe

#define AppName      "ClarityForge"
#define AppVersion   "1.0.1"
#define AppPublisher "Stephen White"
#define AppComments  "Audio forensic analysis and restoration workstation"
#define AppExeName   "ClarityForge.exe"
#define UiPublishDir   "publish\ui"
#define CliPublishDir  "publish\cli"

[Setup]
AppId={{7C4A9E2D-1F3B-4A5C-8D6E-9B2F0A1C3E5D}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppComments={#AppComments}
LicenseFile=License.rtf
InfoBeforeFile=InfoBefore.rtf
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=ClarityForge-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0
UninstallDisplayIcon={app}\{#AppExeName}

; Branding
SetupIconFile=..\src\UI\Assets\Main\clarityforge.ico
WizardImageFile=Wizard.bmp
WizardSmallImageFile=Small.bmp
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCopyright=Copyright (C) 2026 {#AppPublisher}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: checkedonce

[Files]
; Workstation UI (single-file self-contained exe + icon assets)
Source: "{#UiPublishDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#UiPublishDir}\Assets\*"; DestDir: "{app}\Assets"; Flags: ignoreversion recursesubdirs createallsubdirs
; Headless CLI (same assembly name - kept in its own subfolder)
Source: "{#CliPublishDir}\{#AppExeName}"; DestDir: "{app}\cli"; Flags: ignoreversion
; Documentation shipped with the program
Source: "..\docs\ClarityForge-Spec-v3.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "About.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "EULA.txt"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{#AppName} CLI"; Filename: "{app}\cli\{#AppExeName}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

; Per-user state written by the app: presets, whisper/ggml models, logs.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\ClarityForge"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; \
    Flags: nowait postinstall skipifsilent
