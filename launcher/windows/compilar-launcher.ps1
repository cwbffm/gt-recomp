param([string]$InstallDir, [switch]$BuildOnly)
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (!(Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
    New-Item -ItemType Directory -Force launcher-build | Out-Null
    $exe = "launcher-build\GT Recomp.exe"
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ "/win32icon:viper\gtr.ico" "/resource:viper\gtr.ico,GT.Icon" "/out:$exe" /r:System.Windows.Forms.dll /r:Accessibility.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Security.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll "/resource:viper\ra-pt-BR.tsv,GT.Achievements.pt-BR" "/resource:viper\ra-badges.resources,GT.Achievements.Badges" "/resource:viper\gt-logo.png,GT1.Logo" "/resource:viper\gt2-logo.png,GT2.Logo" "/resource:viper\TitilliumWeb-SemiBold.ttf,GT.Font.SemiBold" "/resource:viper\TitilliumWeb-Bold.ttf,GT.Font.Bold" "/resource:viper\Oxanium-SemiBold.ttf,GT.Font.Oxanium.SemiBold" "/resource:viper\Oxanium-Bold.ttf,GT.Font.Oxanium.Bold" "/resource:viper\Rajdhani-Medium.ttf,GT.Font.Rajdhani.Medium" "/resource:viper\Rajdhani-SemiBold.ttf,GT.Font.Rajdhani.SemiBold" "/resource:viper\home\gt1-fundo.jpg,GT.Home.gt1-fundo.jpg" "/resource:viper\home\cartao-gt1.png,GT.Home.cartao-gt1.png" "/resource:viper\home\cartao-gt2.png,GT.Home.cartao-gt2.png" "/resource:viper\home\linhas-gt1.png,GT.Home.linhas-gt1.png" "/resource:viper\home\linhas-gt2.png,GT.Home.linhas-gt2.png" "/resource:viper\home\marca-gt1.png,GT.Home.marca-gt1.png" "/resource:viper\home\marca-gt2.png,GT.Home.marca-gt2.png" "/resource:viper\launcher-languages.tsv,GT.Languages" GT-Language.cs GT1-Recomp-Viper.cs GT-Settings-TV.cs GT-Achievements.cs GT-Home.cs GT-TitleBar.cs
    if ($LASTEXITCODE) { throw "Falha ao compilar o launcher." }
    if ($BuildOnly) { return }
    if (!$InstallDir) { $InstallDir = $env:GT1_INSTALL_DIR }
    if (!$InstallDir) { $InstallDir = "E:\Pessoais\Downloads\GT Recomp" }
    if (!(Test-Path -LiteralPath (Join-Path $InstallDir 'system\runtime\gt-unified.exe') -PathType Leaf)) {
        throw "Informe em -InstallDir a pasta do GT Recomp que contém system\runtime\gt-unified.exe."
    }
    $runtimeDir = Join-Path $InstallDir 'system\runtime'
    foreach ($runtimeName in 'gt-unified.exe', 'gt-achievements.exe', 'gt-unified-x86.exe', 'gt-achievements-x86.exe') {
        $source = Join-Path launcher-build $runtimeName
        if (!(Test-Path -LiteralPath $source)) { continue }
        $destination = Join-Path $runtimeDir $runtimeName
        $runtimeStage = Join-Path $runtimeDir ([guid]::NewGuid().ToString()+'.tmp')
        try {
            Copy-Item -LiteralPath $source -Destination $runtimeStage
            if (Test-Path -LiteralPath $destination) { [IO.File]::Replace($runtimeStage,$destination,[NullString]::Value) }
            else { [IO.File]::Move($runtimeStage,$destination) }
        } finally { if (Test-Path -LiteralPath $runtimeStage) { Remove-Item -LiteralPath $runtimeStage } }
    }
    $target = Join-Path (Resolve-Path -LiteralPath $InstallDir).Path 'GT Recomp.exe'
    $stage = Join-Path $InstallDir ([guid]::NewGuid().ToString()+'.tmp')
    try {
        Copy-Item -LiteralPath $exe -Destination $stage
        if (Test-Path -LiteralPath $target) { [IO.File]::Replace($stage,$target,[NullString]::Value) }
        else { [IO.File]::Move($stage,$target) }
    } finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage } }
    # faz o Windows trocar o icone antigo guardado no cache pelo GTR
    try { & (Join-Path $env:WINDIR 'System32\ie4uinit.exe') -show } catch { }
    Write-Host "Instalado em $target"
} finally { Pop-Location }

