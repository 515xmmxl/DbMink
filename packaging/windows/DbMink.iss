#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef SourceDir
  #error SourceDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
[Setup]
AppId={{B8C4F2E1-6A3D-4E7B-9F10-2D5C8A7E4B61}
AppName=DbMink
AppVersion={#AppVersion}
AppPublisher=DbMink
DefaultDirName={localappdata}\Programs\DbMink
DefaultGroupName=DbMink
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=DbMink-{#AppVersion}-win-x64-setup
SetupIconFile=..\..\src\DbMink\Assets\AppIcon.ico
UninstallDisplayIcon={app}\DbMink.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\DbMink"; Filename: "{app}\DbMink.exe"
Name: "{autodesktop}\DbMink"; Filename: "{app}\DbMink.exe"; Tasks: desktopicon
[Languages]
; Inno 官方安装器不带 Unofficial 中文语言包，随仓库内置 6.7.1 对应的简体中文 .isl 保证 CI 自包含；仅列中文避免弹出语言选择框
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
[Run]
; 静默更新（/SILENT）完成后自动启动新版；交互安装仍保留完成页的运行勾选
Filename: "{app}\DbMink.exe"; Flags: nowait; Check: WizardSilent
Filename: "{app}\DbMink.exe"; Description: "{cm:LaunchProgram,DbMink}"; Flags: nowait postinstall skipifsilent
