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
DefaultDirName={localappdata}\GT Recomp
DefaultGroupName=GT Recomp
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=6.1sp1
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
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Dirs]
Name: "{app}\data"; Flags: uninsneveruninstall
Name: "{app}\game"; Flags: uninsneveruninstall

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
Source: "{#SourceRoot}\docs\README.md"; DestDir: "{app}\docs"; Flags: ignoreversion


[Icons]
Name: "{autoprograms}\GT Recomp"; Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\GT Recomp"; Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\GT Recomp.exe"; WorkingDir: "{app}"; Description: "Abrir GT Recomp"; Flags: nowait postinstall skipifsilent
