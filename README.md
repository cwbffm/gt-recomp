# Gran Turismo Recompiled

**Português (Brasil)** · [English (US)](README.en.md) · [English (UK)](README.en-GB.md) · [Español](README.es.md) · [Deutsch](README.de.md) · [Français](README.fr.md) · [Italiano](README.it.md)

O **GT Recomp** reúne **Gran Turismo** e **Gran Turismo 2**, nos modos Arcade e Simulação, em um único launcher para Windows.

## Download

**[Baixar GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [Ver todas as versões](https://github.com/cwbffm/gt-recomp/releases)

Para Windows 10 e 11. Você pode instalar ou usar o modo portátil. Ao abrir o launcher, selecione sua própria [imagem de disco compatível](packaging/windows/README.md).

## Idiomas do launcher

**Português (Brasil)** · **English (US)** · **English (UK)** · **Español** · **Deutsch** · **Français** · **Italiano**

Abra **Sobre → Idioma do launcher** para trocar o idioma da interface. O idioma dentro do jogo depende do disco usado.

## Capturas do launcher

[Ver capturas nos sete idiomas](docs/launcher-screenshots.md)

### Tela inicial

![Tela inicial do GT Recomp](docs/images/localized/pt-BR/home.jpg)

### Gráficos

![Configurações gráficas do GT Recomp](docs/images/localized/pt-BR/graphics.jpg)

### Memory Card

![Configurações de Memory Card do GT Recomp](docs/images/localized/pt-BR/memory-card.jpg)

## Detalhes técnicos

### Discos compatíveis

| Jogo | EUA (NTSC-U) | Europa (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulação | SCUS-94488 · v1.2 | SCES-12380 |

O launcher identifica os discos pelo código interno e aceita CHD, BIN, ISO bruto de 2352 bytes e CUE de faixa única. Consulte os [requisitos dos formatos](packaging/windows/README.md#instalador-do-gt-recomp-para-windows).

### Motor e gráficos

- Os três discos usam o mesmo motor de jogo. O GT1 americano combina código recompilado com o interpretador. O GT2 e as edições PAL usam o interpretador por padrão.
- O desenho pode usar a GPU ou a CPU, com escala interna de até 8×, PGXP para correção geométrica, AMD FSR 1, CAS e filtro CRT.
- As versões PAL rodam a 50 Hz. A opção experimental de corridas a 60 fps está disponível nas versões americanas compatíveis.
- O launcher oferece suporte a controles, Memory Cards, estados rápidos e integração com RetroAchievements nos discos americanos compatíveis.


[Guia do launcher](docs/launcher-windows.md) · [Estrutura e compilação](docs/estrutura.md) · [Licença](LICENSE)
