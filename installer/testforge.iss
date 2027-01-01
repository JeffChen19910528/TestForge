; Per-user installer: no administrator rights are requested.
#ifndef Version
  #define Version "1.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif
#ifndef SigningLabel
  #define SigningLabel "Unsigned / Development Build"
#endif

[Setup]
AppId={{8C3B7E52-6B0E-4E9C-9C57-2E4A1F6D9B10}
AppName=TestForge
AppVersion={#Version}
AppPublisher=TestForge
DefaultDirName={localappdata}\Programs\TestForge
DefaultGroupName=TestForge
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
VersionInfoVersion={#Version}
VersionInfoDescription=TestForge Setup ({#SigningLabel})
AppComments={#SigningLabel}
; An upgrade stops the running dashboard through the Restart Manager instead of failing on locked files.
CloseApplications=yes
#ifdef Sign
SignTool=testforge
SignedUninstaller=yes
#endif
OutputBaseFilename=TestForge-Setup-{#Version}
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\testforge.exe
ChangesEnvironment=yes
WizardStyle=modern

[Tasks]
Name: "addtopath"; Description: "Add the testforge command to my PATH"; Flags: unchecked
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\*.md"; DestDir: "{app}\docs"; Excludes: "CLAUDE.md,skill.md"; Flags: ignoreversion
Source: "..\docs\guides\*.md"; DestDir: "{app}\docs\guides"; Flags: ignoreversion
Source: "..\docs\development\*.md"; DestDir: "{app}\docs\development"; Flags: ignoreversion
Source: "..\docs\releases\*.md"; DestDir: "{app}\docs\releases"; Flags: ignoreversion
; Raw test result files name the build machine and account, so they are not shipped.
Source: "..\docs\*"; DestDir: "{app}\docs\docs"; Excludes: "test-results\*"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\TestForge"; Filename: "{app}\testforge.exe"; Parameters: "serve --open"; WorkingDir: "{app}"
Name: "{group}\Install Chromium for browser tests"; Filename: "{app}\testforge.exe"; Parameters: "browsers install chromium"
Name: "{group}\Uninstall TestForge"; Filename: "{uninstallexe}"
Name: "{userdesktop}\TestForge"; Filename: "{app}\testforge.exe"; Parameters: "serve --open"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\testforge.exe"; Parameters: "serve --open"; Description: "Start TestForge"; Flags: postinstall nowait skipifsilent

[Code]
const EnvKey = 'Environment';

function PathList(): string;
begin
  if not RegQueryStringValue(HKCU, EnvKey, 'Path', Result) then Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var P: string;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
  begin
    P := PathList();
    if Pos(';' + Uppercase(ExpandConstant('{app}')) + ';', ';' + Uppercase(P) + ';') = 0 then
    begin
      if (P <> '') and (P[Length(P)] <> ';') then P := P + ';';
      RegWriteExpandStringValue(HKCU, EnvKey, 'Path', P + ExpandConstant('{app}'));
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var P: string; I: Integer;
begin
  if CurUninstallStep <> usPostUninstall then exit;
  P := ';' + PathList() + ';';
  I := Pos(';' + Uppercase(ExpandConstant('{app}')) + ';', Uppercase(P));
  if I > 0 then
  begin
    Delete(P, I, Length(ExpandConstant('{app}')) + 1);
    RegWriteExpandStringValue(HKCU, EnvKey, 'Path', Copy(P, 2, Length(P) - 2));
  end;
  { Projects, history and settings in %LOCALAPPDATA%\TestForge are deliberately kept. }
end;
