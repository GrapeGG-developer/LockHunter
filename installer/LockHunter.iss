; Inno Setup script for LockHunter (Windows)
; Сборка: powershell -File scripts\publish.ps1  ->  publish\Desktop\
; Затем открыть в Inno Setup Compiler или: iscc installer\LockHunter.iss

#define MyAppName "LockHunter"
#define MyAppVersion "1.0.0"
#define MyAppExeName "LockHunter.exe"

[Setup]
AppId={{7B8E2C41-5A1D-4E6B-9C2A-1D3E5F7A9B0C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=LockHunter
DefaultDirName={autopf}\LockHunter
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputDir=..\publish\installer
OutputBaseFilename=LockHunter-Setup-{#MyAppVersion}
Compression=lzma
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительно:"

[Files]
Source: "..\publish\Desktop\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\LockHunter"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\LockHunter"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить LockHunter"; Flags: nowait postinstall skipifsilent
