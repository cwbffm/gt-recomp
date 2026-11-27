# GT Recomp — Gran Turismo (USA Rev 1)

Abra **GT Recomp.exe** (ícone **GTR**) e jogue. O jogo já vem instalado: o launcher roda direto a imagem **game/SCUS-94194-rev1.chd** (USA Rev 1), validada pelo launcher. O Gran Turismo 2 também roda: escolha **Arcade** (`SCUS-94455-arcade.chd`) ou **Simulação** (`SCUS-94488-simulation.chd`), na mesma pasta.

**Um motor para os três discos.** GT1, GT2 Arcade e GT2 Simulação abrem pelo mesmo motor em `system/runtime`, com builds x64 e x86, com e sem conquistas. O GT1 americano usa execução híbrida. O GT2 Arcade e Simulação usa o interpretador em NTSC e PAL quando aberto pelo launcher. Para desenvolvimento, a recompilação parcial do GT2 americano pode ser testada executando o motor padrão x64 diretamente com `GT2_NATIVE=1`. Os três discos compartilham a infraestrutura, com o mesmo vídeo (placa de vídeo, 1× a 8×, filtros, letras e HUD em HD), som, controle, estados rápidos, Configurações dentro do jogo e Memory Cards. O motor reconhece o disco sozinho. As opções **Velocímetro em km/h** e **Corridas a 60 fps** valem também para o GT2: no GT2 o km/h troca também peso (kg), distância (m) e torque para o sistema métrico, e os 60 fps ligam no começo de cada corrida (com retrovisor e fumaça dos pneus). Isso usa os códigos publicados pelo Silent (CookiePLMonster) para o GT2 americano, aplicados pelo motor; o 60 fps do GT2 desliga sozinho se o computador não der conta. Replays e fantasmas de ralis gravados a 30 fps podem sair errados com 60 fps ligado. Cada disco do GT2 guarda log e estados rápidos em `data/gt2/arcade` ou `data/gt2/simulation`.

**Proporção de tela** — 4:3, 16:9, 21:9 ou Preencher. Os jogos usam a projeção original. A moldura escolhida pode acompanhar 4:3, 16:9 e 21:9. Preencher ocupa a área sem moldura.

**Distância de desenho (GT2)** — em Gráficos, usa em corrida a distância dos replays. A opção usa o [patch do Silent](https://silentsblog.com/mods/gran-turismo-2/#higher-draw-distance) e só altera a rotina quando encontra a assinatura esperada. A sessão usa o interpretador e fica sem conquistas.


**Discos europeus (PAL).** Coloque SCES-00984 (Gran Turismo), SCES-02380 (GT2 Arcade) e SCES-12380 (GT2 Simulação) em `game`. O launcher reconhece pelo código interno. A aba Sobre lista os códigos das duas regiões. Se ambas estiverem disponíveis para o mesmo jogo ou modo, o launcher pede a região ao iniciar. Os discos PAL rodam a 50 Hz pelo interpretador, com os estados rápidos em subpastas `pal`. O patch americano de km/h, o modo experimental de 60 fps e as conquistas ficam desativados nas sessões PAL.


## Tela inicial

À esquerda fica a barra com **Jogar**, **Conquistas**, **Configurações**, **Sobre** e **Sair**; no centro, os cartões do Gran Turismo e do Gran Turismo 2; embaixo, o painel do jogo escolhido: logotipo e ano de lançamento, o carro símbolo (Toyota Supra RZ no GT1, Suzuki Escudo Pikes Peak no GT2) com desenho técnico e especificações do jogo, e uma descrição. Com o GT1 selecionado tudo acende em **azul**; com o GT2, em **vermelho**. Em monitores que não são 16:9 (ultrawide, 16:10), a arte se ajusta à janela esticando no máximo 12%, sem distorcer as letras e os ícones; o que sobrar fica escuro.

| Ação | Controle Xbox | PlayStation | Teclado e mouse |
| --- | --- | --- | --- |
| Escolher no menu | direcional cima/baixo | direcional cima/baixo | setas cima/baixo, mouse |
| Trocar de jogo | esquerda/direita, LB/RB, LT/RT | esquerda/direita, L1/R1, L2/R2 | setas esquerda/direita, PgUp/PgDn, 1/2, clique no cartão |
| Selecionar | A | X | Enter, clique |
| Voltar ao Jogar | B | Bolinha | Esc |
| Opções do Jogo (configurações) | X | Quadrado | O |
| Favorito | Y | Triângulo | F |
| Iniciar direto | Start | Options | duplo clique no cartão |

**Favorito** escolhe o jogo que já vem selecionado quando o launcher abre. A barra de baixo mostra os botões do controle que você está usando.

## Configurações

Em **Sobre → Idioma do launcher**, escolha português brasileiro, inglês dos EUA ou do Reino Unido, espanhol, alemão, francês ou italiano. A interface já tem navegação e rótulos traduzidos. A cobertura de mensagens e textos de ajuda é parcial.

Abrem no Modo TV, uma opção por linha, nas seções **Gráficos**, **Tela e áudio**, **Controles**, **Moldura** e **Memory Card**. Cima e baixo escolhem, esquerda e direita mudam o valor, **X/A** confirma, **L1/LB** e **R1/RB** trocam de seção, **Triângulo/Y** volta ao padrão, **Start** inicia o jogo e **Bolinha/B**, **Select**, **View** ou **Share** voltam para a tela inicial. A **Moldura** é de cada jogo, escolhido com **L2/LT** (GT1) e **R2/RT** (GT2); o resto vale para os dois. No teclado: setas, Enter, Esc, PgUp/PgDn, 1/2 e R. **Conquistas** e **Sobre** abrem pela tela inicial, separados das configurações.

**Durante o jogo:** Esc (ou Select+Start no controle) abre o menu da sessão, que agora tem **Configurações**. O jogo fica pausado atrás delas; ao voltar (**Bolinha/B** ou Esc), o que não muda nada é só retomado, e se você mudou algo que o jogo só lê ao abrir (resolução, desenho, filtros…) o launcher guarda o ponto exato da corrida, reabre o jogo com as configurações novas e continua de onde parou. Esse ponto de retomada não aparece na lista de estados rápidos e é apagado ao fechar o jogo.

Enquanto você usa o controle, o ponteiro do mouse some (no launcher e no jogo) e volta assim que o mouse se mexe. A barra de título do launcher é própria, no estilo da placa "GT RECOMP HUB" (metal escuro riscado, só as faixas azul e vermelha no canto e filete cromado; a altura acompanha a escala do Windows e o tamanho do monitor), e funciona como a do Windows: arrastar, clicar duas vezes para maximizar, encaixar nas bordas da tela e Win+setas. Em tela cheia ela some.

Em **Tela e áudio → Tamanho da interface** dá para aumentar ou diminuir as letras. Com o Windows em 125% ou 150%, **Nitidez em telas com escala** (ligada por padrão) desenha o launcher nos pixels reais do monitor; se algo ficar fora do lugar, desligue e abra o launcher de novo.

## Qualidade de imagem

Em **Gráficos**, o launcher indica o perfil certo para o seu computador:

- **Leve** — 2×, AMD FSR 1, texturas bilineares.
- **Equilibrado** — 4×, AMD FSR 1, texturas JINC2.
- **Máximo** — 8× (supersampling), AMD FidelityFX CAS, texturas bilineares.

Com a placa de vídeo desenhando (veja abaixo), o indicado é o **Máximo** para placas dedicadas e o **Equilibrado** para gráfico integrado. Com o processador desenhando, o perfil segue os núcleos: Máximo pede 16 threads ou mais.

Todos usam cor de 24 bits (degradês sem faixas), PGXP com perspectiva correta, cores "Vivo", letras e HUD suaves (xBR) e menos cintilação nas texturas ao longe. Os efeitos abaixo, FSR, CAS e CRT rodam na placa de vídeo, em qualquer placa com Direct3D 11 (AMD, NVIDIA ou Intel).

**Desenho do jogo** (em Gráficos) — quem desenha cada carro, pista e menu:

- **Automático** (padrão) — a placa de vídeo, quando o computador tem uma de verdade, inclusive as integradas (Intel HD/UHD/Iris, AMD Radeon Graphics). Sem placa (máquina virtual, acesso remoto, driver de vídeo faltando), o processador.
- **Placa de vídeo** — sempre a placa. O 8× fica leve, sobra processador para as corridas a 60 fps, e o 8× também vale no Windows de 32 bits.
- **Processador** — o desenho de antes, feito pelo processador em vários núcleos. Fica como alternativa se algum efeito sair errado na placa.

**Notebooks com duas placas** (integrada + NVIDIA ou AMD dedicada): a Placa de vídeo "Automática" usa a dedicada, a mais rápida. Para gastar menos bateria, escolha **Economia de bateria (placa integrada)** na mesma lista; nesse caso a resolução Automática fica em 2×. O painel "Seu PC" mostra quem desenhou a última sessão e em qual placa, e o painel ao lado do jogo mostra quem está desenhando agora (e o motivo, se a placa não puder).

**Resolução com a placa de vídeo:** além de 1×, 2×, 4× e 8×, há **3×** e **6×** (com o processador desenhando, elas viram 2× e 4×). A Automática escolhe a escala mais próxima da altura da tela: 4× em 1080p, 6× em 1440p e 8× em 4K. Se a placa não segurar o jogo em velocidade cheia por 4 segundos (fora o carregamento), o jogo desliga primeiro o SMAA e o brilho e depois baixa a escala (8×, 6×, 4×, 3×, 2×; abaixo de 2× não desce, porque aí quem segura o jogo é o processador). O resultado fica guardado por placa em `data/gt1/perf-gpu.txt`; escolher outra resolução ou outro Desenho do jogo no launcher apaga esse ajuste.

Os dois desenham a mesma imagem: letras HD, contornos suaves (xBR), PGXP, cor de 24 bits, texturas bilineares e menos cintilação ao longe funcionam nos dois. O filtro JINC2 também roda na placa, abaixo de 8× (no 8× os dois usam o bilinear). Se o jogo fechar com erro enquanto a placa desenha, o motor grava em `data/gt1/gpu-failed.txt` qual placa e qual resolução falharam, e o Automático passa a usar o processador nessa placa, nessa resolução ou acima (outra placa, ou uma resolução menor, continuam tentando a placa); escolher de novo o Desenho do jogo no launcher apaga esse aviso. Se faltar memória na placa para a resolução escolhida, o jogo fica na maior que couber. Se o driver da placa reiniciar durante o jogo, o desenho volta na placa sozinho, ou passa para o processador sem fechar o jogo. Os shaders da placa ficam guardados em `data/gt1/shader-cache` e abrem na hora a partir da segunda vez; o `d3dcompiler_47.dll` (já vem no Windows 8.1, 10 e 11; no Windows 7, veja abaixo) só é preciso na primeira.

Efeitos de imagem, também em **Gráficos**:

- **Anti-serrilhado** — Desligado, FXAA ou **SMAA** (padrão; bordas mais limpas que o FXAA). Se a placa não aceitar o SMAA, o jogo usa o FXAA sozinho.
- **Brilho das luzes** — Desligado, Leve (padrão) ou Médio: um brilho suave em faróis, luzes de freio e reflexos.
- **Filtro de saída** — Pixels originais, AMD FSR 1, AMD CAS com nitidez leve, média ou forte (para 8×) ou CRT (TV de tubo).
- **Cores** — Original, Vivo, Cinema, TV de tubo, Moderno ou Tarde dourada. As três últimas são filtros de cor (LUT) aplicados na placa de vídeo.
- **Letras e HUD** — Originais, Suaves (contornos arredondados, xBR) ou HD (veja abaixo).
- **Geometria** — Original, Estável (PGXP: os polígonos param de tremer) ou Estável + perspectiva (placas, faixas e asfalto sem distorção nas curvas).

**8× lento** (com o processador desenhando)**:** se o 8× não segurar 60 quadros por segundo, o jogo primeiro desliga o SMAA e o brilho (fica em FXAA, ainda em 8×) e só depois, se precisar, passa para 4×. Abaixo de 40 quadros ele vai direto para 4×. A decisão fica guardada em `data/gt1/perf-8x.txt`, então das próximas vezes o jogo já abre no modo certo, sem travar. Para tentar o 8× completo de novo (por exemplo, depois de trocar de computador), apague esse arquivo.

**Corridas a 60 fps** (em Gráficos, desligada por padrão) — as corridas passam de 30 para 60 quadros por segundo, na velocidade certa do jogo, com a fumaça dos pneus e o retrovisor, que o jogo original desliga a 60 fps. É o código conhecido para o GT1 americano (de asasega, ampliado por CookiePLMonster), aplicado pelo próprio jogo, sem trapaça e com os mesmos Memory Cards. Rodar 60 quadros pesa o dobro: se a corrida não segurar 60 por 3 segundos seguidos, o jogo volta sozinho para 30 até o fim da sessão. Com a placa de vídeo desenhando, o 8× a 60 fps fica leve; com o processador desenhando, comece em 4×.

**Letras e HUD: HD** — além dos contornos suaves, liga as letras em alta resolução e os menus mais nítidos:

- **Letras:** com a resolução interna em 4× ou mais, todas as letras das fontes do jogo (menus, HUD da corrida, abertura das pistas) são redesenhadas nessa resolução, com curvas e diagonais lisas, mantendo o estilo original: preenchimento, sombra cinza e contorno preto, nas cores que o jogo pede. Não precisa de arquivo: o jogo gera as letras da própria fonte do disco.
- **HUD da corrida:** com a resolução interna em 3× ou mais, as peças do painel (Lap, posição, tempos, números do velocímetro, marcha, km/h, mapa da pista) são redesenhadas nessa resolução pelo mesmo método das letras: cada cor vira uma forma de contorno liso, e os tons de cada cor se misturam suavemente, sem os degraus dos pixels. O mostrador do conta-giros, que o jogo amplia, ganha os contornos suaves (xBR), e as marcas do conta-giros passam a seguir a direção verdadeira de cada traço em vez de uma escada de blocos. Cada peça é redesenhada uma vez e guardada; os números do cronômetro também. Funciona com a placa de vídeo ou com o processador desenhando (as marcas do conta-giros, só com a placa).
- **Menus:** as imagens de fundo ficam suaves, sem pixels aparentes, e os menus de 480 linhas (garagem, opções) passam a ser desenhados em resolução cheia, até 4× (antes era a metade). Com a placa de vídeo desenhando, todos os menus já usam a resolução escolhida, inclusive 8×. Em 1080p a imagem maior é reduzida para a tela, como um supersampling. Se o computador não segurar 60 quadros nesses menus por 3 segundos seguidos (fora os primeiros 20 segundos, que são de carregamento), o jogo volta sozinho para a metade da resolução até o fim da sessão.

## Conquistas (RetroAchievements)

Em **Conquistas**, na tela inicial, clique em **Entrar** e use a sua conta do [RetroAchievements](https://retroachievements.org) (dá para criar uma pelo próprio launcher). O login pode ser feito com teclado, mouse ou controle (o **A** num campo abre o teclado virtual do Windows) e tem a opção **Mostrar senha**. A senha vai só para o RetroAchievements; o launcher guarda apenas o token de acesso, protegido pelo Windows, em `data/retroachievements.account`.

Depois de entrar, a lista mostra as conquistas do jogo escolhido, com ícone, título e descrição em português, e quais você já obteve. Com a conta conectada, o jogo abre pelo `gt-achievements.exe` e avisa cada conquista nova, também em português. Os desbloqueios valem no modo casual do RetroAchievements (estados rápidos permitidos). No GT2 o RetroAchievements identifica o disco (Arcade ou Simulação) e carrega as conquistas que existirem para ele.

## Versões do Windows

O mesmo `GT Recomp.exe` serve para Windows 7, 8, 8.1, 10 e 11, de 32 ou 64 bits, e para Windows 11 ARM. O launcher escolhe o motor sozinho: o de 64 bits no Windows de 64 bits (inclusive no Windows 11 ARM) e o de 32 bits no Windows de 32 bits e no Windows 10 ARM. No motor de 32 bits, com o processador desenhando, a resolução interna vai até 4× (o 8× usa 4×); com a placa de vídeo desenhando, o 8× funciona. Os estados rápidos ficam em pastas próprias com final `-x86`.

No Windows 7 e 8 é preciso:

- **.NET Framework 4.5 ou mais novo** (recomendado o 4.8) para abrir o launcher;
- **atualização KB2999226** (vem com as atualizações do Windows ou com o Visual C++ Redistributable 2015-2022) para o jogo abrir. Sem ela, o launcher avisa o que falta;
- para o RetroAchievements no Windows 7, as atualizações do Windows que liberam o TLS 1.2 (KB3140245); o launcher e o jogo já pedem o TLS 1.2;
- os efeitos de imagem SMAA, bloom e LUT e o desenho na placa de vídeo precisam do `d3dcompiler_47.dll` (vem com as atualizações do Windows 7; o KB4019990 o instala). Sem ele, o jogo roda normalmente, com o processador desenhando e sem esses efeitos.

## Pastas

- **data/launcher/** — preferências gerais, opções da interface e registro da atualização do ícone do Windows.
- **data/gt1/** — log, cache gráfico e estados rápidos do GT1.
- **data/memory_card/** — cartões compartilhados pelo GT1, GT2 Arcade e GT2 Simulação.
- **data/gt2/** — sessões separadas em `arcade` e `simulation`.
- **docs/** — documentação do launcher.
- **data/gt1/states-unified-v2/** e **data/gt1/states-achievements/** — estados rápidos (F5/F6), sem e com conta do RetroAchievements. Eles valem só para a versão do jogo que os criou (uma atualização do jogo não abre os estados antigos); o progresso permanente fica no Memory Card.
- **system/runtime/** — o jogo: `gt-unified.exe` e `gt-achievements.exe` (o mesmo jogo com as conquistas), e as versões de 32 bits `gt-unified-x86.exe` e `gt-achievements-x86.exe`.
- **system/home/** — opcional: imagens com estes nomes substituem a arte da tela inicial sem recompilar: `gt1-fundo.jpg`, `gt2-fundo.jpg`, `cartao-gt1.png`, `cartao-gt2.png`, `linhas-gt1.png`, `linhas-gt2.png` (desenho técnico do carro), `marca-gt1.png` e `marca-gt2.png` (emblema da marca). Com um `gt2-fundo.jpg`, o fundo troca com transição ao mudar de jogo.
- **system/tools/chdman.exe** — usado para validar imagens CHD de outras codificações e importar discos.
- **system/video-vulkan/** — componentes do Vulkan via DXVK.
- **system/licenses/** — avisos de licença: SDL2, MAME/chdman, AMD FidelityFX CAS e FSR 1 (MIT), SMAA (MIT), rcheevos (MIT) e as fontes Titillium Web, Oxanium e Rajdhani (SIL OFL).

## Molduras

As molduras laterais ficam nas configurações, na seção **Moldura**: sete estilos para cada jogo, com prévia. O GT1 começa sempre com a **Clássica** do GT1 e o GT2 com a **Clássica** do GT2.

## Memory Card

Os dois cartões (`data/memory_card/memcard1.mcd` e `data/memory_card/memcard2.mcd`) valem para o GT1 e o GT2, como num PlayStation: cada jogo grava o próprio save sem mexer no do outro. Durante a partida, o motor trabalha com uma cópia da sessão. Ao fechar normalmente, o launcher sincroniza o progresso com a pasta global. Em **Configurações → Memory Card**, selecione **Cartão 1** ou **Cartão 2**. Use **← / →** para escolher a ação e **Enter** ou **A/X** para confirmar.

- **Exportar** gera `.mcd` (DuckStation, MemCard PRO, SD2PSX), `.mcr` (ePSXe, PCSX) ou `.srm` (RetroArch). É a imagem crua de 128 KB que esses aparelhos e emuladores leem.
- **Importar** aceita `.mcd`, `.mcr`, `.srm`, `.gme` (DexDrive) e `.vgs`; o cartão atual fica guardado em `data/memory_card` como `memcardN.antes-importar-...mcd`.
- **Formatar** zera o cartão escolhido para os três discos após confirmação e guarda uma cópia anterior em `data/memory_card`. Para formatar, feche o jogo e use a pasta padrão dos cartões.
- **Abrir pasta dos Memory Cards** abre diretamente a pasta global.
- **Pasta dos cartões** sincroniza com uma pasta sua (OneDrive, Dropbox ou a pasta de um emulador): antes de abrir o jogo o launcher traz o que mudou lá, e ao fechar leva o progresso. Se o cartão mudou nos dois lugares, ele pergunta qual manter e guarda o outro como backup.
- No PS1 ou PS2 de verdade, use um Memory Card com micro SD (MemCard PRO, SD2PSX) e o disco americano (SCUS-94194). Os estados rápidos F5/F6 não vão para outros aparelhos; só o save do Memory Card.

## Geração de quadros e HDR

Em **Tela e áudio**, marque **Jogar em tela cheia**. O jogo abre em tela cheia dentro do launcher, com a moldura lateral e o contador de FPS. O botão de menu e o painel somem após 10 segundos sem mexer o mouse e voltam quando o mouse se move. **Esc** volta para a janela com borda; **F11** alterna. No controle, **Select + Start** abre o menu da sessão: direcional ou analógico escolhe, **X/A** confirma, **Bolinha/B** ou **Start** volta. Funciona com qualquer controle que o Windows reconheça (Xbox, DualShock, DualSense e genéricos).

- **NVIDIA (RTX 40/50):** no NVIDIA App, em Elemento gráfico → Configurações do programa → gt-unified.exe (e gt-achievements.exe), deixe **Movimentação suave** (Smooth Motion) ligada. Para HDR, ligue **RTX HDR** (precisa de monitor HDR e do HDR ativado no Windows 11).
- **AMD (RX 6000 ou mais novas):** no AMD Software: Adrenalin, ative **AMD Fluid Motion Frames** para o gt-unified.exe (e o gt-achievements.exe). O VSync do jogo já fica desligado nesse modo, como o AFMF exige.
- **Qualquer placa com monitor HDR:** o **Auto HDR** do Windows 11 também funciona nesse modo.

Os vídeos (FMVs) passam pelo mesmo filtro de saída do jogo (FSR 1, CAS ou CRT) quando **Vídeos (FMV)**, em Tela e áudio, está em Suaves.
