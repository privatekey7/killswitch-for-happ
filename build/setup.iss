; Kill Switch for Happ installer, Inno Setup 6. build/package.ps1 compiles it:
;   ISCC /DAppVersion=1.2.3 /DAppFiles=<publish folder> /DOutputDir=<folder> build\setup.iss
;
; Setup copies the programs (.NET inside, nothing else to install), writes the tray's Run value,
; the Start menu entry and the uninstaller; configure.ps1, run hidden, registers the SYSTEM task and
; turns the kill switch on. The uninstaller first removes the filters: if that fails it stops, so
; nobody is left with no internet and no program to bring it back.
;
; Owner's leak report defaults: Setup.exe /ExpectedIp=203.0.113.20 /UdpBlocked=1

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#ifndef AppFiles
  #error Pass /DAppFiles=<folder with ks.exe, KillSwitchTray.exe and the scripts>
#endif
#ifndef OutputDir
  #define OutputDir "..\.tmp\release"
#endif
; File version wants numbers only: 1.2.3-beta.1 -> 1.2.3
#define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion + "-") - 1)

[Setup]
AppId={{1E6C42F0-490C-40B0-9B64-7E35A1962FB1}
AppName=Kill Switch for Happ
AppVersion={#AppVersion}
AppVerName=Kill Switch for Happ {#AppVersion}
AppPublisher=privatekey7
AppPublisherURL=https://github.com/privatekey7/killswitch-for-happ
AppSupportURL=https://github.com/privatekey7/killswitch-for-happ/issues
VersionInfoVersion={#NumericVersion}
VersionInfoProductName=Kill Switch for Happ
; Fixed folder: the SYSTEM task runs ks.exe from here, and the programs and scripts expect it.
DefaultDirName={autopf}\HappKillSwitch
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\killswitch\KillSwitchTray.exe
UninstallDisplayName=Kill Switch for Happ
OutputDir={#OutputDir}
OutputBaseFilename=KillSwitchForHapp-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
; The tray and the task are stopped in PrepareToInstall: no Restart Manager dialog.
CloseApplications=no
RestartApplications=no
SetupLogging=yes
; Only the uninstaller touches a per-user area (the tray log); under another admin account it misses harmlessly.
UsedUserAreasWarning=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.AutostartGroup=Значок щита у часов показывает, работает ли защита. Сама защита включается при каждом старте Windows в любом случае.
ru.AutostartTask=Запускать значок вместе с Windows
ru.RunetGroup=Дополнительно
ru.RunetTask=«Окно в Рунет»: отдельное окно браузера с вашим домашним IP для банков, госуслуг и магазинов
ru.RunetName=Окно в Рунет
ru.RemoveProfile=Удалить также закладки и входы на сайты из «Окна в Рунет»?%n%nЕсли поставите программу снова, без них придётся входить заново.
ru.StartTray=Показать значок у часов
ru.NoHapp=Happ не найден.%n%nKill Switch for Happ работает вместе с Happ: сначала установите Happ, затем запустите эту установку снова.
ru.NoTunnel=Happ сейчас не подключён в режиме TUN.%n%nЗащита включится сразу после установки, и интернета не будет, пока Happ не подключится.%n%nПродолжить установку?
ru.TurningOn=Включаю защиту и проверяю туннель...
ru.DoneOn=Защита включена: интернет идёт только через Happ. Если Happ отключится, интернет пропадёт, а не пойдёт мимо VPN.%n%nЗначок щита у часов показывает, всё ли в порядке.
ru.DoneWaiting=Защита включена, но Happ пока не подключён, поэтому интернета нет. Подключите Happ в режиме TUN, и интернет появится.%n%nЗначок щита у часов показывает, всё ли в порядке.
ru.DoneProblem=Программа установлена, но самопроверка нашла проблему. Подробности в журнале: правый клик по щиту у часов, «Открыть журнал».
ru.DoneFailed=Программа установлена, но защиту включить не удалось. Подробности в файле %1.%n%nЗапустите установку ещё раз.
ru.RemoveFailed=Не удалось выключить защиту (код %1).%n%nУдаление отменено: иначе компьютер остался бы без интернета и без программы, которая его возвращает. Перезагрузите компьютер и попробуйте ещё раз.
en.AutostartGroup=The shield icon near the clock shows whether the protection works. The protection itself turns on at every Windows start either way.
en.AutostartTask=Start the icon with Windows
en.RunetGroup=Optional
en.RunetTask=Runet window: a separate browser window with your home IP, for Russian banks, government services and shops
en.RunetName=Runet window
en.RemoveProfile=Also delete the bookmarks and sign-ins of the Runet window?%n%nIf you install the program again, you will have to sign in again without them.
en.StartTray=Show the icon near the clock
en.NoHapp=Happ was not found.%n%nKill Switch for Happ works together with Happ: install Happ first, then run this setup again.
en.NoTunnel=Happ is not connected in TUN mode right now.%n%nThe protection turns on right after setup, and there will be no internet until Happ connects.%n%nContinue?
en.TurningOn=Turning the protection on and checking the tunnel...
en.DoneOn=The protection is on: the internet goes only through Happ. If Happ disconnects, the internet stops instead of going around the VPN.%n%nThe shield icon near the clock shows whether everything is fine.
en.DoneWaiting=The protection is on, but Happ is not connected yet, so there is no internet. Connect Happ in TUN mode and the internet comes back.%n%nThe shield icon near the clock shows whether everything is fine.
en.DoneProblem=Installed, but the self-test found a problem. See the log: right-click the shield near the clock, "Open log".
en.DoneFailed=Installed, but the protection could not be turned on. Details are in %1.%n%nRun setup again.
en.RemoveFailed=Could not turn the protection off (code %1).%n%nUninstall cancelled: otherwise this PC would be left with no internet and no program to bring it back. Restart the PC and try again.

[Tasks]
Name: autostart; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:AutostartGroup}"
Name: runet; Description: "{cm:RunetTask}"; GroupDescription: "{cm:RunetGroup}"; Flags: unchecked

[Files]
Source: "{#AppFiles}\*"; DestDir: "{app}\killswitch"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; HKLM: a user cannot point it at another program. Same name and value as lib\KillSwitchTask.psm1.
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Kill Switch for Happ tray"; ValueData: """{app}\killswitch\KillSwitchTray.exe"""; Tasks: autostart; Flags: uninsdeletevalue
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Kill Switch for Happ tray"; Tasks: not autostart; Flags: deletevalue

[InstallDelete]
Type: files; Name: "{autoprograms}\{cm:RunetName}.lnk"; Tasks: not runet

[Icons]
Name: "{autoprograms}\Kill Switch for Happ"; Filename: "{app}\killswitch\KillSwitchTray.exe"
; Same as RunetWindow.Argument.
Name: "{autoprograms}\{cm:RunetName}"; Filename: "{app}\killswitch\KillSwitchTray.exe"; Parameters: "--runet-window"; Tasks: runet

[Run]
; Setup runs elevated: the tray starts with the signed-in user's normal rights.
Filename: "{app}\killswitch\KillSwitchTray.exe"; Description: "{cm:StartTray}"; Flags: nowait postinstall runasoriginaluser

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Kill Switch for Happ"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Kill Switch for Happ Runet proxy"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteRunetTask"

[UninstallDelete]
Type: files; Name: "{app}\killswitch\check-exit.settings.psd1"
Type: filesandordirs; Name: "{commonappdata}\HappKillSwitch"
; The tray log of the user who uninstalls; other accounts keep theirs (a few KB).
Type: files; Name: "{localappdata}\HappKillSwitch\tray.log*"
Type: files; Name: "{localappdata}\HappKillSwitch\tray.json*"
Type: filesandordirs; Name: "{localappdata}\HappKillSwitch\update"
Type: dirifempty; Name: "{localappdata}\HappKillSwitch"
Type: filesandordirs; Name: "{app}\runet"

[Code]
const
  TaskName = 'Kill Switch for Happ';
  RunetTaskName = 'Kill Switch for Happ Runet proxy';
  { IF_TYPE_PROP_VIRTUAL: the Wintun adapter Happ creates in TUN mode (KillSwitchPolicy.TunInterfaceType). }
  TunInterfaceType = 53;
  StillWaiting = 3;

var
  ConfigureResult: Integer;

function HappInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\HappService') or
    DirExists(ExpandConstant('{commonpf64}\FlyFrogLLC\Happ'));
end;

function HappTunnelUp: Boolean;
var
  Locator, Service, Adapters: Variant;
begin
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\StandardCimv2');
    Adapters := Service.ExecQuery(Format('SELECT Name FROM MSFT_NetAdapter WHERE InterfaceType = %d AND InterfaceOperationalStatus = 1', [TunInterfaceType]));
    Result := Adapters.Count > 0;
  except
    Result := False;
  end;
end;

function RunHidden(const FileName, Params: String): Integer;
begin
  if not Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

procedure StopKillSwitchPrograms;
begin
  RunHidden(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "' + TaskName + '"');
  RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/F /IM KillSwitchTray.exe');
  { The proxy runs all the time from the same folder: give Windows a moment to let its files go. }
  if RunHidden(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "' + RunetTaskName + '"') = 0 then
    Sleep(2000);
end;

function SetupErrorFile: String;
begin
  Result := ExpandConstant('{%TEMP}\HappKillSwitch-setup.log');
end;

function InitializeSetup: Boolean;
begin
  ConfigureResult := -1;
  Result := HappInstalled;
  if not Result then
    SuppressibleMsgBox(CustomMessage('NoHapp'), mbCriticalError, MB_OK, IDOK);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and not HappTunnelUp then
    Result := SuppressibleMsgBox(CustomMessage('NoTunnel'), mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopKillSwitchPrograms;
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Params, Ip: String;
begin
  if CurStep <> ssPostInstall then
    Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('TurningOn');
  Params := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\killswitch\configure.ps1') +
    '" -ErrorFile "' + SetupErrorFile + '"';
  Ip := ExpandConstant('{param:ExpectedIp|}');
  if Ip <> '' then
    Params := Params + ' -ExpectedIp "' + Ip + '"';
  if ExpandConstant('{param:UdpBlocked|0}') = '1' then
    Params := Params + ' -UdpBlocked';
  if WizardIsTaskSelected('runet') then
    Params := Params + ' -Runet';
  ConfigureResult := RunHidden(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params);
  Log(Format('configure.ps1 exit code: %d', [ConfigureResult]));
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Text: String;
begin
  if CurPageID <> wpFinished then
    Exit;
  case ConfigureResult of
    0: Text := CustomMessage('DoneOn');
    1, StillWaiting: Text := CustomMessage('DoneWaiting');
    2: Text := CustomMessage('DoneProblem');
  else
    Text := FmtMessage(CustomMessage('DoneFailed'), [SetupErrorFile]);
  end;
  WizardForm.FinishedLabel.Caption := Text;
  WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel);
  WizardForm.RunList.Top := WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height + ScaleY(12);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Ks, Profile: String;
  Code: Integer;
begin
  { At the very end: the profile holds the user's sign-ins, so it goes only on a clear yes. }
  Profile := ExpandConstant('{localappdata}\HappKillSwitch\runet-browser');
  if (CurUninstallStep = usPostUninstall) and DirExists(Profile) then
  begin
    if SuppressibleMsgBox(CustomMessage('RemoveProfile'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    begin
      DelTree(Profile, True, True, True);
      RemoveDir(ExtractFileDir(Profile));
    end;
  end;
  { After the "are you sure" question, before anything is deleted. }
  if CurUninstallStep <> usUninstall then
    Exit;
  StopKillSwitchPrograms;
  Ks := ExpandConstant('{app}\killswitch\ks.exe');
  if not FileExists(Ks) then
    Exit;
  Code := RunHidden(Ks, 'remove');
  if Code <> 0 then
  begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('RemoveFailed'), [IntToStr(Code)]), mbCriticalError, MB_OK, IDOK);
    { Stops the uninstaller here: the files, the task and the uninstall entry stay. }
    Abort;
  end;
end;
