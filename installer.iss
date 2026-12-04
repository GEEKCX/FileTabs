; Inno Setup script for FileTabs per-user install.

#define MyAppName "FileTabs"
#define MyAppVersion "1.6.1"
#define MyAppPublisher "GEEKCX"
#define MyAppExeName "FileTabs.exe"

[Setup]
AppId={{7E6D039C-417B-4E26-9A00-D81088D3F6D7}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=FileTabs-{#MyAppVersion}-setup
OutputDir=installer
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

; 安装版打包 publish-dir 整个目录（自包含、ReadyToRun），不再把单文件
; exe 放进安装包：单文件版每次冷启动都要把自己解压到临时目录，安装版
; 直接用目录里的托管 DLL，省掉这段自解压开销。Everything64.dll 也在
; publish-dir 里，随目录一起安装，不需要单独列一行。
[Files]
Source: "bin\Release\net10.0-windows\win-x64\publish-dir\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall-redirect"; RunOnceId: "UninstallRedirect"; Flags: runhidden
