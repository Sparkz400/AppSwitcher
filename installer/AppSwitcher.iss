#ifndef PackageRoot
  #error PackageRoot must identify the verified offline package
#endif
#ifndef ProductVersion
  #error ProductVersion is required
#endif
#ifndef ProductId
  #define ProductId "Sparkz400.AppSwitcher"
#endif
#ifndef InstanceMutex
  #define InstanceMutex "AppSwitcher_SingleInstance_SCADA"
#endif

[Setup]
AppId={#ProductId}
AppName=AppSwitcher
AppVersion={#ProductVersion}
AppPublisher=AppSwitcher contributors
DefaultDirName={localappdata}\Programs\AppSwitcher
DefaultGroupName=AppSwitcher
UninstallDisplayIcon={app}\app\AppSwitcher.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
DisableProgramGroupPage=yes
AllowNoIcons=yes
Compression=lzma2
SolidCompression=yes
AppMutex={#InstanceMutex}
CloseApplications=no
RestartApplications=no
SetupLogging=yes
#if FileExists(PackageRoot + "\LICENSE")
LicenseFile={#PackageRoot}\LICENSE
#endif
InfoBeforeFile=beta-installation.txt

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Files]
Source: "{#PackageRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\AppSwitcher"; Filename: "{app}\app\AppSwitcher.exe"; WorkingDir: "{app}\app"
Name: "{autoprograms}\AppSwitcher guide"; Filename: "{app}\README.md"

[CustomMessages]
en.HostInUse=AppSwitcher or its browser connection is still in use, or its files are not writable. Close AppSwitcher and the paired browser profiles, then retry. Setup will not close applications for you.
de.HostInUse=AppSwitcher oder seine Browser-Verbindung wird noch verwendet, oder die Dateien sind nicht beschreibbar. Schließen Sie AppSwitcher und die gekoppelten Browser-Profile und versuchen Sie es erneut. Die Installation schließt keine Anwendungen automatisch.
en.KioskRemoveFailed=Uninstall stopped: AppSwitcher could not remove the Windows Keyboard Filter rules it enabled for kiosk mode, because administrator approval was declined or the removal failed. Run uninstall again and approve the prompt, or turn kiosk mode off in AppSwitcher first.
de.KioskRemoveFailed=Deinstallation abgebrochen: AppSwitcher konnte die für den Kioskmodus aktivierten Windows-Tastaturfilterregeln nicht entfernen, weil die Administratorbestätigung abgelehnt wurde oder das Entfernen fehlgeschlagen ist. Starten Sie die Deinstallation erneut und bestätigen Sie die Abfrage, oder schalten Sie zuerst den Kioskmodus in AppSwitcher aus.

[Code]
function CreateFile(FileName: String; DesiredAccess, ShareMode: Cardinal; Security: NativeUInt;
  CreationDisposition, Flags: Cardinal; TemplateFile: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function CanReplaceFile(FileName: String): Boolean;
var
  Handle: THandle;
begin
  Result := True;
  if not FileExists(FileName) then Exit;
  Handle := CreateFile(FileName, $C0000000, 0, 0, 3, $80, 0);
  Result := Handle <> THandle(-1);
  if Result then CloseHandle(Handle);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CanReplaceFile(ExpandConstant('{app}\app\AppSwitcher.exe')) or
     not CanReplaceFile(ExpandConstant('{app}\app\browser-setup\host\AppSwitcher.BrowserHost.exe')) or
     not CanReplaceFile(ExpandConstant('{app}\host\AppSwitcher.BrowserHost.exe')) then
    Result := CustomMessage('HostInUse');
end;

function InitializeUninstall: Boolean;
var
  NeedsRestart: Boolean;
  Error: String;
  ResultCode: Integer;
begin
  NeedsRestart := False;
  Error := PrepareToInstall(NeedsRestart);
  Result := Error = '';
  { Undo the Keyboard Filter rules AppSwitcher enabled while its helper still exists: once the files are gone, nothing could undo them.
    The state file exists only if it enabled any. A declined prompt or a failed removal stops the uninstall. }
  if Result and FileExists(ExpandConstant('{commonappdata}\AppSwitcher\kiosk-machine-state.json')) then
    if not ShellExec('runas', ExpandConstant('{app}\app\AppSwitcher.exe'),
      '--kiosk-machine remove --result-file "' + ExpandConstant('{tmp}\kiosk-remove.json') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      Error := CustomMessage('KioskRemoveFailed');
      Result := False;
    end;
  if not Result then SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
end;

{ Browsers start a registered native host every few seconds; remove only a registration that points at our host folder. }
procedure RemoveBrowserHostRegistration(Browser: String);
var
  Key, Manifest, Folder: String;
begin
  Key := 'Software\' + Browser + '\NativeMessagingHosts\com.appswitcher.browser';
  Folder := ExpandConstant('{localappdata}\Programs\AppSwitcherBrowserSetup\');
  if RegQueryStringValue(HKCU, Key, '', Manifest) and
     (CompareText(Copy(Manifest, 1, Length(Folder)), Folder) = 0) then
    RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
#if ProductId == "Sparkz400.AppSwitcher"
var
  Autostart: String;
#endif
begin
#if ProductId == "Sparkz400.AppSwitcher"
  { Only the real product owns the per-user browser setup; isolated verification installs leave it alone. }
  if CurUninstallStep = usUninstall then
  begin
    RemoveBrowserHostRegistration('Google\Chrome');
    RemoveBrowserHostRegistration('Microsoft\Edge');
    RemoveBrowserHostRegistration('Mozilla');
    DelTree(ExpandConstant('{localappdata}\Programs\AppSwitcherBrowserSetup'), True, True, True);
    { The sign-in entry is created by AppSwitcher itself; keep one that belongs to another copy. }
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AppSwitcher', Autostart) and
       (CompareText(Autostart, '"' + ExpandConstant('{app}\app\AppSwitcher.exe') + '"') = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AppSwitcher');
  end;
#endif
end;
