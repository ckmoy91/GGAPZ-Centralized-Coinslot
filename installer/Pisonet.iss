; GGAPZ Pisonet - one installer for the whole shop.
;
; One setup, one wizard. The operator picks what this PC is:
;   "Server + status board"  -> the shop server, its database, the TV board
;   "Client PC only"         -> just the kiosk agent, timer stub and watchdog
;
; Both choices share ONE installer identity, so a PC is upgraded rather than
; ending up with two Pisonet entries in "Add or remove programs".
;
; The files this setup lays down are the genuine 1.0.8 programs from the shop's
; own USB, except the ones named in Compile.ps1 as rebuilt (they are compiled
; from src\ before this script runs).

#define AppName        "Pisonet"
#define AppVersion     "1.0.14"
#define AppPublisher   "GGAPZ PC Zone"
; AppId braces are doubled: Inno reads a single "{" as the start of a constant.
#define AppId          "{{7E2A9C64-3B1D-4F8A-9E52-6C0D4A1B7F31}"
#define ServerGroup    "Pisonet"
#define ClientGroup    "GGAPZ Pisonet Client"
#define LegacyTimerId  "{{B1F6D2A4-9E3C-4A77-8C15-7F2D6E9A4B10}_is1"
#define Root           SourcePath + "..\"
#ifndef PayloadDir
#define PayloadDir     Root + "dist\payload"
#endif
#define Payload        PayloadDir + "\"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} {#AppVersion} setup
DefaultDirName=C:\Pisonet
DisableProgramGroupPage=yes
OutputDir={#Root}dist
OutputBaseFilename=PisonetSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; The server needs to import the database, add a firewall rule and reserve the
; URL, so the whole setup runs elevated. The client choice simply skips those.
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible

[Types]
Name: "server"; Description: "Shop server + status board (this PC runs the shop)"
Name: "client"; Description: "Client PC only (this PC is a customer PC)"
Name: "custom"; Description: "Let me choose"; Flags: iscustom

[Components]
Name: "server";   Description: "Server, database tools and admin page"; Types: server
Name: "board";    Description: "Status board for the TV";              Types: server
Name: "tools";    Description: "Database setup and helper scripts";    Types: server
Name: "client";   Description: "Kiosk agent (locks the PC)";           Types: client
Name: "bootstrap";Description: "Timer stub + watchdog";                Types: server client

[Tasks]
Name: "startserver";  Description: "Start the Pisonet server when Windows starts";                  Components: server;   Flags: unchecked
Name: "startboard";   Description: "Open the status board when Windows starts (the TV PC)";         Components: board;    Flags: unchecked
Name: "startagent";   Description: "Start the kiosk agent when Windows starts";                      Components: client;   Flags: checkedonce
Name: "installtimer"; Description: "Install the timer program on this PC";                          Components: bootstrap
Name: "firewall";     Description: "Allow client PCs through Windows Firewall (port 8080)";         Components: server;   Flags: checkedonce
Name: "desktopicon";  Description: "Create a desktop shortcut";                                     Flags: unchecked

[Dirs]
; The database settings live beside the server so a reinstall keeps them.
Name: "{app}"; Permissions: users-modify

[Files]
; ---- server PC ----
Source: "{#Payload}Pisonet.Server.exe";      DestDir: "{app}"; Components: server; Flags: ignoreversion
Source: "{#Payload}Start-Pisonet-Server.cmd"; DestDir: "{app}"; Components: server; Flags: ignoreversion
Source: "{#Payload}Leave-Open.cmd";           DestDir: "{app}"; Components: server; Flags: ignoreversion
Source: "{#Payload}admin.html";              DestDir: "{app}"; Components: server; Flags: ignoreversion
Source: "{#Payload}Pisonet.Server.vbs";      DestDir: "{app}"; Components: server; Flags: ignoreversion
Source: "{#Payload}logo.png";                DestDir: "{app}"; Components: server; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}schema.sql";              DestDir: "{app}"; Components: tools;  Flags: ignoreversion
Source: "{#Payload}setup-db.ps1";            DestDir: "{app}"; Components: tools;  Flags: ignoreversion
Source: "{#Root}db.config.example";          DestDir: "{app}"; Components: tools;  Flags: ignoreversion skipifsourcedoesntexist
; The setup needs a db.config to import the schema, and the shop needs one to
; start the server. Create it from the example the first time only, so an
; upgrade never overwrites real database settings.
Source: "{#Root}db.config.example";          DestDir: "{app}"; DestName: "db.config"; Components: tools; Flags: onlyifdoesntexist uninsneveruninstall

; ---- status board ----
Source: "{#Payload}Pisonet.StatusBoard.exe"; DestDir: "{app}"; Components: board; Flags: ignoreversion
Source: "{#Payload}logo.png";                DestDir: "{app}"; Components: board;  Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}pcicon.png";              DestDir: "{app}"; Components: board;  Flags: ignoreversion skipifsourcedoesntexist

; ---- client PC ----
Source: "{#Payload}Pisonet.Agent.exe";       DestDir: "{app}"; Components: client; Flags: ignoreversion
Source: "{#Payload}agentlogo.png";           DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}wallpaper.gif";           DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}wallpaper.jpg";           DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}warn1min.mp3";            DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}warn12sec.mp3";           DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}bgmusic.mp3";             DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Root}src\Agent\wallpaper.gif";    DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#Payload}Setup-KioskPC.ps1";       DestDir: "{app}"; Components: client; Flags: ignoreversion
Source: "{#Payload}VideoProbe.exe";          DestDir: "{app}"; Components: client; Flags: ignoreversion skipifsourcedoesntexist

; ---- both ----
Source: "{#Payload}Pisonet.TimerStub.exe";   DestDir: "{app}"; Components: bootstrap; Flags: ignoreversion
Source: "{#Payload}Pisonet.Watchdog.exe";    DestDir: "{app}"; Components: bootstrap; Flags: ignoreversion

[Icons]
Name: "{group}\Pisonet server";        Filename: "{app}\Start-Pisonet-Server.cmd"; Components: server
Name: "{group}\Status board";          Filename: "{app}\Pisonet.StatusBoard.exe"; Components: board
Name: "{group}\Timer Stub";            Filename: "{app}\Pisonet.TimerStub.exe"; Components: bootstrap
Name: "{group}\Uninstall Pisonet";     Filename: "{uninstallexe}"
Name: "{autodesktop}\Pisonet server";  Filename: "{app}\Start-Pisonet-Server.cmd"; Tasks: desktopicon; Components: server
Name: "{autodesktop}\Status board";    Filename: "{app}\Pisonet.StatusBoard.exe"; Tasks: desktopicon; Components: board
Name: "{autodesktop}\Pisonet";         Filename: "{app}\Pisonet.Agent.exe";   Tasks: desktopicon; Components: client

[Run]
; -NonInteractive matters: if anything in the script ever asks a question, the
; question goes unanswered instead of freezing the setup at "Preparing the
; database". A non-zero exit never blocks the install by itself; the log next to
; the server says what happened.
Filename: "powershell.exe"; Parameters: "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""{app}\setup-db.ps1"" -AppDir ""{app}"""; WorkingDir: "{app}"; StatusMsg: "Preparing the database (this can take a minute)..."; Flags: runhidden waituntilterminated; Components: tools
; The port reservation and firewall rule are done in [Code] instead, because an
; upgrade must not leave the previous reservation orphaned.
Filename: "{app}\Leave-Open.cmd"; Description: "Start the server now"; Flags: nowait postinstall skipifsilent; Components: server; Tasks: startserver
Filename: "{app}\Pisonet.StatusBoard.exe"; Description: "Open the status board now"; Flags: nowait postinstall skipifsilent; Components: board; Tasks: startboard
; One rule for the shop server. netsh removes the old one first so a reinstall
; cannot stack up duplicates.
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Pisonet Server"""; Flags: runhidden waituntilterminated; Components: server
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""Pisonet Server"" dir=in action=allow protocol=TCP localport=8080"; Flags: runhidden waituntilterminated; Components: server; Tasks: firewall

[Registry]
; Where the agent and the board look for the server. Both are machine-wide so an
; elevated install writes them for everybody who uses the PC. A server PC
; gets localhost; a client PC can be pointed at the server address with
; /SERVER=192.168.1.5 on the setup command line.
Root: HKLM; Subkey: "Software\Pisonet\Server"; ValueType: string; ValueName: "Url"; ValueData: "{code:GetServerUrl}"; Flags: uninsdeletekey; Components: server client
Root: HKLM; Subkey: "Software\Pisonet\StatusBoard"; ValueType: string; ValueName: "ServerUrl"; ValueData: "{code:GetServerUrl}"; Flags: uninsdeletevalue; Components: board
; The agent and board read the per-user key first and fall back to the
; machine-wide one above, so a fresh install needs no per-user seeding.

[UninstallDelete]
; The database import log and the server's own error log are written after the
; install, so the setup does not track them. Remove them so an uninstall leaves
; the folder exactly as empty as it found it.
Type: files; Name: "{app}\db-setup.log"
Type: files; Name: "{app}\server-error.log"

[UninstallRun]
; No "Pisonet.Watchdog.exe /stop" here on purpose. When no watchdog is running
; (a server-only install, or a PC that never started one) the stop request ends
; up on a window that is shown and waits for an answer that nobody ever gives,
; so the uninstaller sits on a hidden dialog forever. The uninstaller kills the
; watchdog by itself through the Restart Manager, so the call is not needed.
; The watchdog line is also commented out, not deleted, so this note stays next
; to its place in the file.
; Filename: "{app}\Pisonet.Watchdog.exe"; Parameters: "/stop"; ...
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Pisonet Server"""; Flags: runhidden skipifdoesntexist; RunOnceId: "RemoveFirewallRule"
Filename: "netsh.exe"; Parameters: "http delete urlacl url=http://+:8080/"; Flags: runhidden skipifdoesntexist; RunOnceId: "RemoveUrlAcl"

[Code]
// A client PC installed with the old timer-only setup appears twice in "Add or
// remove programs" once this merged setup takes over. Remove that older entry
// quietly so the shop sees exactly one Pisonet.
procedure RemoveLegacyTimerEntry();
var
  Uninst: String;
  ResultCode: Integer;
begin
  if not RegQueryStringValue(HKLM,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#LegacyTimerId}',
       'QuietUninstallString', Uninst) then
    Uninst := '';

  if Uninst = '' then
  begin
    if IsWin64 and not RegQueryStringValue(HKLM64,
         'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#LegacyTimerId}',
         'QuietUninstallString', Uninst) then
      exit;
  end;

  Uninst := RemoveQuotes(Uninst);
  if Uninst = '' then exit;
  Exec(Uninst, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
end;

// A shop server is the PC that runs the server or the TV board.
function IsServerInstall(): Boolean;
begin
  Result := WizardIsComponentSelected('server') or WizardIsComponentSelected('board');
end;

// How the server answers: "http://+:8080/" means every address of the PC, which
// is what a shop needs. A one-PC shop can also pin it with /HOST=<address>.
function ServerHost(): String;
var
  I: Integer;
begin
  Result := '';
  for I := 1 to ParamCount do
    if CompareText(Copy(ParamStr(I), 1, 6), '/HOST=') = 0 then
      Result := Copy(ParamStr(I), 7, 999);
end;

function BuildUrl(): String;
var
  H: String;
begin
  H := Trim(ServerHost());
  if (H = '') or (H = '+') or (H = '*') then
    Result := 'http://+:8080/'
  else
    Result := 'http://' + H + ':8080/';
end;

// Optional /SERVER=<address>: points this client PC at the shop server.
function ServerAddressForClients(): String;
var
  I: Integer;
begin
  Result := '';
  for I := 1 to ParamCount do
    if CompareText(Copy(ParamStr(I), 1, 8), '/SERVER=') = 0 then
      Result := Trim(Copy(ParamStr(I), 9, 999));
end;

function GetServerUrl(Param: String): String;
var
  S: String;
begin
  S := ServerAddressForClients();
  if IsServerInstall() or (S = '') then
    Result := 'http://localhost:8080'
  else
    Result := 'http://' + S + ':8080';
end;
// Reserve the port for this PC. "http://+:8080/" is how the server is
// configured and covers every address, so it fits whatever IP the shop gets.
// An upgrade replaces the previous reservation with this one.
procedure ReservePort();
var
  Old, Url, Cmd: String;
  ResultCode: Integer;
begin
  if not IsServerInstall() then exit;

  Url := BuildUrl();
  // netsh rejects the raw SID form (*S-1-1-0) with "Create SDDL failed,
  // Error 1332" on this Windows build; the built-in Everyone name works.
  // Delete stale reservations first so a reinstall can never fail with
  // "already exists" (183/1) and leave the server unable to bind.
  ResultCode := -1;
  Exec('netsh.exe', 'http delete urlacl url=' + Url, '', SW_HIDE,
       ewWaitUntilTerminated, ResultCode);
  if RegQueryStringValue(HKLM, 'Software\Pisonet\Server', 'UrlAcl', Old) and
     (Old <> '') and (CompareText(Old, Url) <> 0) then
    Exec('netsh.exe', 'http delete urlacl url=' + Old, '', SW_HIDE,
         ewWaitUntilTerminated, ResultCode);

  Cmd := 'netsh http add urlacl url=' + Url + ' user=Everyone';
  ResultCode := -1;
  // (the add below runs elevated because the setup itself is elevated)
  if Exec('netsh.exe', 'http add urlacl url=' + Url + ' user=Everyone', '', SW_HIDE,
          ewWaitUntilTerminated, ResultCode) and
     ((ResultCode = 0) or (ResultCode = 183)) then
  begin
    RegWriteStringValue(HKLM, 'Software\Pisonet\Server', 'UrlAcl', Url);
  end
  else
  begin
    SaveStringToFile(ExpandConstant('{app}\server-error.log'),
      'The setup could not reserve port 8080 (netsh exit code ' + IntToStr(ResultCode) + ').' + #13#10 +
      'Run this once in a Command Prompt started with "Run as administrator":' + #13#10#13#10 +
      '  ' + Cmd + #13#10, False);
    MsgBox('The setup could not reserve port 8080 automatically (netsh exit code ' +
           IntToStr(ResultCode) + ').' + #13#10#13#10 +
           'Run this once in a Command Prompt started with "Run as administrator", ' +
           'then start the server:' + #13#10#13#10 + Cmd + #13#10#13#10 +
           'The same line is in server-error.log in the Pisonet folder.',
           mbError, MB_OK);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RemoveLegacyTimerEntry();
    ReservePort();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Url: String;
  Code: Integer;
begin
  if CurUninstallStep <> usUninstall then exit;
  Url := '';
  if not RegQueryStringValue(HKLM, 'Software\Pisonet\Server', 'UrlAcl', Url) then exit;
  if Url = '' then exit;
  Exec('cmd.exe', '/c netsh http delete urlacl url=' + Url, '', SW_HIDE,
       ewWaitUntilTerminated, Code);
end;
