; 聚焦搜索安装脚本（Inno Setup 6）
; 编译：ISCC.exe "E:\Global search\installer\FocusSearch.iss"

#define MyAppName "聚焦搜索"
#define MyAppVersion "2.0.0"
#define MyAppExeName "FocusSearch.exe"
#define MyAppIcon "E:\Global search\src\FocusSearch.App\Assets\FocusSearch.ico"
#define SourceDir "E:\Global search\dist\app"
#define OutputDir "E:\Global search\dist"

[Setup]
; 固定 AppId：升级安装时识别为同一个程序，不会装出第二份
AppId={{7C3E5A21-9D48-4B6E-A1F2-6B0D4E8C93A7}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
; 所有用户可用，需要管理员权限；允许用户在向导里改成仅当前用户
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName=E:\Program Files\FocusSearch
DefaultGroupName={#MyAppName}
; 亚克力的最低系统要求是 Win10 1809
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 程序用单实例互斥，运行时安装会提示先关闭
AppMutex=Global\FocusSearch.SingleInstance
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=FocusSearch-Setup-{#MyAppVersion}-x64
SetupIconFile={#MyAppIcon}
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; \
    Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'FocusSearch';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    { 开机自启项指向已删除的可执行文件，必须清掉 }
    RegDeleteValue(HKEY_CURRENT_USER, RunKey, RunValue);

    { 用户数据（%APPDATA%\FocusSearch）一律保留。
      早先这里弹窗问是否删除，实测静默卸载（/SUPPRESSMSGBOXES）会直接走「是」，
      把配置和使用记录一起删掉——卸载不该有这种不可逆的风险，所以改成永不删除。 }
  end;
end;
