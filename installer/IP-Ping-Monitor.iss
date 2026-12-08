#define AppName "IP Ping Monitor"
#define AppVersion "1.1.1"
#define AppExe "IPPingMonitor.exe"
#ifndef OutputFolder
  #define OutputFolder "..\release"
#endif

[Setup]
AppId={{E1D7DFB0-35A2-45FB-9A6D-30969B5AF1BB}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=SLCG
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
OutputDir={#OutputFolder}
OutputBaseFilename=IP-Ping-Monitor-Setup
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\IPPingMonitor.Desktop\Assets\monitor.ico
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#OutputFolder}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
