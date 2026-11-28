#ifndef SourceRoot
  #error SourceRoot is required
#endif
#ifndef PackageVersion
  #define PackageVersion "0.1.0-beta"
#endif

[Setup]
AppId={{119BB58D-4AC0-4C4D-AEAA-04944F42A67F}
AppName=GT Recomp
AppVersion={#PackageVersion}
DefaultDirName={code:DefaultInstallDir}
DefaultGroupName=GT Recomp
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
Uninstallable=not IsPortable
UsePreviousAppDir=not IsPortable
AppMutex=GTRecomp_Launcher_Session
MinVersion=10.0.10240
OutputDir=output
OutputBaseFilename=GT-Recomp-Setup-{#PackageVersion}
Compression=lzma2/fast
SolidCompression=no
WizardStyle=modern
UninstallDisplayIcon={app}\GT Recomp.exe
CloseApplications=yes

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked; Check: not IsPortable

[Dirs]
Name: "{app}\data"; Flags: uninsneveruninstall; Check: not IsSharedInstall
Name: "{app}\game"; Flags: uninsneveruninstall; Check: not IsSharedInstall
Name: "{app}\data"; Flags: uninsneveruninstall; Permissions: users-modify; Check: IsSharedInstall
Name: "{app}\game"; Flags: uninsneveruninstall; Permissions: users-modify; Check: IsSharedInstall

[Files]
Source: "{#SourceRoot}\GT Recomp.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceRoot}\system\runtime\gt-unified.exe"; DestDir: "{app}\system\runtime"; Flags: ignoreversion
Source: "{#SourceRoot}\system\runtime\gt-unified-x86.exe"; DestDir: "{app}\system\runtime"; Flags: ignoreversion
Source: "{#SourceRoot}\system\runtime\gt-achievements.exe"; DestDir: "{app}\system\runtime"; Flags: ignoreversion
Source: "{#SourceRoot}\system\runtime\gt-achievements-x86.exe"; DestDir: "{app}\system\runtime"; Flags: ignoreversion
Source: "{#SourceRoot}\system\tools\chdman.exe"; DestDir: "{app}\system\tools"; Flags: ignoreversion
Source: "{#SourceRoot}\system\video-vulkan\d3d11.dll"; DestDir: "{app}\system\video-vulkan"; Flags: ignoreversion
Source: "{#SourceRoot}\system\video-vulkan\dxgi.dll"; DestDir: "{app}\system\video-vulkan"; Flags: ignoreversion
Source: "{#SourceRoot}\system\video-vulkan\LICENSE-DXVK.txt"; DestDir: "{app}\system\video-vulkan"; Flags: ignoreversion
Source: "{#SourceRoot}\system\licenses\LICENSE-*.txt"; DestDir: "{app}\system\licenses"; Flags: ignoreversion
Source: "..\..\docs\launcher-windows.md"; DestDir: "{app}\docs"; DestName: "README.md"; Flags: ignoreversion


[Icons]
Name: "{autoprograms}\GT Recomp"; Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"; Check: not IsPortable
Name: "{autodesktop}\GT Recomp"; Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not IsPortable

[Run]
Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"; Description: "Abrir GT Recomp"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModePage: TInputOptionWizardPage;
  LastPortable: Boolean;
  NormalDir: String;

function InitializeSetup: Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  Result := Version.ProductType = VER_NT_WORKSTATION;
  if not Result then
    SuppressibleMsgBox('O GT Recomp requer Windows 10 ou Windows 11.', mbCriticalError, MB_OK, IDOK);
end;

function IsPortable: Boolean;
begin
  if Assigned(ModePage) then
    Result := ModePage.SelectedValueIndex = 1
  else
    Result := ExpandConstant('{param:PORTABLE|0}') = '1';
end;

function IsSharedInstall: Boolean;
begin
  Result := IsAdminInstallMode and not IsPortable;
end;

function DefaultInstallDir(Param: String): String;
begin
  if IsPortable then
    Result := ExpandConstant('{userdocs}\GT Recomp Portable')
  else if IsAdminInstallMode then
    Result := ExpandConstant('{autopf}\GT Recomp')
  else
    Result := ExpandConstant('{localappdata}\GT Recomp');
end;

procedure InitializeWizard;
begin
  LastPortable := IsPortable;
  if LastPortable then
  begin
    if IsAdminInstallMode then
      NormalDir := ExpandConstant('{autopf}\GT Recomp')
    else
      NormalDir := ExpandConstant('{localappdata}\GT Recomp');
  end
  else
    NormalDir := WizardDirValue;
  ModePage := CreateInputOptionPage(wpWelcome, 'Modo de instalação',
    'Escolha como usar o GT Recomp',
    'A versão portátil mantém o jogo e os dados na pasta escolhida.', True, False);
  ModePage.Add('Instalação normal');
  ModePage.Add('Portátil');
  if LastPortable then
    ModePage.SelectedValueIndex := 1
  else
    ModePage.SelectedValueIndex := 0;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = ModePage.ID then
  begin
    if LastPortable <> IsPortable then
    begin
      if IsPortable then
      begin
        NormalDir := WizardDirValue;
        WizardForm.DirEdit.Text := DefaultInstallDir('');
      end
      else
        WizardForm.DirEdit.Text := NormalDir;
    end;
    LastPortable := IsPortable;
  end;
  if (CurPageID = wpSelectDir) and IsPortable and
     FileExists(AddBackslash(WizardDirValue) + 'unins000.exe') then
  begin
    MsgBox('Escolha outra pasta para a versão portátil. Esta pasta já tem uma instalação normal.',
      mbError, MB_OK);
    Result := False;
  end;
end;
