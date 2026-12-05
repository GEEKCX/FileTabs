; Inno Setup script for FileTabs per-user install.
; Bilingual wizard: Simplified Chinese (default on Chinese Windows) and English.
; CI passes the version with /DMyAppVersion=2.0.0; a local build falls back to
; the value below, which must match <Version> in FileTabs.csproj.

#ifndef MyAppVersion
#define MyAppVersion "1.6.3"
#endif

#define MyAppName "FileTabs"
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
; 安装向导语言选择：非中文系统自动落到 english，中文系统默认简体中文。
ShowLanguageDialog=auto
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
; 简体中文语言包来自 Inno Setup 官方仓库 Files/Languages/ChineseSimplified.isl，
; 随仓库提交到根目录 languages/。路径按 ISCC 的工作目录解析（本仓库与 CI 都在
; 仓库根运行 ISCC），与 [Files] 里 bin\Release\... 的写法保持一致。
Name: "chinesesimp"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
; 英文与中文的自定义文案都显式给出，避免向导里出现半截英文/半截中文。
english.CreateDesktopIcon=Create a &desktop shortcut
chinesesimp.CreateDesktopIcon=创建桌面快捷方式(&D)
english.AdditionalIcons=Additional shortcuts:
chinesesimp.AdditionalIcons=附加快捷方式：
english.LaunchProgram=Launch {#MyAppName}
chinesesimp.LaunchProgram=启动 {#MyAppName}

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
