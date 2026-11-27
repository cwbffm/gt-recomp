# Instalador do GT Recomp para Windows

O instalador em português inclui o launcher, os quatro motores, os componentes de vídeo, a ferramenta de disco e as licenças.

Requer Windows 10 ou Windows 11. A primeira versão aceita é o Windows 10 1507 (build 10240).

- **Instalação normal · usuário atual** usa `%LOCALAPPDATA%\GT Recomp` por padrão, com atalhos e desinstalador.
- **Instalação normal · todos os usuários** requer autorização do Windows e usa a pasta de programas do sistema por padrão. As contas locais compartilham os dados e discos dessa instalação.
- **Portátil** copie para uma pasta de sua escolha. O assistente usa `Documentos\GT Recomp Portable` por padrão e dispensa atalhos e desinstalador. Escolha o escopo de usuário atual caso queira usar o modo portátil sem elevação.

Depois de instalar, coloque suas imagens compatíveis na pasta game. O launcher identifica os discos pelo código interno (e pela revisão nos discos americanos), independentemente do nome do arquivo:

- Gran Turismo 1 — SCUS-94194, USA Rev 1
- Gran Turismo 2 — Arcade, SCUS-94455, USA v1.1
- Gran Turismo 2 — Simulação, SCUS-94488, USA v1.2
- Gran Turismo — SCES-00984, Europa (PAL)
- Gran Turismo 2 — Arcade, SCES-02380, Europa (PAL)
- Gran Turismo 2 — Simulação, SCES-12380, Europa (PAL)

A aba Sobre lista os códigos das duas regiões. Se ambas estiverem disponíveis para o mesmo jogo ou modo, o launcher pede a região ao iniciar. PAL roda a 50 Hz pelo interpretador, com estados rápidos separados e sem os patches americanos ou integração de conquistas nesta build.

Formatos: CHD de faixa MODE2_RAW única, BIN ou ISO com setores brutos de 2352 bytes, e CUE que referencia uma única faixa MODE2/2352. Coloque o CUE e o arquivo referenciado lado a lado. ISOs de 2048 bytes não preservam os setores originais com áudio XA.

Para importar pela tela inicial, escolha **Jogar** no GT1 ou selecione **Arcade** ou **Simulação** no GT2. Se faltar o disco correspondente, o launcher abre o seletor de arquivos. O rodapé mostra o progresso da cópia e confirma quando o disco foi reconhecido.

Os discos e a pasta data são preservados na atualização e na desinstalação.

Para gerar o instalador, use Inno Setup 6.7 com o argumento `/DSourceRoot` apontando para a pasta da build validada. O arquivo fica em `output`. O instalador precisa de uma credencial de assinatura de código confiável para comprovar a identidade do publicador no Windows. O SmartScreen também avalia a reputação do arquivo.

Teste executado nesta máquina: instalação em diretório isolado, atualização preservando um arquivo de teste em data e desinstalação preservando esse arquivo.
