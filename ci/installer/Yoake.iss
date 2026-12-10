[Setup]
AppId={{CC6749B5-AB79-4FC5-81A2-1E8056BB56C9}
AppName=Yoake
AppVersion={#BuildLabel}
AppPublisher=Yoake Project
AppPublisherURL=https://github.com/amanosatosi/Yoake
DefaultDirName={autopf}\Yoake
DefaultGroupName=Yoake
DisableProgramGroupPage=yes
OutputDir={#OutputDirectory}
OutputBaseFilename={#InstallerName}
SetupIconFile={#ApplicationIcon}
UninstallDisplayIcon={app}\Yoake.exe
VersionInfoVersion={#BuildVersion}
VersionInfoProductName=Yoake
VersionInfoDescription=Yoake Windows x64 Setup
VersionInfoProductTextVersion={#BuildLabel}
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=admin
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
AppMutex=Global\Yoake.Installed.Running
CloseApplications=no
RestartApplications=no
ChangesAssociations=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "associations"; Description: "Add Yoake to Open with for subtitle and video files"; Flags: unchecked
Name: "inheritance"; Description: "Import Aegisub Automation scripts, presets and settings"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Excludes: "yoake.portable"; Flags: ignoreversion recursesubdirs
Source: "{#PayloadManifest}"; Flags: dontcopy

[Icons]
Name: "{commonprograms}\Yoake"; Filename: "{app}\Yoake.exe"; WorkingDir: "{app}"
Name: "{commondesktop}\Yoake"; Filename: "{app}\Yoake.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKLM64; Subkey: "Software\Yoake\Installer"; Flags: uninsdeletekey
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Yoake"; Flags: uninsdeletekey; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\DefaultIcon"; ValueType: string; ValueData: "{app}\Yoake.exe,0"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\shell\open\command"; ValueType: string; ValueData: """{app}\Yoake.exe"" --open ""%1"""; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".ass"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".ssa"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".srt"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".mkv"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".mp4"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".webm"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".avi"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".mov"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".m4v"; Tasks: associations
Root: HKLM64; Subkey: "Software\Classes\Applications\Yoake.exe\SupportedTypes"; ValueType: string; ValueName: ".ts"; Tasks: associations

[Code]
const
  InstallerKey = 'Software\Yoake\Installer';
  FileAttributeReparsePoint = $400;
  InvalidFileAttributes = $FFFFFFFF;

function GetFileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsOrdinaryPath(Path: String): Boolean;
var
  Attributes: Cardinal;
begin
  Result := True;
  while Length(Path) > 3 do begin
    Attributes := GetFileAttributes(Path);
    if (Attributes <> InvalidFileAttributes) and ((Attributes and FileAttributeReparsePoint) <> 0) then begin
      Result := False;
      Exit;
    end;
    Path := ExtractFileDir(Path);
  end;
end;

var
  InheritancePage: TInputQueryWizardPage;

procedure InitializeWizard;
var
  Data: String;
begin
  Data := ExpandConstant('{pf64}\Aegisub');
  if not DirExists(Data) then
    Data := ExpandConstant('{pf32}\Aegisub');
  if not DirExists(Data) then Data := '';
  InheritancePage := CreateInputQueryPage(wpSelectTasks, 'Import from Aegisub',
    'Bring your existing scripts and settings into Yoake.',
    'Leave a field blank to detect the usual location. For portable Aegisub, enter its folder in both fields. Existing Yoake files are kept.');
  InheritancePage.Add('Aegisub installation folder:', False);
  InheritancePage.Add('Aegisub user/profile folder:', False);
  InheritancePage.Values[0] := Data;
  InheritancePage.Values[1] := '';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = InheritancePage.ID) and not WizardIsTaskSelected('inheritance');
end;

function InheritanceArgument(Value: String): String;
begin
  Value := Trim(Value);
  if Value = '' then Value := '-';
  while (Length(Value) > 3) and (Value[Length(Value)] = '\') do
    Delete(Value, Length(Value), 1);
  Result := '"' + Value + '"';
end;

procedure ImportAegisub;
var
  Parameters, Executable: String;
  ExitCode: Integer;
  MachineOK, UserOK: Boolean;
begin
  if not WizardIsTaskSelected('inheritance') then Exit;
  Executable := ExpandConstant('{app}\Yoake.exe');
  Parameters := ' ' + InheritanceArgument(InheritancePage.Values[0]) +
    ' ' + InheritanceArgument(InheritancePage.Values[1]);
  WizardForm.StatusLabel.Caption := 'Importing Aegisub Automation and settings...';
  MachineOK := Exec(Executable, '--installer-inherit-aegisub data' + Parameters,
    ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ExitCode);
  MachineOK := MachineOK and (ExitCode = 0);
  UserOK := ExecAsOriginalUser(Executable, '--installer-inherit-aegisub user' + Parameters,
    ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ExitCode);
  UserOK := UserOK and (ExitCode = 0);
  if not MachineOK or not UserOK then begin
    Log('Aegisub inheritance incomplete; see Yoake migration logs.');
    if not WizardSilent then
      MsgBox('Some Aegisub files could not be imported. Existing files were kept. See Yoake migration logs for details.', mbError, MB_OK);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Directory, PreviousDirectory: String;
begin
  Directory := ExpandConstant('{app}');
  Result := '';
  if not IsOrdinaryPath(Directory) then
    Result := 'Choose an installation folder without junctions or symbolic links.'
  else if FileExists(AddBackslash(Directory) + 'yoake.portable') then
    Result := 'This folder contains portable Yoake. Choose a separate installation folder.'
  else if RegQueryStringValue(HKLM64, InstallerKey, 'Directory', PreviousDirectory) and
          (CompareText(Directory, PreviousDirectory) <> 0) then
    Result := 'Uninstall the existing copy before moving Yoake to another folder.';
end;

procedure RemoveObsoleteFiles(Directory, Previous: String; Current: TStringList);
var
  Old: TStringList;
  I, Separator: Integer;
  Relative, Target: String;
begin
  Old := TStringList.Create;
  try
    Old.Text := Previous;
    for I := 0 to Old.Count - 1 do begin
      Separator := Pos('|', Old[I]);
      if Separator <> 65 then Continue;
      Relative := Copy(Old[I], Separator + 1, Length(Old[I]));
      if (Relative = '') or (Relative[1] = '\') or (Pos(':', Relative) > 0) or
         (Pos('/', Relative) > 0) or (Pos('..', Relative) > 0) then Continue;
      Target := AddBackslash(Directory) + Relative;
      if (Current.IndexOf(Relative) < 0) and IsOrdinaryPath(Target) and FileExists(Target) then
        if CompareText(GetSHA256OfFile(Target), Copy(Old[I], 1, 64)) = 0 then
          if not DeleteFile(Target) then Log('Could not remove obsolete payload file ' + Target);
    end;
  finally
    Old.Free;
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Directory, Previous, ManifestFile: String;
  Current, Entries: TStringList;
  I: Integer;
begin
  if Step <> ssPostInstall then Exit;
  Directory := ExpandConstant('{app}');
  ExtractTemporaryFile('yoake-payload.txt');
  ManifestFile := ExpandConstant('{tmp}\yoake-payload.txt');
  Current := TStringList.Create;
  Entries := TStringList.Create;
  try
    Entries.LoadFromFile(ManifestFile);
    for I := 0 to Entries.Count - 1 do
      Current.Add(Copy(Entries[I], 66, Length(Entries[I])));
    Current.Sorted := True;
    if RegQueryStringValue(HKLM64, InstallerKey, 'Manifest', Previous) then
      RemoveObsoleteFiles(Directory, Previous, Current);
    if not RegWriteStringValue(HKLM64, InstallerKey, 'Manifest', Entries.Text) or
       not RegWriteStringValue(HKLM64, InstallerKey, 'Directory', Directory) then
      RaiseException('Could not save the Yoake installation inventory.');
  finally
    Entries.Free;
    Current.Free;
  end;
  ImportAegisub;
end;
