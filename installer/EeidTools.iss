#ifndef Version
  #error Pass Version and Payload using installer/Compile.ps1
#endif
#define Product "Tools for Entra External ID"
#define Vendor "Patience0 LLC"
#define Binary "EeidTools.exe"
#define RelativeRoot "\Patience0\EeidTools"
#define Root "{autopf}" + RelativeRoot
#define AppKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\Patience0.EeidTools_is1"
#ifdef TestRoot
  #undef Root
  #define Root TestRoot
#endif

[Setup]
#ifdef TestRoot
AppId=EeidToolsIsolatedTest
CreateUninstallRegKey=no
#else
AppId=Patience0.EeidTools
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousPrivileges=yes
AppMutex=Patience0.EeidTools.Running
#endif
AppName={#Product}
AppVersion={#Version}
VersionInfoVersion={#Version}.0
VersionInfoCompany={#Vendor}
AppPublisher={#Vendor}
AppPublisherURL=https://github.com/patience0io/eeid-tools
AppUpdatesURL=https://github.com/patience0io/eeid-tools/releases
DefaultDirName={#Root}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=..\src\App.ico
UninstallDisplayIcon={app}\{#Version}\{#Binary}
UninstallFilesDir={app}
CloseApplications=no
WizardStyle=modern
DisableWelcomePage=no
Compression=lzma2/fast
SolidCompression=yes
OutputBaseFilename=EeidTools-{#Version}-Setup
#ifdef SignDir
SignedUninstaller=yes
SignedUninstallerDir={#SignDir}
#endif

[Messages]
WelcomeLabel1=Install {#Product} {#Version}
WelcomeLabel2=Setup includes the .NET 10 desktop runtime. PowerShell tasks need PowerShell 7.4 or later.%n%nFinish any running PowerShell tasks and close EEID Tools before upgrading. Your tenant profiles and saved work stay in your Windows profile.%n%nSetup does not connect to a tenant or change any settings in Entra.

[Tasks]
#ifndef TestRoot
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
#endif
Name: "retain"; Description: "Keep the previous version for rollback"; Check: CanRetain
; The app reads this from versions.ini. Later it can be changed on its About page.
Name: "updates"; Description: "Let me know when a newer version is available (asks GitHub once a day)"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}\{#Version}"; Flags: ignoreversion recursesubdirs
Source: "{#FileList}"; DestDir: "{app}\{#Version}"; DestName: "installed.files"; Flags: ignoreversion

#ifndef TestRoot
[Icons]
Name: "{autoprograms}\{#Product}"; Filename: "{app}\{#Version}\{#Binary}"; WorkingDir: "{app}\{#Version}"
Name: "{autodesktop}\{#Product}"; Filename: "{app}\{#Version}\{#Binary}"; WorkingDir: "{app}\{#Version}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Version}\{#Binary}"; Description: "Open {#Product}"; Flags: postinstall skipifsilent nowait runasoriginaluser
#endif

[UninstallDelete]
Type: files; Name: "{app}\versions.ini"

[Code]
var
  Current, Previous: String;
  Repair: Boolean;

#define KernelLibrary "kernel32.dll"
function GetAttributes(Path: String): LongWord;
  external 'GetFileAttributesW@{#KernelLibrary} stdcall';

function Regular(Path: String): Boolean;
begin
  Result := (GetAttributes(Path) and $400) = 0;
end;

function VersionNumber(Value: String): Int64;
var
  Number: Int64;
begin
  Result := -1;
  if (Length(Value) > 0) and (Value[1] >= '0') and (Value[1] <= '9') and
     (Pos('..', Value) = 0) and (Value[Length(Value)] <> '.') and
     (Length(Value) <= 17) and StrToVersion(Value, Number) then
    Result := Number;
end;

function CanRetain: Boolean;
begin
  Result := (Current <> '') and
    ((VersionNumber(Current) < VersionNumber('{#Version}')) or (Repair and (Previous <> '')));
end;

// Resolve both scopes before showing maintenance. Never use a path from the
// other scope as a destination or as a command, even when already elevated.
function ScopeProblem: String;
var
  MachineMode, Elevated, UserCopy, MachineCopy: Boolean;
begin
  Result := '';
#ifdef TestRoot
  MachineMode := ExpandConstant('{param:TestScope|}') = 'Machine';
  Elevated := MachineMode or (ExpandConstant('{param:TestScope|}') = 'ElevatedUser');
  UserCopy := FileExists('{#Root}\versions.ini');
  MachineCopy := FileExists('{#Root}\machine.ini');
#else
  MachineMode := IsAdminInstallMode;
  Elevated := IsAdmin;
  UserCopy := RegKeyExists(HKCU64, '{#AppKey}') or
    FileExists(ExpandConstant('{userpf}{#RelativeRoot}\versions.ini'));
  MachineCopy := RegKeyExists(HKLM64, '{#AppKey}') or
    FileExists(ExpandConstant('{commonpf64}{#RelativeRoot}\versions.ini'));
#endif
  if UserCopy and ((MachineMode and not MachineCopy) or (not MachineMode and Elevated)) then
    Result := 'EEID Tools is already installed for the current user. Close Setup and open it normally, without Run as administrator, to manage that copy. To switch to all users, uninstall the current-user copy first. Your saved work stays in place.'
  else if MachineCopy and not MachineMode and not UserCopy then
    Result := 'EEID Tools is already installed for all users. Open Setup without /CURRENTUSER to manage that copy. To switch scope, uninstall the all-users copy first.'
  else if Elevated and not MachineMode then
    Result := 'Open Setup without Run as administrator to install for the current user. For a shared installation, select all users.';
end;

function ReadVersions(var Active, Older: String): String;
var
  Base, State, Registered: String;
begin
  Result := ScopeProblem;
  if Result <> '' then exit;
  Base := ExpandConstant('{#Root}');
  State := Base + '\versions.ini';
  Active := '';
  Older := '';
  Registered := '';
#ifndef TestRoot
  RegQueryStringValue(HKA, '{#AppKey}', 'DisplayVersion', Registered);
#endif
  if (DirExists(Base) and not Regular(Base)) or
     (DirExists(Base + '\{#Version}') and not Regular(Base + '\{#Version}')) or
     (FileExists(State) and not Regular(State)) then begin
    Result := 'Use the default installation directory without links.';
    exit;
  end;
  if FileExists(State) then begin
    Active := GetIniString('Versions', 'Current', '', State);
    Older := GetIniString('Versions', 'Previous', '', State);
  end else if Registered <> '' then
    Active := Registered
  else exit;
  if (VersionNumber(Active) < 0) or
     ((Registered <> '') and (Registered <> Active)) or
     ((Older <> '') and ((VersionNumber(Older) < 0) or (VersionNumber(Older) >= VersionNumber(Active)))) then
    Result := 'The installed version record is invalid. Check EEID Tools in Windows Installed Apps.';
end;

function StartRemoval: Boolean;
var
  Base, ProgramPath, Registered, Options: String;
  Code: Integer;
begin
  Result := False;
  Base := ExpandConstant('{#Root}');
  ProgramPath := Base + '\unins000.exe';
  Options := '';
#ifdef TestRoot
  if WizardSilent then Options := '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART';
#else
  // Only accept the expected, scoped Inno uninstaller. Never execute registry text.
  if not RegQueryStringValue(HKA, '{#AppKey}', 'UninstallString', Registered) or
     (CompareText(RemoveQuotes(Registered), ProgramPath) <> 0) then exit;
#endif
  if (ScopeProblem <> '') or not Regular(Base) or not Regular(ProgramPath) or
     not Regular(Base + '\unins000.dat') then exit;
  // Once launched, the uninstaller owns confirmation, cancellation and errors.
  Result := Exec(ProgramPath, Options, ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
  if Result then Log('EEID Tools uninstaller returned ' + IntToStr(Code));
end;

function InitializeSetup: Boolean;
var
  Problem, Scope: String;
  Choice: Integer;
begin
  Result := False;
  Problem := ReadVersions(Current, Previous);
  if Problem <> '' then begin
    Log(Problem);
    if not WizardSilent then MsgBox(Problem, mbError, MB_OK);
    exit;
  end;
  Repair := Current = '{#Version}';
  Log(Format('EEID Tools current="%s" previous="%s" repair=%d retention=%d', [Current, Previous, Ord(Repair), Ord(CanRetain)]));
  if Repair then begin
    if IsAdminInstallMode then Scope := 'all users' else Scope := 'the current user';
    Choice := IDYES;
    if not WizardSilent then
      Choice := TaskDialogMsgBox('Manage {#Product} {#Version}',
        'Already installed for ' + Scope + '.'#13#10 + ExpandConstant('{#Root}'),
        mbConfirmation, MB_YESNOCANCEL, ['&Repair'#13#10'Restore application files and shortcuts. Keep your tenant profiles and saved work.',
         '&Uninstall'#13#10'Remove EEID Tools and any retained version. Keep your tenant profiles and saved work.'], 0);
#ifdef TestRoot
    if WizardSilent and (ExpandConstant('{param:TestChoice|}') = 'Uninstall') then Choice := IDNO;
#endif
    if Choice = IDNO then begin
      if not StartRemoval then begin
        Log('Could not start the scoped EEID Tools uninstaller.');
        if not WizardSilent then MsgBox('Use Windows Installed Apps to remove EEID Tools, or repair it first.', mbError, MB_OK);
      end;
      exit;
    end;
    if Choice <> IDYES then exit;
  end;
  Result := True;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Repair and ((PageID = wpWelcome) or ((PageID = wpSelectTasks) and not CanRetain));
end;

procedure CurPageChanged(PageID: Integer);
begin
  if not Repair then exit;
  case PageID of
    wpReady: begin
      WizardForm.PageNameLabel.Caption := 'Ready to repair';
      WizardForm.PageDescriptionLabel.Caption := 'Restore {#Product} {#Version}.';
      WizardForm.ReadyLabel.Caption := 'Close EEID Tools, then select Repair. Your tenant profiles and saved work stay in place.';
      WizardForm.NextButton.Caption := '&Repair';
    end;
    wpInstalling: begin
      WizardForm.PageNameLabel.Caption := 'Repairing EEID Tools';
      WizardForm.PageDescriptionLabel.Caption := 'Restoring application files and shortcuts.';
    end;
    wpFinished: begin
      WizardForm.FinishedHeadingLabel.Caption := 'Repair complete';
      if not WizardForm.YesRadio.Visible then
        WizardForm.FinishedLabel.Caption := '{#Product} {#Version} has been repaired. Your tenant profiles and saved work are unchanged.';
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Active, Older: String;
begin
  Result := ReadVersions(Active, Older);
  if Result <> '' then exit;
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{#Root}')) <> 0 then
    Result := 'Use the default installation directory.'
  else if (Active <> Current) or (Older <> Previous) then
    Result := 'The installation changed. Close and reopen Setup.'
  else if VersionNumber(Current) > VersionNumber('{#Version}') then
    Result := 'A newer version is installed. Open the installed copy from Start.';
end;

// Only retire files listed by that installation. Leave unrelated files and links alone.
procedure Retire(Value: String);
var
  Base, Name, Parent: String;
  Files: TArrayOfString;
  I: Integer;
  Safe: Boolean;
begin
  if (Value = '') or (Value = '{#Version}') or (VersionNumber(Value) < 0) then exit;
  Base := ExpandConstant('{app}\') + Value;
  if not Regular(Base) or not Regular(Base + '\installed.files') then exit;
  if not LoadStringsFromFile(Base + '\installed.files', Files) then exit;
  for I := 0 to GetArrayLength(Files) - 1 do begin
    Name := Files[I];
    if (Name <> '') and (Name[1] <> '\') and (Pos('..', Name) = 0) and
       (Pos(':', Name) = 0) and (Pos('/', Name) = 0) then begin
      Name := Base + '\' + Name;
      Parent := ExtractFileDir(Name);
      Safe := Regular(Name);
      while Safe and (Length(Parent) > Length(Base)) do begin
        Safe := Regular(Parent);
        Parent := ExtractFileDir(Parent);
      end;
      if Safe and (Parent = Base) then begin
        DeleteFile(Name);
        Parent := ExtractFileDir(Name);
        while (Length(Parent) > Length(Base)) and RemoveDir(Parent) do
          Parent := ExtractFileDir(Parent);
      end;
    end;
  end;
  DeleteFile(Base + '\installed.files');
  RemoveDir(Base);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Keep, State: String;
begin
  if CurStep <> ssPostInstall then exit;
  State := ExpandConstant('{app}\versions.ini');
  Keep := '';
  if WizardIsTaskSelected('retain') then begin
    if Current = '{#Version}' then Keep := Previous else Keep := Current;
  end;
  if not SetIniString('Versions', 'Current', '{#Version}', State) or
     not SetIniString('Versions', 'Previous', Keep, State) or
     not SetIniString('Updates', 'Notify', IntToStr(Ord(WizardIsTaskSelected('updates'))), State) then
    RaiseException('Unable to save the installed version record.');
  if Previous <> Keep then Retire(Previous);
  if Current <> Keep then Retire(Current);
end;
