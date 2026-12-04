; Installer für iperf3 GUI (Inno Setup 6)
; Bauen: ..\build.ps1  (oder ISCC.exe Iperf3Gui.iss nach dotnet publish)
; iperf3 wird nach {app}\iperf3 mitinstalliert (von build.ps1 nach payload\iperf3 geladen, SHA-256 geprüft).
; Updates lädt die App ohne Adminrechte nach %LOCALAPPDATA%\Iperf3Gui\iperf3 und nimmt die neuere Kopie.
; Ohne iperf3 bauen: build.ps1 -NoIperf (dann lädt die App es beim ersten Start).

#define MyAppName "iperf3 GUI"
#define MyAppExe "Iperf3Gui.exe"
#define MyAppVersion GetStringFileInfo("..\publish\Iperf3Gui.exe", "ProductVersion")
#define DotNetUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"
#define FirewallRule "iperf3 (iperf3 GUI)"

[Setup]
AppId={{5D2B8F43-7A1C-4E96-B3D0-9C6A41E2F7B8}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
#ifdef IperfVersion
AppVerName={#MyAppName} {#MyAppVersion} (mit iperf3 {#IperfVersion})
#else
AppVerName={#MyAppName} {#MyAppVersion}
#endif
AppPublisher={#MyAppName}
DefaultDirName={autopf}\iperf3 GUI
DefaultGroupName=iperf3 GUI
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=Iperf3Gui-Setup-{#MyAppVersion}
SetupIconFile=..\Iperf3Gui\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "Desktop-Verknüpfung erstellen"; GroupDescription: "Verknüpfungen:"

[Files]
Source: "..\publish\{#MyAppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; DestName: "Anleitung.txt"; Flags: ignoreversion
#ifndef NoIperf
Source: "payload\iperf3\*"; DestDir: "{app}\iperf3"; Flags: ignoreversion recursesubdirs
#endif

[InstallDelete]
; Alte mitgelieferte iperf3-Version vollständig ersetzen (keine Reste anderer Versionen)
Type: filesandordirs; Name: "{app}\iperf3"

[Icons]
Name: "{autoprograms}\iperf3 GUI"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\iperf3 GUI"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\dotnet-desktop-runtime.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installiere .NET 10 Desktop Runtime ..."; Check: ShouldInstallDotNet; Flags: waituntilterminated
Filename: "{app}\{#MyAppExe}"; Description: "iperf3 GUI jetzt starten"; Flags: postinstall nowait skipifsilent runascurrentuser

[UninstallRun]
; Firewall-Regel entfernen, die die App für den Server-Modus anlegen kann
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#FirewallRule}"""; Flags: runhidden; RunOnceId: "DelFirewallRule"

[Code]
var
  DownloadPage: TDownloadWizardPage;
  NeedDotNet: Boolean;

function IsDotNetInstalled: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function SetEnvironmentVariable(Name, Value: String): BOOL;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function VerifyAuthenticode(const FilePath, ExpectedSigner: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if not FileExists(FilePath) then Exit;
  SetEnvironmentVariable('IG_VERIFY_FILE', FilePath);
  SetEnvironmentVariable('IG_VERIFY_SIGNER', ExpectedSigner);
  try
    Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$s = Get-AuthenticodeSignature -LiteralPath $env:IG_VERIFY_FILE; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate -and (($s.SignerCertificate.Subject -split '',\s*'') -ccontains (''O='' + $env:IG_VERIFY_SIGNER))) { exit 0 } else { exit 1 }"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  finally
    SetEnvironmentVariable('IG_VERIFY_FILE', '');
    SetEnvironmentVariable('IG_VERIFY_SIGNER', '');
  end;
  if not Result then Log('Signaturprüfung fehlgeschlagen für ' + FilePath + ' (erwartet: ' + ExpectedSigner + ')');
end;

function ShouldInstallDotNet: Boolean;
begin
  Result := NeedDotNet and VerifyAuthenticode(ExpandConstant('{tmp}\dotnet-desktop-runtime.exe'), 'Microsoft Corporation');
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

function InitializeSetup: Boolean;
begin
  NeedDotNet := not IsDotNetInstalled;
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), 'Fehlende Komponenten werden heruntergeladen ...', @OnDownloadProgress);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo;
  if MemoTasksInfo <> '' then Result := Result + NewLine + NewLine + MemoTasksInfo;
  if NeedDotNet then
    Result := Result + NewLine + NewLine + 'Wird zusätzlich heruntergeladen und installiert:' + NewLine + Space + '.NET 10 Desktop Runtime (Microsoft)';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID <> wpReady) or not NeedDotNet then Exit;

  DownloadPage.Clear;
  DownloadPage.Add('{#DotNetUrl}', 'dotnet-desktop-runtime.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      if not VerifyAuthenticode(ExpandConstant('{tmp}\dotnet-desktop-runtime.exe'), 'Microsoft Corporation') then
      begin
        DeleteFile(ExpandConstant('{tmp}\dotnet-desktop-runtime.exe'));
        RaiseException('Die digitale Signatur der .NET 10 Desktop Runtime ist ungültig.');
      end;
    except
      if DownloadPage.AbortedByUser then
        Result := False
      else if SuppressibleMsgBox('Download fehlgeschlagen: ' + GetExceptionMessage + #13#10#13#10 +
          'Ohne .NET 10 Desktop Runtime fortfahren? Du kannst sie später selbst installieren.',
          mbError, MB_YESNO, IDNO) = IDYES then
        NeedDotNet := False
      else
        Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  DataDir := ExpandConstant('{localappdata}\Iperf3Gui');
  if DirExists(DataDir) and not UninstallSilent then
    if MsgBox('Heruntergeladenes iperf3, Einstellungen und Testverlauf ebenfalls löschen?' + #13#10#13#10 +
              '(' + DataDir + ')', mbConfirmation, MB_YESNO) = IDYES then
      DelTree(DataDir, True, True, True);
end;
