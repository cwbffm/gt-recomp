# Pacote macOS

Primeiro alvo: Apple Silicon (arm64). Compile e teste no macOS. A configuração do motor precisa prever a diferença entre Mach-O e o código ARM64 ELF existente.

- Primeiro artefato: aplicativo GT Recomp.app com a interface, o motor e os recursos.
- Formato pretendido para distribuição: .dmg com o aplicativo. A publicação deve prever assinatura e notarização.
- Saída local: packaging/macos/output.

O pacote leva os componentes do GT Recomp. Imagens CHD e dados pessoais ficam fora dele.
