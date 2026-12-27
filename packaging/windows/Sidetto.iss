; 文件职责：将已验证的 Windows x64 自包含发布目录封装为全机安装包。
; 安装范围：应用文件、快捷方式和卸载记录。仅交互卸载可在用户确认后清理所列独立账户。
; 构建入口：同目录 Build-Installer.ps1 提供版本、发布目录、输出目录和简体中文语言文件。

#ifndef LegacyManifest
  #define LegacyManifest SourcePath + "\LegacyFlatFiles.sha256"
#endif
#ifndef ProductName
  #define ProductName "Sidetto"
#endif
; 过渡版按安装包前缀选择重启入口。隔离升级测试会用旧文件名封装上一版。
#ifndef FilePrefix
  #define FilePrefix "Sidetto"
#endif

[Setup]
; 发布名称可以调整，但安装标识不可更换，否则 Windows 将把升级识别为第二份安装。
AppId={{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}
AppName={#ProductName}
AppVersion={#AppVersion}
AppVerName={#ProductName} {#AppVersion}
VersionInfoVersion={#FileVersion}
VersionInfoProductName={#ProductName}
VersionInfoDescription={#ProductName} Setup
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\{#ProductName}
UsePreviousAppDir=yes
DisableWelcomePage=no
DisableReadyPage=no
DisableDirPage=no
DisableProgramGroupPage=yes
; 验收配方只有随机标识、个人注册表与临时快捷方式。发行包没有个人安装选项。
#ifdef IsolatedFixture
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDirPath}
OutputBaseFilename={#FilePrefix}-{#AppVersion}-Setup-x64
SetupIconFile=..\..\assets\branding\Sidetto.ico
UninstallDisplayIcon={app}\{#FilePrefix}.exe
WizardStyle=modern
Compression=lzma2/normal
; 各入口包含相同的框架代码，固实压缩让相邻文件共享压缩历史。
LZMADictionarySize=98304
SolidCompression=yes
; 更新遇到已占用的文件时，不自动关闭用户正在使用的远程会话窗口。
CloseApplications=no
RestartApplications=no

[Languages]
; Windows 显示语言没有匹配项时，向导选用列表中的第一种语言。
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zhcn"; MessagesFile: "{#ChineseMessages}"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
#ifndef IsolatedFixture
Source: "{#DirectoryGuard}"; DestName: "Sidetto.DirectoryGuard.exe"; Flags: dontcopy
#endif
; 历史校验清单仅在升级时释放到安装器私有临时目录，不作为应用文件安装。
Source: "{#LegacyManifest}"; Flags: dontcopy
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#ProductName}"; Filename: "{app}\{#FilePrefix}.exe"; WorkingDir: "{app}"
#ifdef EnableRepair
Name: "{autoprograms}\{#ProductName} {cm:RepairTool}"; Filename: "{app}\{#FilePrefix}.Updater.exe"; Parameters: "--repair"; WorkingDir: "{app}"
#endif
Name: "{autodesktop}\{#ProductName}"; Filename: "{app}\{#FilePrefix}.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; 仅手动安装提供启动选项。首次从应用内更新也能选目录，但仍由原更新器在清理旧目录后负责重启。
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#FilePrefix}.exe"""; Description: "{cm:LaunchProgram,{#ProductName}}"; Flags: nowait postinstall skipifsilent; Check: not IsAppUpdate

[CustomMessages]
zhcn.PersonalPath=这是个人文件夹。请选择其他安装位置，例如 %1。
en.PersonalPath=This is a personal folder. Choose another location, such as %1.
zhcn.MachinePath=请选择本机上所有账户都能打开、只有管理员能更改的程序文件夹，例如 %1。
en.MachinePath=Choose a local program folder that all users can open and only administrators can change, such as %1.
zhcn.ParentTitle=要把 Sidetto 安装在这里吗？
en.ParentTitle=Install Sidetto here?
zhcn.ParentPath=其他账户可以更改上级文件夹的权限，可能移走或替换 Sidetto。
en.ParentPath=Other users can change permissions on a parent folder and may be able to move or replace Sidetto.
zhcn.ReplaceableParent=其他账户可以删除或重命名上级文件夹，可能移走或替换 Sidetto。
en.ReplaceableParent=Other users can delete or rename a parent folder and may be able to move or replace Sidetto.
zhcn.ParentDetail=%1%n%n%2%n%nSidetto 需要管理员权限。建议安装到 %3。
en.ParentDetail=%1%n%n%2%n%nSidetto requires administrator privileges. We recommend installing it in %3.
zhcn.ChooseAgain=重新选择文件夹
en.ChooseAgain=Choose another folder
zhcn.UseFolder=继续使用这个位置
en.UseFolder=Use this location
zhcn.RecheckParent=请重新选择安装位置，或在安装向导中确认继续使用这个文件夹。
en.RecheckParent=Choose another location or confirm this folder in the setup wizard.
zhcn.CannotOpen=部分账户无法通过这个路径打开 Sidetto。请选择所有账户都能访问的位置，例如 %1。
en.CannotOpen=Some accounts can't open Sidetto from this path. Choose a location all users can access, such as %1.
zhcn.OccupiedPath=这个文件夹里已有其他文件。请选择空文件夹，或输入新的文件夹名称。
en.OccupiedPath=This folder already contains files. Choose an empty folder or enter a new folder name.
zhcn.LinkedPath=这个路径经过了文件夹链接。请选择本机上的实际文件夹，例如 %1。
en.LinkedPath=This path includes a folder link. Choose a local folder directly, such as %1.
zhcn.MoveDetail=原位置：%1%n新位置：%2%n%n新版安装成功后会清理原位置的程序文件，保留设置、登录凭据和活动日志。
en.MoveDetail=Current folder: %1%nNew folder: %2%n%nAfter installation, Setup will remove the old program files and keep your settings, saved credentials and activity logs.
zhcn.ChooseUpdateFolder=选择 Sidetto 的安装位置。以后的更新会沿用这个位置。
en.ChooseUpdateFolder=Choose where to install Sidetto. Future updates will use this folder.
zhcn.RepairTool=修复工具
en.RepairTool=Repair Tool
zhcn.RestoreFailed=尚有启动项未能恢复。请处理后重试。取消将停止卸载并保留恢复所需的文件。
en.RestoreFailed=Some startup entries could not be restored. Resolve the issue and retry. Cancel stops uninstallation and keeps the recovery files.
zhcn.RestoreReports=恢复报告：
en.RestoreReports=Recovery reports:
zhcn.MaintenanceFailed=Sidetto 未能完成卸载前的检查（退出码 %1）。请重试，或取消卸载。
en.MaintenanceFailed=Sidetto could not finish the pre-uninstall checks (exit code %1). Retry or cancel uninstallation.
zhcn.MaintenanceStartFailed=无法启动 Sidetto 执行卸载前的检查（Windows 错误 %1）。请重试，或取消卸载。
en.MaintenanceStartFailed=Windows could not start Sidetto for the pre-uninstall checks (Windows error %1). Retry or cancel uninstallation.
zhcn.UpgradeTitle=更新 {#ProductName}
en.UpgradeTitle=Update {#ProductName}
zhcn.RepairTitle=重新安装 {#ProductName}
en.RepairTitle=Reinstall {#ProductName}
zhcn.UpgradeDetail=已安装：%1%n更新至：%2
en.UpgradeDetail=Installed version: %1%nUpdate to: %2
zhcn.RepairDetail=此电脑已安装 {#ProductName} %1。本次将重新安装同一版本。
en.RepairDetail={#ProductName} %1 is already installed. Setup will reinstall the same version.
zhcn.KeepData=安装目录：%1%n%n保留已保存的登录凭据和活动日志。如需保留正在使用的子会话，请先在 {#ProductName} 中点「断开连接」，再关闭窗口。
en.KeepData=Installation folder: %1%n%nYour saved credentials and activity logs will be kept. To keep an active child session, disconnect in {#ProductName} before closing its window.
zhcn.UpgradeReady=准备更新 {#ProductName}
en.UpgradeReady=Ready to update {#ProductName}
zhcn.InstallingUpdate=正在安装 {#ProductName} 更新
en.InstallingUpdate=Installing the {#ProductName} update
zhcn.RepairReady=准备重新安装 {#ProductName}
en.RepairReady=Ready to reinstall {#ProductName}
zhcn.UpgradeAction=更新(&U)
en.UpgradeAction=&Update
zhcn.RepairAction=重新安装(&R)
en.RepairAction=&Reinstall
zhcn.UpgradeConfirm=点击「更新」将 {#ProductName} 从 %1 更新至 %2。
en.UpgradeConfirm=Click Update to update {#ProductName} from %1 to %2.
zhcn.RepairConfirm=点击「重新安装」将替换 {#ProductName} %1 的程序文件。
en.RepairConfirm=Click Reinstall to replace the program files for {#ProductName} %1.
zhcn.UpgradeDone={#ProductName} 已更新至 %1。
en.UpgradeDone={#ProductName} has been updated to %1.
zhcn.RepairDone={#ProductName} %1 已重新安装。
en.RepairDone={#ProductName} %1 has been reinstalled.
zhcn.Downgrade=已安装 %1，此安装包是 %2。为避免覆盖较新版本，安装已停止。
en.Downgrade=Installed: %1. This installer contains %2. Setup stopped to avoid replacing a newer version.
zhcn.UnknownVersion=无法比较现有版本 %1 与安装包版本 %2。未修改现有安装。
en.UnknownVersion=Cannot compare installed version %1 with package version %2. The existing installation was not changed.
zhcn.OtherDirectory=应用内更新和修复使用原目录：%1。要更换位置，请双击安装包。
en.OtherDirectory=In-app updates and repairs use the existing folder: %1. Open the installer directly to change locations.
zhcn.FileBusy=无法替换 %1。请先退出 {#ProductName} 再重试；需要保留子会话时，请先点「断开连接」。如果程序已退出，请检查安装目录的写入权限。
en.FileBusy=Cannot replace %1. Exit {#ProductName} and retry; disconnect first to keep your child session. If the app is closed, check write access to the installation folder.
zhcn.AfterMaintenance=已安装版本：%1。登录凭据和活动日志保持不变。
en.AfterMaintenance=Installed version: %1. Your saved credentials and activity logs are unchanged.

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}_is1';
  PackageVersion = '{#AppVersion}';
  ApprovalValue = 'SidettoParentApproval';
var
  InstalledVersion, InstalledDir, ParentApproval: String;
  IsRepair, ReplacingSideStage, LegacyShortcutName, Migrating: Boolean;
  PreviousHive: Cardinal;

{ 当前用户的两套启动项独立恢复；报告可能只有其中一份，写入失败时也可能没有报告。 }
function RestoreFailureMessage: String;
var
  Path, Reports: String;
begin
  Result := CustomMessage('RestoreFailed');
  Reports := '';
  Path := ExpandConstant('{localappdata}\Sidetto\StartupGate\restore-errors.txt');
  if FileExists(Path) then Reports := #13#10 + Path;
  Path := ExpandConstant('{localappdata}\Sidetto\IndependentStartupGate\restore-errors.txt');
  if FileExists(Path) then Reports := Reports + #13#10 + Path;
  if Reports <> '' then Result := Result + #13#10#13#10 + CustomMessage('RestoreReports') + Reports;
end;

{ 用户确认卸载后、移除文件前逐项恢复。静默卸载遇错直接停止；交互卸载可以重试。 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Args, Failure: String;
  Started: Boolean;
begin
  if CurUninstallStep <> usUninstall then exit;
  { 交互时在同一进程内保存用户确认的账户名单，并先恢复启动项。静默卸载永远不走删除入口。 }
  if UninstallSilent then Args := '--restore-startup-items --silent'
  else Args := '--prepare-uninstall';
  repeat
    Started := Exec(ExpandConstant('{app}\{#FilePrefix}.exe'), Args, ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
    if Started then begin
      if Code = 0 then exit;
      Log('Sidetto maintenance exit code: ' + IntToStr(Code));
      { 已取消、身份变化或部分删除时，客户端已说明详情。不能对新名单自动重试。 }
      if Code = 2 then Abort;
    end else Log('Sidetto maintenance could not start, Windows error: ' + IntToStr(Code));
    if UninstallSilent then Abort;
    if not Started then Failure := FmtMessage(CustomMessage('MaintenanceStartFailed'), [IntToStr(Code)])
    else if Code = 1 then Failure := RestoreFailureMessage
    else Failure := FmtMessage(CustomMessage('MaintenanceFailed'), [IntToStr(Code)]);
    if MsgBox(Failure, mbError, MB_RETRYCANCEL) <> IDRETRY then Abort;
  until False;
end;

{ 将发行版本拆为三段主版本、渠道顺序和渠道序号。正式版排在同一主版本的所有测试版之后。 }
function ReadVersion(Value: String; var Core: Int64; var Channel, Serial: Integer): Boolean;
var
  P: Integer;
  Suffix: String;
begin
  Result := False;
  P := Pos('-', Value);
  Channel := 3;
  Serial := 0;
  if P > 0 then begin
    Suffix := Copy(Value, P + 1, Length(Value));
    Delete(Value, P, Length(Value));
    P := Pos('.', Suffix);
    if P = 0 then exit;
    if Copy(Suffix, 1, P-1) = 'alpha' then Channel := 0
    else if Copy(Suffix, 1, P-1) = 'beta' then Channel := 1
    else if Copy(Suffix, 1, P-1) = 'rc' then Channel := 2
    else exit;
    Serial := StrToIntDef(Copy(Suffix, P+1, Length(Suffix)), -1);
    if Serial < 0 then exit;
  end;
  Result := StrToVersion(Value, Core);
end;

{ 过渡版和新版更新器都可以发起应用内更新。 }
function IsAppUpdate: Boolean;
begin
  Result := (ExpandConstant('{param:SIDETTOUPDATE|0}') = '1') or
            (ExpandConstant('{param:SIDESTAGEUPDATE|0}') = '1');
end;

{ 应用内已确认版本。首次迁移直接从目录页开始，保留旧位置和新位置的最终对照。 }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Migrating and IsAppUpdate and (PageID = wpWelcome);
end;

{ 旧版登记和向导选项可能只有末尾的反斜杠不同。 }
function ChangingDirectory: Boolean;
begin
  Result := (InstalledDir <> '') and
    (CompareText(RemoveBackslashUnlessRoot(InstalledDir), RemoveBackslashUnlessRoot(WizardDirValue)) <> 0);
end;

{ 优先读取全机安装，首次迁移只使用个人记录核对版本，分别处理首次安装、同版本重装和升级。 }
function InitializeSetup: Boolean;
var
  OldCore, NewCore: Int64;
  OldChannel, NewChannel, OldSerial, NewSerial, Order: Integer;
  Reason, PreviousIcon, PreviousName: String;
begin
  Result := True;
  PreviousHive := HKA;
  if not RegQueryStringValue(HKA, UninstallKey, 'InstallLocation', InstalledDir) or (InstalledDir = '') then begin
#ifndef IsolatedFixture
    Migrating := RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', InstalledDir) and (InstalledDir <> '');
    if Migrating then PreviousHive := HKCU;
#endif
  end;
  if InstalledDir = '' then begin
    { 应用内更新只允许覆盖现有安装，不能把已卸载的应用重新装回来。 }
    if IsAppUpdate then begin Result := False; exit; end;
    Log('Sidetto mode: install');
    exit;
  end;
  if not RegQueryStringValue(PreviousHive, UninstallKey, 'DisplayVersion', InstalledVersion) then InstalledVersion := '?';
  { v0.3.0 显示为 Sidetto，卸载记录的图标仍指向 SideStage.exe。 }
  if RegQueryStringValue(PreviousHive, UninstallKey, 'DisplayIcon', PreviousIcon) then
    ReplacingSideStage := CompareText(PreviousIcon, AddBackslash(InstalledDir) + 'SideStage.exe') = 0;
  if RegQueryStringValue(PreviousHive, UninstallKey, 'DisplayName', PreviousName) and
     (CompareText(PreviousName, 'SideStage ' + InstalledVersion) = 0) then
    LegacyShortcutName := True;
  Reason := '';
  if ReadVersion(InstalledVersion, OldCore, OldChannel, OldSerial) and
     ReadVersion(PackageVersion, NewCore, NewChannel, NewSerial) then begin
    Order := ComparePackedVersion(OldCore, NewCore);
    if Order = 0 then Order := OldChannel - NewChannel;
    if Order = 0 then Order := OldSerial - NewSerial;
    IsRepair := Order = 0;
    if Order > 0 then Reason := 'Downgrade';
  end else Reason := 'UnknownVersion';
  { 交接期间若其他安装程序已经换了版本，修复请求就此停止。 }
  if (ExpandConstant('{param:SIDETTOREPAIR|0}') = '1') and not IsRepair then begin
    Log('Sidetto repair: installed version changed');
    Result := False;
    exit;
  end;
  Result := Reason = '';
  if not Result then begin
    Log('Sidetto mode: blocked (' + Reason + ')');
    SuppressibleMsgBox(FmtMessage(CustomMessage(Reason), [InstalledVersion, PackageVersion]), mbError, MB_OK, IDOK);
  end else if IsRepair then Log('Sidetto mode: reinstall')
  else Log('Sidetto mode: update');
end;

{ 同一处选择更新或重装文案，确保窗口标题、确认按钮和完成页用词一致。 }
function ModeMessage(UpgradeKey, RepairKey: String): String;
begin
  if IsRepair then Result := CustomMessage(RepairKey) else Result := CustomMessage(UpgradeKey);
end;

{ 仅取消文件进度条自身的主题色，继续让 Inno 报告安装进度和处理辅助功能。 }
function SetWindowTheme(Wnd: HWND; AppName, Classes: String): Integer;
  external 'SetWindowTheme@uxtheme.dll stdcall';

{ COLORREF 按 BGR 排列；颜色对应应用内的 PaperFieldSurface.Brass 与 Hover。 }
procedure ApplyProgressColors;
var
  Gauge: HWND;
begin
  if HighContrastActive then exit;
  Gauge := WizardForm.ProgressGauge.Handle;
  { 显式传入指向零字符的字符串；空指针在此 API 中的含义是恢复系统主题。 }
  SetWindowTheme(Gauge, #0, #0);
  SendMessage(Gauge, $0409, 0, $003B5F7C); { PBM_SETBARCOLOR，黄铜 }
  SendMessage(Gauge, $2001, 0, $00C3DAE8); { PBM_SETBKCOLOR，浅纸色 }
end;

{ 直接复用原生向导的欢迎和确认页，不靠多一个弹窗来提示覆盖更新。 }
procedure CurPageChanged(CurPageID: Integer);
var
  Detail, Title: String;
begin
  if CurPageID = wpInstalling then ApplyProgressColors;
  if InstalledVersion = '' then exit;
  Title := ModeMessage('UpgradeTitle', 'RepairTitle');
  Detail := FmtMessage(ModeMessage('UpgradeDetail', 'RepairDetail'), [InstalledVersion, PackageVersion]);
  WizardForm.Caption := Title;
  case CurPageID of
    wpWelcome: begin
      WizardForm.WelcomeLabel1.Caption := Title;
      WizardForm.WelcomeLabel2.Caption := Detail + #13#10#13#10 +
        FmtMessage(CustomMessage('KeepData'), [RemoveBackslashUnlessRoot(WizardDirValue)]);
    end;
    wpSelectDir: if Migrating then
      WizardForm.PageDescriptionLabel.Caption := CustomMessage('ChooseUpdateFolder');
    wpReady: begin
      WizardForm.PageNameLabel.Caption := ModeMessage('UpgradeReady', 'RepairReady');
      WizardForm.PageDescriptionLabel.Caption := Title;
      WizardForm.ReadyLabel.Caption := FmtMessage(ModeMessage('UpgradeConfirm', 'RepairConfirm'), [InstalledVersion, PackageVersion]);
      if ChangingDirectory then
        WizardForm.ReadyMemo.Text := FmtMessage(CustomMessage('MoveDetail'), [RemoveBackslashUnlessRoot(InstalledDir),
          RemoveBackslashUnlessRoot(WizardDirValue)]) + #13#10#13#10 + WizardForm.ReadyMemo.Text;
      WizardForm.NextButton.Caption := ModeMessage('UpgradeAction', 'RepairAction');
    end;
    wpInstalling: begin
      if IsAppUpdate and not IsRepair then
        WizardForm.PageNameLabel.Caption := CustomMessage('InstallingUpdate')
      else WizardForm.PageNameLabel.Caption := Title;
      if IsRepair then WizardForm.PageDescriptionLabel.Caption := Detail
      else WizardForm.PageDescriptionLabel.Caption := FmtMessage('%1  →  %2', [InstalledVersion, PackageVersion]);
    end;
    wpFinished: begin
      WizardForm.FinishedHeadingLabel.Caption := FmtMessage(ModeMessage('UpgradeDone', 'RepairDone'), [PackageVersion]);
      if not WizardForm.YesRadio.Visible then
        WizardForm.FinishedLabel.Caption := FmtMessage(CustomMessage('AfterMaintenance'), [PackageVersion]);
    end;
  end;
end;

{ 以打开现有文件的模式探测是否可替换。代理刚退出时 Windows 仍可能短暂拒绝写入；
  最多等待三秒，期间只尝试打开文件。持续占用时将文件名交给向导提示用户。 }
function CheckReplaceable(Name: String): String;
var
  Stream: TFileStream;
  Attempt: Integer;
begin
  Result := '';
  if not FileExists(AddBackslash(InstalledDir) + Name) then exit;
  for Attempt := 0 to 12 do begin
    try
      Stream := TFileStream.Create(AddBackslash(InstalledDir) + Name, fmOpenReadWrite or fmShareDenyNone);
      Stream.Free;
      exit;
    except
      if Attempt < 12 then Sleep(250);
    end;
  end;
  Result := FmtMessage(CustomMessage('FileBusy'), [Name]);
end;

#ifndef IsolatedFixture
{ 仅在选目录这一步允许用户确认。静默安装和提交前的复核都不能代替用户作选择。 }
function ConfirmParent(const Destination, Reason: String): Boolean;
begin
  Result := False;
  if WizardSilent or (IsAppUpdate and not Migrating) then exit;
  Result := TaskDialogMsgBox(CustomMessage('ParentTitle'),
    FmtMessage(CustomMessage('ParentDetail'), [Destination, Reason, ExpandConstant('{autopf}\{#ProductName}')]),
    mbConfirmation, MB_YESNO, [CustomMessage('ChooseAgain'), CustomMessage('UseFolder')], 0) = IDNO;
end;

{ 摘要只来自目录检查程序。换目录、个人版迁移或安装目录消失时，不能复用原全机记录。 }
function ValidateDestination(Mode: String; var Pending: String): String;
var
  Code: Integer;
  Action, Guard, DefaultPath, Destination, Approval, Saved: String;
  Output: TExecOutput;
begin
  Pending := '';
  DefaultPath := ExpandConstant('{autopf}\{#ProductName}');
  Result := FmtMessage(CustomMessage('MachinePath'), [DefaultPath]);
  Destination := RemoveBackslashUnlessRoot(WizardDirValue);
  if (Pos('"', Destination) > 0) or (Length(Destination) < 4) then exit;
  Action := 'new';
  if (InstalledDir <> '') and not Migrating then begin
    if ChangingDirectory and IsAppUpdate then begin
      Result := FmtMessage(CustomMessage('OtherDirectory'), [InstalledDir]);
      exit;
    end;
    if not ChangingDirectory then Action := 'installed';
  end;
  if ChangingDirectory and ((Pos(Lowercase(AddBackslash(InstalledDir)), Lowercase(AddBackslash(Destination))) = 1) or
    (Pos(Lowercase(AddBackslash(Destination)), Lowercase(AddBackslash(InstalledDir))) = 1)) then begin
    Result := CustomMessage('OccupiedPath');
    exit;
  end;
  Guard := ExpandConstant('{tmp}\Sidetto.DirectoryGuard.exe');
  if not FileExists(Guard) then ExtractTemporaryFile('Sidetto.DirectoryGuard.exe');
  Approval := '-';
  if (Mode = 'prepare') and (ParentApproval <> '') then Approval := ParentApproval;
  if not ExecAndCaptureOutput(Guard, Mode + ' ' + Action + ' "' + Destination + '" ' + Approval,
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code, Output) or Output.Error then exit;
  if Code = 0 then begin
    if Mode = 'check' then ParentApproval := '';
    Result := '';
  end
  else if (Code = 3) or (Code = 7) then begin
    if (Mode <> 'check') or (GetArrayLength(Output.StdOut) <> 1) then exit;
    Pending := Output.StdOut[0];
    if Length(Pending) <> 64 then begin Pending := ''; exit; end;
    if (Action = 'installed') and DirExists(Destination) and
       RegQueryStringValue(HKA, UninstallKey, ApprovalValue, Saved) and (Saved = Pending) then
      ParentApproval := Saved;
    if ParentApproval = Pending then begin
      Pending := '';
      Result := '';
    end else if Code = 7 then Result := CustomMessage('ReplaceableParent')
    else Result := CustomMessage('ParentPath');
  end
  else if Code = 2 then Result := FmtMessage(CustomMessage('PersonalPath'), [DefaultPath])
  else if Code = 4 then Result := CustomMessage('OccupiedPath')
  else if Code = 5 then Result := FmtMessage(CustomMessage('LinkedPath'), [DefaultPath])
  else if Code = 6 then Result := FmtMessage(CustomMessage('CannotOpen'), [DefaultPath]);
end;

{ 提交时若权限已变化，用户可返回目录页重新确认。静默更新停在写入之前。 }
function VerifyDestination(Mode: String): String;
var
  Pending: String;
begin
  Result := ValidateDestination(Mode, Pending);
  if Pending <> '' then Result := Result + #13#10 + CustomMessage('RecheckParent');
end;

{ 选目录时就给出可更换的路径，静默更新在提交处复核。 }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  Reason, Pending: String;
begin
  Result := True;
  if CurPageID <> wpSelectDir then exit;
  Reason := ValidateDestination('check', Pending);
  Result := Reason = '';
  if Pending <> '' then begin
    Result := ConfirmParent(RemoveBackslashUnlessRoot(WizardDirValue), Reason);
    if Result then ParentApproval := Pending;
    exit;
  end;
  if not Result then SuppressibleMsgBox(Reason, mbError, MB_OK, IDOK);
end;
#endif

{ 写入前确认目录并检查主程序与会话代理；文件被占用时由用户退出或取消，不替用户结束窗口。 }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
#ifndef IsolatedFixture
  Result := VerifyDestination('check');
  if Result <> '' then exit;
  if (InstalledDir = '') or Migrating or (not ChangingDirectory and not DirExists(WizardDirValue)) then begin
    Result := VerifyDestination('prepare');
    exit;
  end;
#endif
  if InstalledDir = '' then exit;
  if ChangingDirectory and IsAppUpdate then
    Result := FmtMessage(CustomMessage('OtherDirectory'), [InstalledDir])
  else begin
    Result := CheckReplaceable('Sidetto.exe');
    if Result = '' then Result := CheckReplaceable('Sidetto.Assistant.exe');
    if Result = '' then Result := CheckReplaceable('Sidetto.SessionAgent.exe');
    if Result = '' then Result := CheckReplaceable('Sidetto.Updater.exe');
    if ReplacingSideStage then begin
      if Result = '' then Result := CheckReplaceable('SideStage.exe');
      if Result = '' then Result := CheckReplaceable('SideStage.SessionAgent.exe');
      if Result = '' then Result := CheckReplaceable('SideStage.Updater.exe');
    end;
    if (Result = '') and (InstalledVersion = '0.1.0-beta.1') then Result := CheckReplaceable('WinChildDesk.SessionAgent.exe');
#ifndef IsolatedFixture
    if (Result = '') and ChangingDirectory then Result := VerifyDestination('prepare');
#endif
  end;
end;

{ 读取 Windows 文件属性；不跟随用户在安装目录中放置的链接。 }
function GetFileAttributesW(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

{ 快捷方式可能被用户改过。仅清理仍指向本次旧安装且没有额外参数的入口。 }
procedure RetireShortcut(const Path, OldApp, Arguments: String);
var
  Shell, Link: Variant;
begin
  if not FileExists(Path) or ((GetFileAttributesW(Path) and $400) <> 0) then exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    if (CompareText(Link.TargetPath, OldApp) = 0) and (Link.Arguments = Arguments) then
      if not DeleteFile(Path) then Log('保留无法删除的旧快捷方式：' + Path);
  except
    Log('保留无法核对的旧快捷方式：' + Path);
  end;
end;

{ 文件版本只含数字，例如 0.3.0-beta.6 对应 0.3.0.0。 }
function MatchesPreviousBuild(const Path: String): Boolean;
var
  Version, Expected: String;
  P: Integer;
begin
  Result := False;
  if not FileExists(Path) or ((GetFileAttributesW(Path) and $400) <> 0) then exit;
  Expected := InstalledVersion;
  P := Pos('-', Expected);
  if P > 0 then Delete(Expected, P, Length(Expected));
  if GetVersionNumbersString(Path, Version) then Result := Version = Expected + '.0';
end;

procedure RetireSideStage(const Root: String);
var
  App, Agent, Updater: String;
begin
  if not ReplacingSideStage or ('{#FilePrefix}' <> 'Sidetto') then exit;
  App := AddBackslash(Root) + 'SideStage.exe';
  if not MatchesPreviousBuild(App) then exit;
  if LegacyShortcutName and FileExists(ExpandConstant('{autoprograms}\Sidetto.lnk')) then
    RetireShortcut(ExpandConstant('{autoprograms}\SideStage.lnk'), App, '');
  if LegacyShortcutName and FileExists(ExpandConstant('{autodesktop}\Sidetto.lnk')) then
    RetireShortcut(ExpandConstant('{autodesktop}\SideStage.lnk'), App, '');
  Agent := AddBackslash(Root) + 'SideStage.SessionAgent.exe';
  Updater := AddBackslash(Root) + 'SideStage.Updater.exe';
  if MatchesPreviousBuild(Agent) and not DeleteFile(Agent) then Log('保留无法删除的旧代理：' + Agent);
  if MatchesPreviousBuild(Updater) and not DeleteFile(Updater) then Log('保留无法删除的旧更新器：' + Updater);
  if not DeleteFile(App) then Log('保留无法删除的旧入口：' + App);
end;

{ 只处理安装目录及下一级目录，核对父目录、文件属性和摘要后才清理原版文件。 }
procedure RemoveLegacyFile(const Root, Row: String);
var
  Parts: TArrayOfString;
  Path, Parent, Hash: String;
  I: Integer;
begin
  Parts := StringSplit(Row, ['|'], stAll);
  if GetArrayLength(Parts) < 2 then exit;
  Path := AddBackslash(Root) + Parts[0];
  Parent := ExtractFileDir(Path);
  if (Parent <> Root) and (ExtractFileDir(Parent) <> Root) then exit;
  if ((GetFileAttributesW(Parent) and $400) <> 0) or not FileExists(Path) or
     ((GetFileAttributesW(Path) and $400) <> 0) then exit;
  try
    Hash := GetSHA256OfFile(Path);
    for I := 1 to GetArrayLength(Parts) - 1 do
      if CompareText(Hash, Parts[I]) = 0 then begin
        if DeleteFile(Path) then begin
          if Parent <> Root then RemoveDir(Parent);
        end else Log('保留无法删除的旧文件：' + Path);
        exit;
      end;
    Log('保留内容已变化的旧文件：' + Path);
  except
    Log('保留无法校验的旧文件：' + Path);
  end;
end;

{ 等新文件成功写入才退役旧运行时，失败或取消的升级不损坏原版。只处理已登记的原安装目录。 }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Root: String;
  Rows: TArrayOfString;
  I: Integer;
begin
  if CurStep <> ssPostInstall then exit;
#ifndef IsolatedFixture
  { 确认随全机安装登记保存。只有安装成功才更新，换到默认目录后不留旧确认。 }
  if ParentApproval = '' then RegDeleteValue(HKA, UninstallKey, ApprovalValue)
  else if not RegWriteStringValue(HKA, UninstallKey, ApprovalValue, ParentApproval) then
    Log('Sidetto: could not record installation folder confirmation');
#endif
  { 首次安装的语言随本次安装登记。用户已有偏好时仍以应用里的设置为准。 }
  if (InstalledDir = '') or Migrating then begin
    if not RegWriteStringValue(HKA, UninstallKey, 'SidettoInitialLanguage', ActiveLanguage) then
      Log('Sidetto: could not record setup language');
    if InstalledDir = '' then exit;
  end;
  { 只有应用内升级才需要脱离更新器的受限启动环境。新版主程序领取后立即删除标记。
    信号只给发起本次更新的账户；手动安装由完成页直接从正常桌面启动。 }
  if IsAppUpdate then begin
#ifndef IsolatedFixture
    if RegWriteStringValue(HKCU, 'Software\Sidetto\SetupRestart', 'InstallLocation', ExpandConstant('{app}')) then
      if not RegWriteDWordValue(HKCU, 'Software\Sidetto\SetupRestart', 'SidettoPendingDesktopRestart', 1) then
        Log('Sidetto: could not record pending desktop restart');
#else
    if not RegWriteDWordValue(HKCU, UninstallKey, 'SidettoPendingDesktopRestart', 1) then
      Log('Sidetto: could not record pending desktop restart');
#endif
  end;
  if Migrating then exit;
  Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if (CompareText(RemoveBackslashUnlessRoot(InstalledDir), Root) <> 0) or
     ((GetFileAttributesW(Root) and $400) <> 0) then exit;
#ifdef EnableRepair
  { 切换语言后沿用一个修复入口，只清理仍指向本次安装的旧语言快捷方式。 }
  if FileExists(ExpandConstant('{autoprograms}\{#ProductName} {cm:RepairTool}.lnk')) then begin
    if ActiveLanguage = 'en' then
      RetireShortcut(ExpandConstant('{autoprograms}\{#ProductName} 修复工具.lnk'), AddBackslash(Root) + '{#FilePrefix}.Updater.exe', '--repair')
    else
      RetireShortcut(ExpandConstant('{autoprograms}\{#ProductName} Repair Tool.lnk'), AddBackslash(Root) + '{#FilePrefix}.Updater.exe', '--repair');
  end;
#endif
  RetireSideStage(Root);
  { v0.3.0 及之前的原版许可证。早期 Sidetto 试装包也用过旧文件名。 }
  if ('{#FilePrefix}' = 'Sidetto') and FileExists(AddBackslash(Root) + 'Licenses\Sidetto-LICENSE.txt') then
    RemoveLegacyFile(Root, 'Licenses\SideStage-LICENSE.txt|84ea0f54f720885e4e0a6d2e45baca5a7d6e30aa26db12eabbeda4b3b48c3ea7');
  if Pos('|' + InstalledVersion + '|',
    '|0.1.0-beta.1|0.1.0-beta.2|0.1.0-beta.3|0.1.0-beta.4|0.1.0-beta.5|0.1.0-beta.6|') = 0 then exit;
  ExtractTemporaryFile('LegacyFlatFiles.sha256');
  if LoadStringsFromFile(ExpandConstant('{tmp}\LegacyFlatFiles.sha256'), Rows) then
    for I := 0 to GetArrayLength(Rows) - 1 do RemoveLegacyFile(Root, Rows[I]);
end;
