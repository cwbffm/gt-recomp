# Smoke-test one disc with isolated saves, logs and settings.
param(
    [Parameter(Mandatory)][string]$Disc,
    [string]$Runtime,
    [ValidateRange(1,100000)][int]$Frames = 300,
    [ValidateRange(1,600)][int]$Timeout = 120,
    [switch]$V,
    [switch]$IdentifyOnly,
    [ValidateSet(10, 11, 12, 20, 21, 22)][int]$ExpectedDiscCode
)
$ErrorActionPreference = 'Stop'
if ($PSBoundParameters.ContainsKey('ExpectedDiscCode') -and !$IdentifyOnly) {
    throw 'Use -ExpectedDiscCode com -IdentifyOnly.'
}
$repo = Split-Path $PSScriptRoot
if (!$Runtime) { $Runtime = Join-Path $repo 'launcher/windows/launcher-build/gt-unified.exe' }
$exe = (Resolve-Path -LiteralPath $Runtime).Path
$image = (Resolve-Path -LiteralPath $Disc).Path
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('gt-recomp-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$testEnvironment = @{ SDL_AUDIODRIVER = [Environment]::GetEnvironmentVariable('SDL_AUDIODRIVER')
    GT2_NATIVE = [Environment]::GetEnvironmentVariable('GT2_NATIVE') }
try {
    [Environment]::SetEnvironmentVariable('SDL_AUDIODRIVER', 'dummy')
    [Environment]::SetEnvironmentVariable('GT2_NATIVE', $null)
    $stderr = Join-Path $scratch 'stderr.txt'
    $stdout = Join-Path $scratch 'stdout.txt'
    $arguments = @('--identify-disc', ('"{0}"' -f $image))
    $expected = 10, 11, 12, 20, 21, 22
    if ($PSBoundParameters.ContainsKey('ExpectedDiscCode')) { $expected = @($ExpectedDiscCode) }
    if (!$IdentifyOnly) {
        $arguments = @(('"{0}"' -f $image), '--renderer', 'cpu', '--video-driver', 'software', '--scale', '1', '--turbo', '--frames', "$Frames")
        if ($V) { $arguments += '-v' }
        $expected = @(0)
    }
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $scratch -PassThru -WindowStyle Hidden -RedirectStandardError $stderr -RedirectStandardOutput $stdout
    try {
        if (!$process.WaitForExit($Timeout * 1000)) {
            Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
            $process.WaitForExit()
            throw "GT Recomp excedeu $Timeout segundos."
        }
        Get-Content -LiteralPath $stderr -Tail 40
        if ($process.ExitCode -notin $expected) {
            throw "GT Recomp retornou $($process.ExitCode). Esperado: $($expected -join ', ')."
        }
        if ($IdentifyOnly) { "Disco reconhecido (código $($process.ExitCode))." }
        else { "Execução concluída ($Frames quadros)." }
    } finally { $process.Dispose() }
} finally {
    foreach ($entry in $testEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ($resolved -eq $scratch -and (Split-Path $resolved) -eq ([IO.Path]::GetTempPath().TrimEnd('\','/'))) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
