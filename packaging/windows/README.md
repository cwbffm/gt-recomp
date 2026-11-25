# Instalador do GT Recomp para Windows

O instalador em português instala por usuário em %LOCALAPPDATA%\GT Recomp. Inclui o launcher, os quatro motores, os componentes de vídeo, a ferramenta de disco e as licenças.

Depois de instalar, coloque suas imagens compatíveis na pasta game da instalação:

| Jogo | Nome do arquivo |
| --- | --- |
| Gran Turismo 1 — USA Rev 1 | SCUS-94194-rev1.chd |
| Gran Turismo 2 — Arcade | SCUS-94455-arcade.chd |
| Gran Turismo 2 — Simulação | SCUS-94488-simulation.chd |

O GT1 também pode ser importado pela tela inicial do launcher. Os discos e a pasta data são preservados na atualização e na desinstalação.

Para gerar o instalador, use Inno Setup 6 com o argumento /DSourceRoot apontando para a pasta de uma instalação validada. O arquivo fica em output. A compilação atual de teste é unsigned e pode ser avisada ou bloqueada pelas políticas do Windows.

Teste executado nesta máquina: instalação em diretório isolado, atualização preservando um arquivo de teste em data e desinstalação preservando esse arquivo.
