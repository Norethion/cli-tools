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

[Run]
Filename: "{app}\CliTools.exe"; Description: "{cm:LaunchProgram,CliTools}"; Flags: nowait postinstall skipifsilent
