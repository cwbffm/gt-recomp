# Gran Turismo Recompiled

[Português (Brasil)](README.md) · [English (US)](README.en.md) · [English (UK)](README.en-GB.md) · [Español](README.es.md) · [Deutsch](README.de.md) · [Français](README.fr.md) · **Italiano**

**GT Recomp** riunisce **Gran Turismo** e **Gran Turismo 2** (Arcade e Simulazione) in un unico launcher per Windows.

## Download

**[Scarica GT Recomp 1.0.2 (.exe)](https://github.com/cwbffm/gt-recomp/releases/download/v1.0.2/GT-Recomp-Setup-1.0.2.exe)** · [Tutte le versioni](https://github.com/cwbffm/gt-recomp/releases)

Per Windows 10 e 11. Scegli l’installazione standard o la modalità portatile, quindi seleziona la tua [immagine disco compatibile](packaging/windows/README.md).

## Lingue del launcher

Português (Brasil) · English (US) · English (UK) · Español · Deutsch · Français · Italiano

Apri **Informazioni → Lingua del launcher** per cambiare la lingua dell’interfaccia. La lingua del gioco dipende dal disco.

## Schermate del launcher

[Guarda le schermate in tutte e sette le lingue](docs/launcher-screenshots.md)

### Schermata iniziale

![Schermata iniziale](docs/images/localized/it/home.jpg)

### Grafica

![Grafica](docs/images/localized/it/graphics.jpg)

### Memory Card

![Memory Card](docs/images/localized/it/memory-card.jpg)

## Dettagli tecnici

### Dischi supportati

| Gioco | USA (NTSC-U) | Europa (PAL) |
|---|---|---|
| Gran Turismo | SCUS-94194 · Rev 1 | SCES-00984 |
| Gran Turismo 2 — Arcade | SCUS-94455 · v1.1 | SCES-02380 |
| Gran Turismo 2 — Simulazione | SCUS-94488 · v1.2 | SCES-12380 |

Il launcher identifica i dischi dal codice interno e accetta immagini CHD, BIN, ISO grezze da 2352 byte per settore e CUE a traccia singola. [Requisiti dei formati disco (portoghese)](packaging/windows/README.md).

### Motore e grafica

- I tre dischi condividono lo stesso motore. L’edizione statunitense di GT1 combina codice ricompilato e interprete. GT2 e le edizioni PAL usano l’interprete per impostazione predefinita.
- Il rendering può essere eseguito su GPU o CPU, con risoluzione interna fino a 8×, correzione geometrica PGXP, AMD FSR 1, CAS e filtro CRT.
- Le edizioni PAL funzionano a 50 Hz. La modalità sperimentale a 60 fps in gara è disponibile per le edizioni statunitensi compatibili.
- Il launcher supporta controller, Memory Card, stati di salvataggio e RetroAchievements per i dischi statunitensi compatibili.

[Guida al launcher (portoghese)](docs/launcher-windows.md) · [Struttura e compilazione (portoghese)](docs/estrutura.md) · [Licenza](LICENSE)
