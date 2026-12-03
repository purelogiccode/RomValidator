; Inno Setup script for ROM Validator.
;
; The release workflow compiles this script with:
;   ISCC.exe /DMyAppVersion=<version> /DMyArch=<x64|arm64>
;            /DSourceDir=<publish directory> /O<output directory>
;            installer/windows/RomValidator.iss

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif

#ifndef MyArch
  #define MyArch "x64"
#endif

#ifndef SourceDir
  #define SourceDir "..\..\publish\installer\win-x64"
#endif

#define MyAppName "ROM Validator"
#define MyAppPublisher "PureLogicCode.com"
#define MyAppUrl "https://github.com/purelogiccode/RomValidator"
#define MyAppExeName "RomValidator.exe"

[Setup]
AppId={{5C2E8B31-7A44-4D8F-9E6B-2F1C8A7D4B62}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}/issues
AppUpdatesURL={#MyAppUrl}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputBaseFilename=release_{#MyAppVersion}_win-{#MyArch}.Setup
SetupIconFile=..\..\RomValidator\icon\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0
VersionInfoVersion={#MyAppVersion}
#if MyArch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
