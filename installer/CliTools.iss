[Setup]
AppId=Norethion.CliTools
AppName=CliTools
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Norethion
DefaultDirName={localappdata}\Programs\CliTools
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableWelcomePage=no
RestartApplications=no
WizardStyle=modern
SetupIconFile=..\src\CliTools.Web\CliTools.ico
UninstallDisplayIcon={app}\CliTools.exe
OutputDir=..\artifacts
OutputBaseFilename=CliTools-{#AppVersion}-win-x64-Setup
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Files]
Source: "..\artifacts\app\CliTools.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Packages}\microsoft.netcore.app.runtime.win-x64\{#Runtime}\LICENSE.TXT"; DestDir: "{app}\licenses\dotnet"; Flags: ignoreversion
Source: "{#Packages}\microsoft.netcore.app.runtime.win-x64\{#Runtime}\THIRD-PARTY-NOTICES.TXT"; DestDir: "{app}\licenses\dotnet"; Flags: ignoreversion
Source: "{#Packages}\microsoft.aspnetcore.app.runtime.win-x64\{#Runtime}\LICENSE.txt"; DestDir: "{app}\licenses\aspnetcore"; Flags: ignoreversion
Source: "{#Packages}\microsoft.aspnetcore.app.runtime.win-x64\{#Runtime}\THIRD-PARTY-NOTICES.TXT"; DestDir: "{app}\licenses\aspnetcore"; Flags: ignoreversion
Source: "{#Packages}\microsoft.windowsdesktop.app.runtime.win-x64\{#Runtime}\LICENSE"; DestDir: "{app}\licenses\desktop"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\CliTools"; Filename: "{app}\CliTools.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "CliTools"; ValueData: """{app}\CliTools.exe"" --startup"; Flags: uninsdeletevalue; Check: StartAtLogon
Root: HKCU; Subkey: "Software\Norethion\CliTools"; ValueType: string; ValueName: "Executable"; ValueData: "{app}\CliTools.exe"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Run]
Filename: "{app}\CliTools.exe"; Parameters: "{code:LaunchParameters}"; Description: "{cm:LaunchProgram,CliTools}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\CliTools.exe"; Parameters: "--startup"; Flags: nowait skipifnotsilent; Check: RestartInTray

[Code]
var
  IsUpgrade: Boolean;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    IsUpgrade := FileExists(ExpandConstant('{app}\CliTools.exe')) or
      RegValueExists(HKCU, 'Software\Norethion\CliTools', 'Executable');
end;

function LaunchParameters(Param: String): String;
begin
  if IsUpgrade then Result := '--startup' else Result := '';
end;

function StartAtLogon: Boolean;
begin
  Result := not RegValueExists(HKCU, 'Software\Norethion\CliTools', 'Executable') or
    RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CliTools');
end;

function RestartInTray: Boolean;
begin
  Result := ExpandConstant('{param:RESTARTINTRAY|0}') = '1';
end;
