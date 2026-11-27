# Estrutura do GT Recomp

- A raiz contém o motor compartilhado e preserva o histórico do projeto original. O código do motor fica em runtime, o tradutor em gen e as ferramentas em tools.
- launcher/windows contém o launcher WinForms e a arte usada na compilação.
- packaging/windows contém o script do instalador.
- local/toolchain contém as ferramentas de compilação locais e fica fora do Git.
- data contém os dados locais do motor, incluindo arquivos extraídos dos discos. Fica fora do Git.
- build e launcher/windows/launcher-build recebem os binários compilados.

## Windows

A partir da raiz, use .\build.ps1 para o motor padrão x64. Use -Architecture x86 para 32 bits e -Achievements para o motor com RetroAchievements. A compilação usa a cópia local do LLVM-MinGW, CMake, Ninja e SDL em local/toolchain. Os dados dos discos compatíveis devem estar preparados em data.

Use .\launcher\windows\compilar-launcher.ps1 -BuildOnly para compilar apenas a interface. Para instalar, informe -InstallDir com o caminho da instalação existente.

### Teste rápido de disco

Use `tools/test.ps1 -Disc <imagem>` para rodar 300 quadros em uma pasta temporária isolada. Acrescente `-IdentifyOnly` para verificar apenas o disco. Use `-ExpectedDiscCode` junto com `-IdentifyOnly` para exigir a edição correta. Os códigos são 10, 11 e 12 para GT1, GT2 Arcade e GT2 Simulação USA e 20, 21 e 22 para os discos PAL equivalentes. Use `-Runtime <executável>` para testar outra build, incluindo x86. O teste usa áudio simulado e renderização por CPU.

## Linux e macOS

Use o mesmo repositório Git nos três sistemas. O código do motor permanece compartilhado; cada plataforma gera seus próprios binários e pacote.

| Sistema | Interface | Empacotamento | Formato previsto |
| --- | --- | --- | --- |
| Windows | [WinForms](../launcher/windows) | [packaging/windows](../packaging/windows) | Instalador .exe |
| Linux | [Launcher multiplataforma](../launcher/desktop) | [packaging/linux](../packaging/linux) | .tar.gz para testes, AppImage para distribuição |
| macOS | [Launcher multiplataforma](../launcher/desktop) | [packaging/macos](../packaging/macos) | .app dentro de .dmg |

No Linux, clone o repositório e valide o motor em Linux x64. No macOS, clone o mesmo repositório e valide em Apple Silicon. Prepare as dependências e os dados locais em cada máquina. O Windows já tem compilação verificada na pasta central; o porte do motor e a interface multiplataforma ainda precisam ser implementados e testados.
