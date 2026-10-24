; BattSentry - Inno Setup 现代高压缩安装脚本
#define MyAppName "电量哨兵"
#define MyAppId "BattSentry"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "BattSentry"
#define MyAppExeName "BattSentry.App.exe"
#define MyAppIcon "..\app.ico"
#define MySourceDir "publish"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppId}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=BattSentry-Setup
OutputDir=..
SetupIconFile={#MyAppIcon}
UninstallDisplayIcon={app}\app.ico
Compression=lzma2/ultra64
InternalCompressLevel=ultra64
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式:"
Name: "autostart"; Description: "开机自动启动 (后台静默常驻系统托盘，实时监控电量)"; GroupDescription: "随系统启动:"

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,af-ZA\*,am-ET\*,ar-SA\*,as-IN\*,az-Latn-AZ\*,bg-BG\*,bn-IN\*,bs-Latn-BA\*,ca-ES\*,ca-Es-VALENCIA\*,cs-CZ\*,cy-GB\*,da-DK\*,de-DE\*,el-GR\*,en-GB\*,es-ES\*,es-MX\*,et-EE\*,eu-ES\*,fa-IR\*,fi-FI\*,fil-PH\*,fr-CA\*,fr-FR\*,ga-IE\*,gd-gb\*,gl-ES\*,gu-IN\*,he-IL\*,hi-IN\*,hr-HR\*,hu-HU\*,hy-AM\*,id-ID\*,is-IS\*,it-IT\*,ja-JP\*,ka-GE\*,kk-KZ\*,km-KH\*,kn-IN\*,ko-KR\*,kok-IN\*,lb-LU\*,lo-LA\*,lt-LT\*,lv-LV\*,mi-NZ\*,mk-MK\*,ml-IN\*,mr-IN\*,ms-MY\*,mt-MT\*,nb-NO\*,ne-NP\*,nl-NL\*,nn-NO\*,or-IN\*,pa-IN\*,pl-PL\*,pt-BR\*,pt-PT\*,quz-PE\*,ro-RO\*,ru-RU\*,sk-SK\*,sl-SI\*,sq-AL\*,sr-Cyrl-BA\*,sr-Cyrl-RS\*,sr-Latn-RS\*,sv-SE\*,ta-IN\*,te-IN\*,th-TH\*,tr-TR\*,tt-RU\*,ug-CN\*,uk-UA\*,ur-PK\*,uz-Latn-UZ\*,vi-VN\*"

[Icons]
Name: "{autoprograms}\{#MyAppId}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppId}"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ErrorCode);
end;

procedure CleanupLegacyInstall();
var
  LegacyDesktopLnk, LegacyStartMenuDir: String;
begin
  try
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EZ2.4G');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\EZ2.4G');
    LegacyDesktopLnk := ExpandConstant('{autodesktop}\EZ2.4G 外设电量托盘.lnk');
    if FileExists(LegacyDesktopLnk) then
      DeleteFile(LegacyDesktopLnk);
    LegacyStartMenuDir := ExpandConstant('{autoprograms}\EZ2.4G');
    if DirExists(LegacyStartMenuDir) then
      DelTree(LegacyStartMenuDir, True, True, True);
  except
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    CleanupLegacyInstall();
  end;
end;
