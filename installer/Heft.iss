; Built by build.ps1, which passes in the version number.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
; Never change AppId: it is how Windows recognises an upgrade of the same app.
AppId={{B8C6A5D2-3F0E-4E57-9C41-7A1D5E2F6B90}
AppName=Heft
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=djdevMoo
DefaultDirName={autopf}\Heft
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=HeftSetup
SetupIconFile=..\Heft\Heft.ico
UninstallDisplayIcon={app}\Heft.exe
UninstallDisplayName=Heft
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes

[Tasks]
Name: desktopicon; Description: "Add a desktop icon"

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Heft"; Filename: "{app}\Heft.exe"
Name: "{autodesktop}\Heft"; Filename: "{app}\Heft.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Heft.exe"; Description: "Open Heft"; Flags: nowait postinstall skipifsilent
