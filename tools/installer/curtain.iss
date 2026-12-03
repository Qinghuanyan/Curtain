; Curtain 安装器（Inno Setup 6）。由 tools\build-installer.ps1 调用：
;   ISCC.exe /DAppVersion=1.9.8 /DAppSource=<release\Curtain-Setup> /O<release> curtain.iss
; 不依赖任何上游脚本，按 Curtain 的目录结构自行声明。

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppSource
  #define AppSource "..\..\release\Curtain-Setup"
#endif

#define AppName "Curtain"
#define AppPublisher "Qinghuanyan"
#define AppUrl "https://github.com/Qinghuanyan/Curtain"
#define AppExe "CurtainConsole.exe"

[Setup]
AppId={{A7F1B3C4-5D6E-4F70-9A11-C0DE1234ABCD}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
DefaultDirName={autopf}\Curtain
DefaultGroupName=Curtain
DisableProgramGroupPage=yes
OutputBaseFilename=Curtain-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExe}
; 允许 winget / 静默部署
AllowNoIcons=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Curtain"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\卸载 Curtain"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Curtain"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动 Curtain"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; 卸载前先完全还原（清规则 + 卸注入 + 还原窗口状态），避免残留
Filename: "{app}\{#AppExe}"; Parameters: "--full-restore"; Flags: runhidden; RunOnceId: "CurtainRestore"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{localappdata}\Curtain"
