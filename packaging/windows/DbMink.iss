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
; Inno Setup 6.5~6.7 将简体中文放在 Languages\Unofficial 下，仅列中文可避免弹出语言选择框，安装与卸载默认均为中文
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\Unofficial\ChineseSimplified.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
[Run]
Filename: "{app}\DbMink.exe"; Description: "{cm:LaunchProgram,DbMink}"; Flags: nowait postinstall skipifsilent
