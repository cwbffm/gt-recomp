param(
    [Parameter(Mandatory=$true)][string]$InstallDir,
    [string]$ReferenceLauncher
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $InstallDir).Path
$paths = @(
    'GT Recomp.exe',
    'system/runtime/gt-unified.exe',
    'system/runtime/gt-unified-x86.exe',
    'system/runtime/gt-achievements.exe',
    'system/runtime/gt-achievements-x86.exe',
    'system/tools/chdman.exe',
    'system/video-vulkan/d3d11.dll',
    'system/video-vulkan/dxgi.dll'
)
$referenceHash = if ($ReferenceLauncher) { (Get-FileHash -LiteralPath $ReferenceLauncher -Algorithm SHA256).Hash }
$files = foreach ($relative in $paths) {
    $file = Get-Item -LiteralPath (Join-Path $root $relative)
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $match = if ($relative -eq 'GT Recomp.exe' -and $referenceHash) { $hash -eq $referenceHash }
    [ordered]@{
        path = $relative
        bytes = $file.Length
        sha256 = $hash
        authenticode = [string](Get-AuthenticodeSignature -LiteralPath $file.FullName).Status
        matchesLocalBuild = $match
    }
}
[ordered]@{
    schemaVersion = 1
    inventoryType = 'observed-installation'
    generatedUtc = [DateTime]::UtcNow.ToString('o')
    files = @($files)
} | ConvertTo-Json -Depth 4
