# Gran Turismo Recompiled

[Português (Brasil)](README.md) · [English (US)](README.en.md) · [English (UK)](README.en-GB.md) · **Español** · [Deutsch](README.de.md) · [Français](README.fr.md) · [Italiano](README.it.md)

**GT Recomp** reúne **Gran Turismo** y **Gran Turismo 2** (Arcade y Simulación) en un único lanzador para Windows.

## Descarga

**[Descargar GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [Todas las versiones](https://github.com/cwbffm/gt-recomp/releases)

Para Windows 10 y 11. Elige la instalación normal o el modo portátil y selecciona tu propia [imagen de disco compatible](packaging/windows/README.md).

## Idiomas del lanzador

Português (Brasil) · English (US) · English (UK) · Español · Deutsch · Français · Italiano

Abre **Acerca de → Idioma del lanzador** para cambiar el idioma de la interfaz. El idioma del juego depende del disco.

## Capturas del lanzador

[Ver capturas en los siete idiomas](docs/launcher-screenshots.md)

### Pantalla de inicio

![Pantalla de inicio](docs/images/localized/es/home.jpg)

### Gráficos

![Gráficos](docs/images/localized/es/graphics.jpg)

### Tarjeta de memoria

![Tarjeta de memoria](docs/images/localized/es/memory-card.jpg)

## Detalles técnicos

### Discos compatibles

| Juego | EE. UU. (NTSC-U) | Europa (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulación | SCUS-94488 · v1.2 | SCES-12380 |

El lanzador identifica el disco por su código interno y admite CHD, BIN, ISO sin procesar de 2352 bytes por sector y CUE de una sola pista. [Requisitos de formato (portugués)](packaging/windows/README.md).

### Motor y gráficos

- Los tres discos comparten el mismo motor. La edición estadounidense de GT1 combina código recompilado con el intérprete. GT2 y las ediciones PAL usan el intérprete de forma predeterminada.
- La GPU o la CPU pueden renderizar con una resolución interna de hasta 8×, corrección geométrica PGXP, AMD FSR 1, CAS y un filtro CRT.
- Las ediciones PAL funcionan a 50 Hz. Las ediciones estadounidenses compatibles ofrecen un modo experimental de carreras a 60 fps.
- El lanzador admite mandos, tarjetas de memoria, estados guardados y RetroAchievements en discos estadounidenses compatibles.

[Guía del lanzador (portugués)](docs/launcher-windows.md) · [Estructura y compilación (portugués)](docs/estrutura.md) · [Licencia](LICENSE)
