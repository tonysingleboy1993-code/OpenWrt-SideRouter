#define AppName "OpenWrt Side-Router"
#define AppVersion "1.0.0"
#define AppPublisher "OpenWrt Side-Router Contributors"
#define AppExeName "OpenWrtSideRouter.exe"

[Setup]
AppId={{8F5E3B7D-2C41-4A9E-9B60-3D7C4E12A501}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/tonysingleboy1993-code/OpenWrt-SideRouter
AppSupportURL=https://github.com/tonysingleboy1993-code/OpenWrt-SideRouter/issues
DefaultDirName={autopf}\OpenWrt-SideRouter
DefaultGroupName={#AppName}
OutputDir=..\dist
OutputBaseFilename=OpenWrt-SideRouter-Setup
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "..\build\OpenWrtSideRouter.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\assets\app.ico"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "..\assets\app-icon.png"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "..\build\assets\openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz"; DestDir: "{commonappdata}\OpenWrt-SideRouter"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\assets\app.ico"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\assets\app.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "{app}\{#AppExeName}"; Parameters: "--uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "CleanupOpenWrtSideRouter"
