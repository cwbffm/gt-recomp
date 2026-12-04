# Gran Turismo Recompiled

[Português (Brasil)](README.md) · [English (US)](README.en.md) · [English (UK)](README.en-GB.md) · [Español](README.es.md) · [Deutsch](README.de.md) · **Français** · [Italiano](README.it.md)

**GT Recomp** réunit **Gran Turismo** et **Gran Turismo 2** (Arcade et Simulation) dans un seul lanceur Windows.

## Téléchargement

**[Télécharger GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [Toutes les versions](https://github.com/cwbffm/gt-recomp/releases)

Pour Windows 10 et 11. Choisissez l’installation standard ou le mode portable, puis sélectionnez votre propre [image disque compatible](packaging/windows/README.md).

## Langues du lanceur

Português (Brasil) · English (US) · English (UK) · Español · Deutsch · Français · Italiano

Ouvrez **À propos → Langue du lanceur** pour changer la langue de l’interface. La langue en jeu dépend du disque.

## Captures du lanceur

[Voir les captures dans les sept langues](docs/launcher-screenshots.md)

### Écran d’accueil

![Écran d’accueil](docs/images/localized/fr/home.jpg)

### Graphismes

![Graphismes](docs/images/localized/fr/graphics.jpg)

### Carte mémoire

![Carte mémoire](docs/images/localized/fr/memory-card.jpg)

## Détails techniques

### Disques compatibles

| Jeu | États-Unis (NTSC-U) | Europe (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulation | SCUS-94488 · v1.2 | SCES-12380 |

Le lanceur identifie les disques par leur code interne et accepte les images CHD, BIN, ISO brutes de 2352 octets par secteur et CUE à piste unique. [Formats de disque requis (portugais)](packaging/windows/README.md).

### Moteur et graphismes

- Les trois disques partagent le même moteur. L’édition américaine de GT1 associe le code recompilé à l’interpréteur. GT2 et les éditions PAL utilisent l’interpréteur par défaut.
- Le rendu peut s’effectuer sur le GPU ou le CPU, avec une résolution interne jusqu’à 8×, une correction géométrique PGXP, AMD FSR 1, CAS et un filtre CRT.
- Les éditions PAL tournent à 50 Hz. Le mode expérimental de course à 60 i/s est disponible pour les éditions américaines compatibles.
- Le lanceur prend en charge les manettes, les cartes mémoire, les sauvegardes instantanées et RetroAchievements pour les disques américains compatibles.

[Guide du lanceur (portugais)](docs/launcher-windows.md) · [Structure et compilation (portugais)](docs/estrutura.md) · [Licence](LICENSE)
