# Gran Turismo Recompiled

[Português (Brasil)](README.md) · [English (US)](README.en.md) · [English (UK)](README.en-GB.md) · [Español](README.es.md) · **Deutsch** · [Français](README.fr.md) · [Italiano](README.it.md)

**GT Recomp** vereint **Gran Turismo** und **Gran Turismo 2** (Arcade und Simulation) in einem Windows-Launcher.

## Download

**[Herunterladen GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [Alle Versionen](https://github.com/cwbffm/gt-recomp/releases)

Für Windows 10 und 11. Wähle die Standardinstallation oder den portablen Modus und dann dein eigenes [kompatibles Disc-Abbild](packaging/windows/README.md).

## Sprachen des Launchers

Português (Brasil) · English (US) · English (UK) · Español · Deutsch · Français · Italiano

Öffne **Über → Sprache der Oberfläche**, um die Sprache zu ändern. Die Sprache im Spiel hängt von der Disc ab.

## Screenshots des Launchers

[Screenshots in allen sieben Sprachen](docs/launcher-screenshots.md)

### Startbildschirm

![Startbildschirm](docs/images/localized/de/home.jpg)

### Grafik

![Grafik](docs/images/localized/de/graphics.jpg)

### Memory Card

![Memory Card](docs/images/localized/de/memory-card.jpg)

## Technische Details

### Unterstützte Discs

| Spiel | USA (NTSC-U) | Europa (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulation | SCUS-94488 · v1.2 | SCES-12380 |

Der Launcher erkennt Discs anhand ihrer internen Kennung und unterstützt CHD, BIN, Raw-ISO mit 2352 Byte pro Sektor sowie CUE mit einer Spur. [Anforderungen an Disc-Abbilder (Portugiesisch)](packaging/windows/README.md).

### Laufzeit und Grafik

- Alle drei Discs nutzen dieselbe Laufzeit. Die US-Version von GT1 kombiniert rekompilierten Code mit dem Interpreter. GT2 und die PAL-Versionen verwenden standardmäßig den Interpreter.
- GPU oder CPU übernehmen das Rendern. Verfügbar sind bis zu 8× interne Auflösung, PGXP-Geometriekorrektur, AMD FSR 1, CAS und ein CRT-Filter.
- PAL-Versionen laufen mit 50 Hz. Für kompatible US-Versionen gibt es einen experimentellen Rennmodus mit 60 fps.
- Der Launcher unterstützt Controller, Memory Cards, Speicherstände und RetroAchievements für kompatible US-Discs.

[Launcher-Anleitung (Portugiesisch)](docs/launcher-windows.md) · [Quellstruktur und Builds (Portugiesisch)](docs/estrutura.md) · [Lizenz](LICENSE)
