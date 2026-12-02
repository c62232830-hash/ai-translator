; AI Translator — Inno Setup script.
; Built by build.ps1:  ISCC.exe /DAppVersion=1.0.0 /DPublishDir=..\artifacts\publish installer\Translator.iss

#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

#define AppName "AI Translator"
#define AppExe "Translator.exe"
#define AppPublisher "AI Translator"

[Setup]
AppId={{6B0C2E4D-4F7A-4E8B-9C21-3A5D7E9F1B42}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no
AllowNoIcons=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=Translator_Setup
SetupIconFile=..\src\Translator.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Auto-update runs the installer with /SILENT — start the new version afterwards (as the original user, not elevated).
Filename: "{app}\{#AppExe}"; Flags: nowait skipifnotsilent runasoriginaluser

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
// Ask whether to remove user data (models ~0.5–3 GB, history, settings) on uninstall.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  LocalData, RoamingData: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    LocalData := ExpandConstant('{localappdata}\RealtimeTranslator');
    RoamingData := ExpandConstant('{userappdata}\RealtimeTranslator');
    if (DirExists(LocalData) or DirExists(RoamingData)) and (not UninstallSilent) then
      if MsgBox('Удалить также загруженные модели распознавания, историю переводов и настройки?',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(LocalData, True, True, True);
        DelTree(RoamingData, True, True, True);
      end;
  end;
end;
