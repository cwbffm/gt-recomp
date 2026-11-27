# Mede o mesmo trecho de corrida (Arcade, High Speed Ring, acelerando) com o processador e com a
# placa de vídeo desenhando, em 2x, 4x e 8x, com as configurações do perfil Máximo.
# Uso: botão direito > Executar com o PowerShell (ou: powershell -File medir-desempenho.ps1)
# Opções: -Escalas 2,4  -Desenho gpu  -Corrida60  -Jogo "pasta do jogo"
param(
    [string]$Jogo = "E:\Pessoais\Downloads\GT Recomp",
    [int[]]$Escalas = @(2, 4, 8),
    [string[]]$Desenho = @('cpu', 'gpu'),
    [switch]$Corrida60
)
$ErrorActionPreference = 'Stop'
$motor = Join-Path $Jogo 'system\runtime\gt-unified.exe'
$disco = Join-Path $Jogo 'game\SCUS-94194-rev1.chd'
$saida = Join-Path $Jogo 'data\medicoes'
if (!(Test-Path -LiteralPath $motor)) { throw "Motor não encontrado: $motor" }
if (!(Test-Path -LiteralPath $disco)) { throw "Disco não encontrado: $disco" }
New-Item -ItemType Directory -Force $saida | Out-Null

# Start nas telas de abertura, X nos menus (Arcade > Corrida simples > pista > carro) e, com a
# corrida começando, X segurado para acelerar. A medição usa só a parte da corrida.
$teclas = @('400:start', '550:start', '700:start')
for ($f = 850; $f -le 2600; $f += 70) { $teclas += "${f}:cross" }
$teclas += '2700:cross:1500'
$teclas = $teclas -join ','
$quadros = 4200
$inicioCorrida = 2700

$comum = @('--video-driver', 'direct3d11', '--pgxp', '--true-color', '--no-dither', '--fsr', '--linear-polygons',
    '--texture-filter', 'jinc2', '--smooth-hud', '--hd-menu-images', '--texture-lod', '--gpu-aa', '--aa-smaa',
    '--bloom', '1', '--color-grade', 'vivid', '--kmh', '--pgxp-textures', '--pgxp-colors', '--profile',
    '--frames', "$quadros", '--keys', $teclas)
if ($Corrida60) { $comum += '--gt60-rev1' }

function Aspas([string]$s) { if ($s -match '[\s"]') { '"' + ($s -replace '"', '\"') + '"' } else { $s } }

$resultado = @()
foreach ($escala in $Escalas) {
    foreach ($quem in $Desenho) {
        $nome = "$quem-${escala}x" + $(if ($Corrida60) { '-60fps' } else { '' })
        Write-Host "Medindo $nome (cerca de 75 segundos; não mexa na janela do jogo)..."
        $log = Join-Path $saida 'gt.log'
        if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
        $argumentos = @($disco, '--scale', "$escala", '--renderer', $quem) + $comum
        $p = Start-Process -FilePath $motor -ArgumentList (($argumentos | ForEach-Object { Aspas $_ }) -join ' ') `
            -WorkingDirectory $saida -PassThru -Wait
        $destino = Join-Path $saida "gt-$nome.log"
        Copy-Item -LiteralPath $log -Destination $destino -Force
        $linhas = Get-Content -LiteralPath $destino
        $placa = ($linhas | Select-String 'drawing: (.*)' | Select-Object -First 1).Matches.Groups[1].Value
        # O motor omite o primeiro bloco de 300 quadros durante o aquecimento.
        # A contagem parte de 300 para incluir todos os blocos inteiros da corrida.
        $relatorio = 300; $medianas = @(); $p99 = @(); $piores = @(); $emu = @(); $faltas = 0
        $pacing = @(); $otherWork = @()
        foreach ($l in $linhas) {
            if ($l -match 'profile: frame median ([\d.]+) ms, 99% ([\d.]+) ms, worst ([\d.]+) ms.*audio refills (\d+)') {
                $relatorio += 300
                if ($relatorio -gt $inicioCorrida) {
                    $medianas += [double]$Matches[1]; $p99 += [double]$Matches[2]; $piores += [double]$Matches[3]
                    $faltas += [int]$Matches[4]
                }
            } elseif ($l -match 'profile: frame pacing ([\d.]+) ms/frame, other work ([\d.]+) ms/frame' -and $relatorio -gt $inicioCorrida) {
                $pacing += [double]$Matches[1]
                $otherWork += [double]$Matches[2]
            } elseif ($l -match 'profile: [\d.]+ ms/frame: emu ([\d.]+)' -and $relatorio -gt $inicioCorrida) {
                $emu += [double]$Matches[1]
            }
        }
        $media = { param($v) if ($v.Count) { [math]::Round(($v | Measure-Object -Average).Average, 2) } else { '-' } }
        $resultado += [pscustomobject]@{
            Medicao = $nome
            Desenho = $placa
            'Quadro tipico (ms)' = & $media $medianas
            'P99 médio dos blocos (ms)' = & $media $p99
            'Pior (ms)' = $(if ($piores.Count) { ($piores | Measure-Object -Maximum).Maximum } else { '-' })
            'Emulação e espera (ms)' = & $media $emu
            'Espera de cadência (ms)' = & $media $pacing
            'Trabalho restante (ms)' = & $media $otherWork
            'Falhas de audio' = $faltas
            Saida = $p.ExitCode
        }
    }
}
$resultado | Format-Table -AutoSize | Out-String -Width 200 | Tee-Object -FilePath (Join-Path $saida 'resultado.txt')
Write-Host "Resultados e logs em $saida. 16,7 ms por quadro = 60 fps; 33,3 ms = 30 fps."
Read-Host 'Enter para fechar'
