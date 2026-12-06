#define MyAppName "SGCL"
#define MyAppVersion "1.0.2"
#define MyAppPublisher "曙光鸽鸽"
#define MyAppExeName "ShiningGlowCraftLauncher.exe"
; 输出目录：默认相对路径（仓库内 artifacts），CI 或本地可通过 /DSiteDownloads=绝对路径 覆盖。
; 注意：Inno Setup 的 /D 只能覆盖未在脚本中 #define 的符号，故用 #ifndef 包裹以允许覆盖。
#ifndef SiteDownloads
  #define SiteDownloads "..\artifacts"
#endif

[Setup]
AppId={{B2E7C4A1-6F3D-4C8A-9E21-7A5D3B1C8F40}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://www.douyin.com/search/%E6%9B%99%E5%85%89%E9%B8%BD%E9%B8%BD
DefaultDirName={commonpf32}\SGCL
DefaultGroupName=SGCL
DisableProgramGroupPage=yes
LicenseFile=license.txt
OutputDir={#SiteDownloads}
OutputBaseFilename=SGCL-Setup-{#MyAppVersion}
SetupIconFile=..\sgcl.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
WizardImageFile=wizard.bmp
WizardSmallImageFile=wizard-small.bmp
WizardImageStretch=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

[Languages]
Name: "chs"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: checkedonce

[Files]
Source: "publish_fd\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "uninstaller_dist\卸载 SGCL.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\SGCL"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 SGCL"; Filename: "{app}\卸载 SGCL.exe"
Name: "{autodesktop}\SGCL"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[UninstallDelete]
; 通过“设置 / 控制面板”卸载时，把程序目录中的配置、缓存等残留一并清除
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{group}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 SGCL"; Flags: nowait postinstall skipifsilent

[Code]
const
  DotNetUrl = 'https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0/runtime';
  UninstallRegKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B2E7C4A1-6F3D-4C8A-9E21-7A5D3B1C8F40}_is1';
  UninstallExeName = '卸载 SGCL.exe';

function HasDesktop8In(BaseDir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(BaseDir + '\shared\Microsoft.WindowsDesktop.App\8.*', FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function HasDotNet8Desktop(): Boolean;
begin
  Result := HasDesktop8In(ExpandConstant('{pf64}\dotnet')) or HasDesktop8In(ExpandConstant('{pf}\dotnet'));
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not HasDotNet8Desktop() then
  begin
    if MsgBox('SGCL 需要 .NET 8 桌面运行时（Desktop Runtime）才能运行。' + #13#10#13#10 +
              '是否现在打开微软官方下载页面？安装完成后请重新运行本安装包。',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', DotNetUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    Result := False;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  UninstExe: String;
begin
  // 让“设置 / 控制面板”里的卸载入口调用我们自己的卸载程序，而不是 Inno 生成的 unins000.exe。
  // Inno 会在文件复制阶段末尾写入自己的卸载注册表项（指向 unins000.exe），
  // 因此在 ssPostInstall / ssDone 阶段覆盖 UninstallString 与 QuietUninstallString，
  // 确保最终生效的是指向“卸载 SGCL.exe”的入口。
  if (CurStep = ssPostInstall) or (CurStep = ssDone) then
  begin
    UninstExe := ExpandConstant('"{app}\' + UninstallExeName + '"');
    RegWriteStringValue(HKLM, UninstallRegKey, 'UninstallString', UninstExe);
    RegWriteStringValue(HKLM, UninstallRegKey, 'QuietUninstallString', UninstExe + ' /S');
  end;
end;
