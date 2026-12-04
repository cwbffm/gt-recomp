# Gran Turismo Recompiled

[Português (Brasil)](README.md) · [English (US)](README.en.md) · **English (UK)** · [Español](README.es.md) · [Deutsch](README.de.md) · [Français](README.fr.md) · [Italiano](README.it.md)

**GT Recomp** brings **Gran Turismo** and **Gran Turismo 2** (Arcade and Simulation) together in a single Windows launcher.

## Download

**[Download GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [All releases](https://github.com/cwbffm/gt-recomp/releases)

For Windows 10 and 11. Choose a standard installation or portable mode, then select your own [compatible disc image](packaging/windows/README.md).

## Launcher languages

**Português (Brasil)** · **English (US)** · **English (UK)** · **Español** · **Deutsch** · **Français** · **Italiano**

Open **About → Launcher language** to change the interface language. The in-game language depends on the disc you use.

## Launcher screenshots

[View screenshots in all seven languages](docs/launcher-screenshots.md)

### Home screen

![GT Recomp home screen](docs/images/localized/en-GB/home.jpg)

### Graphics

![GT Recomp graphics settings](docs/images/localized/en-GB/graphics.jpg)

### Memory Card

![GT Recomp Memory Card settings](docs/images/localized/en-GB/memory-card.jpg)

## Technical details

### Supported discs

| Game | US (NTSC-U) | Europe (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulation | SCUS-94488 · v1.2 | SCES-12380 |

The launcher identifies discs by their internal serial number and accepts CHD, BIN, raw 2352-byte ISO and single-track CUE images. See the [disc format requirements (Portuguese)](packaging/windows/README.md).

### Runtime and graphics

- All three discs share one runtime. The US edition of GT1 combines recompiled code with the interpreter. GT2 and the PAL editions use the interpreter by default.
- Rendering can run on the GPU or CPU, with up to 8× internal resolution, PGXP geometry correction, AMD FSR 1, CAS and a CRT filter.
- PAL editions run at 50 Hz. The experimental 60 fps race option is available for compatible US editions.
- The launcher supports controllers, Memory Cards, save states and RetroAchievements integration for compatible US discs.

[Launcher guide (Portuguese)](docs/launcher-windows.md) · [Source layout and builds (Portuguese)](docs/estrutura.md) · [Licence](LICENSE)
