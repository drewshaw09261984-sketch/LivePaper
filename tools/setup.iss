; LivePaper installer for current-user, non-admin installation.
; Build: tools\publish.ps1 then ISCC.exe tools\setup.iss

#define AppName "LivePaper"
#define AppExe "LivePaper.App.exe"
#define Publisher "LivePaper"
#define AppVersion "1.0.0"
#define SourceDir "..\publish\LivePaper"

[Setup]
AppId={{LIVEPAPER-09261984-7A2D-4D45-A9C3-2D4B9F1A10E6}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=..\publish
OutputBaseFilename=LivePaper-{#AppVersion}-Setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start LivePaper when Windows starts"; GroupDescription: "Startup options:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\LivePaper"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall LivePaper"; Filename: "{uninstallexe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LivePaper"; ValueData: """{app}\{#AppExe}"""; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch LivePaper"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
begin
  if CurStep = ssInstall then
  begin
    Exec('taskkill.exe', '/T /F /IM LivePaper.App.exe', '', SW_HIDE,
      ewWaitUntilTerminated, ErrorCode);
  end;
end;
