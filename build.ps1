param([string]$Disc, [ValidateSet("Release","Debug")][string]$Config="Release", [string]$BuildDir, [switch]$Achievements, [ValidateSet("x64","x86")][string]$Architecture="x64")
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $tools = Join-Path $PSScriptRoot "local/toolchain"
    $llvm = Get-ChildItem -LiteralPath $tools -Directory -Filter "llvm-mingw-*" | Sort-Object Name -Descending | Select-Object -First 1
    $cmake = Join-Path $tools "tool-python\cmake\data\bin\cmake.exe"
    $ninja = Join-Path $tools "tool-python\bin\ninja.exe"
    $sdl = Join-Path $tools SDL
    if (!$llvm) { throw "LLVM-MinGW ausente." }
    if (!$BuildDir) { $BuildDir = "build/$($Config.ToLower())"; if ($Achievements) { $BuildDir += "-achievements" } }
    if ($Architecture -eq "x86") { $BuildDir += "-x86" }
    $triple = if ($Architecture -eq "x86") { "i686-w64-mingw32" } else { "x86_64-w64-mingw32" }
    if (![IO.Path]::IsPathRooted($BuildDir)) { $BuildDir = Join-Path (Get-Location) $BuildDir }
    $BuildDir = [IO.Path]::GetFullPath($BuildDir)
    $gen = Join-Path $BuildDir gen
    if ($Disc) {
        python tools/extract.py $Disc data
        if ($LASTEXITCODE) { throw "Falha na extracao." }
        Set-Content -LiteralPath gt_disc.txt -Value (Resolve-Path -LiteralPath $Disc).Path -NoNewline
    }
    python gen/recomp.py --data data --out $gen --gt2 data/gt2
    if ($LASTEXITCODE) { throw "Falha na recompilacao." }
    $bin = (Join-Path $llvm.FullName bin).Replace('\','/')
    & $cmake -S . -B $BuildDir -G Ninja "-DCMAKE_BUILD_TYPE=$Config" "-DGEN_DIR=$gen" "-DGT_ACHIEVEMENTS:BOOL=$($Achievements.IsPresent)" "-DSDL_SOURCE_DIR=$sdl" "-DCMAKE_MAKE_PROGRAM=$ninja" "-DCMAKE_C_COMPILER=$bin/${triple}-clang.exe" "-DCMAKE_CXX_COMPILER=$bin/${triple}-clang++.exe" "-DCMAKE_RC_COMPILER=$bin/${triple}-windres.exe"
    if ($LASTEXITCODE) { throw "Falha ao configurar." }
    & $cmake --build $BuildDir --parallel 8
    if ($LASTEXITCODE) { throw "Falha ao compilar." }
    $runtimeName = if ($Achievements) { "gt-achievements" } else { "gt-unified" }
    if ($Architecture -eq "x86") { $runtimeName += "-x86" }
    $launcherBuild = Join-Path $PSScriptRoot "launcher/windows/launcher-build"
    New-Item -ItemType Directory -Force $launcherBuild | Out-Null
    Copy-Item -LiteralPath (Join-Path $BuildDir gt.exe) -Destination (Join-Path $launcherBuild "$runtimeName.exe") -Force
    Write-Host "Motor gerado em $BuildDir\gt.exe"
} finally { Pop-Location }

