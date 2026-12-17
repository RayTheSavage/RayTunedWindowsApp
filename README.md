# RayTuned for Windows

A free, open desktop tuning program for Subarus, written fresh in C# (.NET 8, WPF). No license key, no
sign-in, no phone-home. You open a ROM, edit it against open definitions, log your car, and — on the
supported ECUs — read and write it over a cable. Tunes it saves carry **no RayTuned marking of any kind**,
so a saved ROM (and the ROM flashed from it) stays fully open, with nothing in it to identify the tool.

It stands on the open-source work of others — see **Credits** at the bottom.

## Cars it knows

| Car | ECU | ROM | Edit | Log | Back up | Flash |
|-----|-----|-----|:---:|:---:|:---:|:---:|
| 2015–2018 WRX (FA20DIT) | Hitachi SH72543 | 2 MB | ✓ | ✓ | ✓ | ✓ |
| 2019–2021 WRX (FA20DIT) | Hitachi SH72544 | 2.5 MB | ✓ | ✓ | ✓ | ✓ (bench testing) |
| FR-S / BRZ / 86 2017–2020 (FA20 H4 NA) | Denso SH72531 | 1.25 MB | ✓ | ✓ | ✓ | engine only, not yet enabled |
| 2022+ WRX (FA24DIT) | — | — | ✓ | ✓ (OBD-II + SSM) | — | — |

Any other car logs over standard OBD-II (plus Subaru SSM where RayTuned knows the addresses). A ROM with no
stock fingerprint opens as **Unverified** and is edited in Expert Mode, like any unrecognised ROM.

## What it does

### Tune editor
- Open a ROM; the matching definition is picked from your folders, **EcuFlash or RomRaider** format.
- Edit tables (grid, 3D graph, line chart) and switches. Tools: set / add / % / nudge / interpolate / smooth /
  copy-paste / back to stock, with undo and redo.
- Save a tune with checksums fixed — the factory ROM plus your changes, nothing added to identify it. Keep
  your stock backup to return to factory; reopening a saved tune edits it in Expert Mode.
- **Definitions updater** (Start screen): downloads the latest open definitions straight from Jengacat's
  repos — `subaru-dit-defs` for the WRX and `subaru-h4na-defs` for the FR-S / BRZ / 86 — and splits the
  RomRaider platform files into per-calibration defs so your ROM is recognised.
- Navigation is tuning-first: a category tree of the ROM's tables with a ROM-details panel, not a wall of
  screens.

### Connect and back up (read-only)
- Adapters: **Tactrix OpenPort 2.0** (J2534, auto-found in the Windows registry) and the **OBDX Pro VX** over
  USB, driven in native **DVI** binary mode for fast logging (~25 Hz). Both hand over raw CAN; RayTuned does
  ISO-TP, SSM and OBD-II itself.
- Connect reads supported PIDs, VIN (→ car detection), SSM ROM ID, cal ID and voltage.
- Back up the ROM, saved as a `.bin`; nothing is written. The read path matches the ECU:
  - **WRX** — Jengacat's FastECU way: extended session, SecurityAccess unlock, UDS `0x23` ReadMemoryByAddress
    in **4,080-byte blocks** (the most one ISO-TP answer carries — 4× fewer requests than 1 KB), stepping down
    to 1 KB and 128 B by itself if a cable drops the long bursts. One pass, then the image's own factory
    checksum and markers vouch for it; only a ROM whose checksum doesn't add up is read a second time and
    compared.
  - **FR-S / BRZ / 86** — over the Denso **on-board kernel** (connect → SecurityAccess → jump to the kernel →
    `0xB7` page dump → decrypt), the way FastECU reads it. No external kernel binary is needed.

### Live data and logging (read-only)
- Standard OBD-II values plus Subaru **SSM** values (knock DAM, wastegate duty, target boost, cam timing…)
  over the fast `0xA8` address command. Pick what to watch; gauge tiles update as you drive.
- **Start logging** writes a RomRaider-style CSV to `%AppData%\RayTuned\logs` with a `.meta.json`
  (VIN, ROM ID, cal ID, columns), so Datazap / MegaLogViewer / Excel open it.
- **SUBUDS** logging too: Subaru RAM values (`10 03` → define-by-address → read), including Feedback / Fine
  Knock Correction that SSM can't reach. Addresses come from a RomRaider SUBUDS definition matched to the
  ECU's ID — the turbo WRX (`DIT`) and the NA FR-S / BRZ / 86 (`H4NA`, whose values are 4-byte floats) are
  both built in.
- **Fast logging (2015–2021 WRX)**: instead of one `0x22` request per sample (~25 Hz), the ECU is told to
  *push* the five most important RAM windows by itself every 10 ms with UDS `0x2A` (after the read-only
  SecurityAccess level 5 — never the programming session, never flash). Everything else (temperatures, trims,
  OBD-II, SSM) refreshes in the background over `0x22` at ~20 Hz. Rows are written when a value changes (the
  stock ECU only refreshes its RAM ~25 Hz), with 10 ms timestamps and a 500 ms heartbeat. Works over the OBDX
  Pro VX (DVI) and the Tactrix; if the ECU refuses, logging falls back to plain `0x22` on its own, and a brief
  interruption retries after 3 s. Connect asks UDS `22 F182` before SSM, so a 2019+ ECU no longer waits out
  SSM timeouts. *Built from the measurements on a real 2020 WRX; the desktop port is checked against a
  simulated ECU, not yet in the car.*

### Log viewer and tuning help
- **Logging on the tune tables** — open any table and shade it by logged data: a hit-count heatmap, or the
  per-cell average of a channel (AFR, timing, boost, knock…). Fill it live while connected, or load a saved
  drive straight onto the map it belongs to.
- **Auto-tune, as an overlay on the table** (one path, not a separate screen): turn a log into cell-by-cell
  suggestions — a fuel table from measured-vs-commanded AFR (confidence-weighted by how many samples hit each
  cell) or closed-loop trims, a MAF curve from the same data, or a timing table that bakes in the knock the
  ECU pulled. Every change is shown old→new and applied per-cell, per-selection, or for everything above a
  confidence you set. Nothing is written until you save a tune and review it.
- **"What RayTuned found"** — one automatic pass over a log surfaces knock events, lean/rich spots at WOT,
  fuel trims out of range and boost over/undershoot, each tied to the table to change.
- **Analysis views** — per-channel min/max/average/spread, a channel histogram, a two-channel scatter (with
  correlation r), a whole-log correlation heatmap, and a virtual dyno.
- **Wideband AFR**, two sources (picked in the Live dock): the ECU's own A/F sensor (default, over SUBUDS or
  OBD-II PID `0x34`, no extra hardware), or an external controller on a serial port (a unit-tested ASCII
  decoder for AEM, 14Point7 and Zeitronix). The fuel tuner prefers a logged wideband column over the ECU's
  sensor wherever a log carries one.
- **Log ↔ ROM match** — loading a ROM to auto-tune a log warns if the log's recorded calibration (from its
  `.meta.json`) isn't this ROM's, so corrections never land on the wrong map.

### Flashing / write
- **WRX (2015–2021), done** and unlocked (no bench-test gate). Technique: Jengacat's FastECU SH72543/SH72544
  CAN bootloader — vendor session `0x43` → SecurityAccess (16-round Feistel seed/key) → kernel session `0x42`
  (the bench way; if the ECU refuses it, FastECU's **in-car way**: quiet the car's other modules with the
  dealer tool's broadcast frames, `10 03` → key → `10 02` → 900 ms, and always wake them again afterwards)
  → RequestDownload the code region → erase → per-256-byte SubaruTransferRequest (`0xB6`) of SSM4-encrypted
  blocks → transfer exit → the kernel's own checksum verify (`31 01 02 02 01`, retried for a flaky link, but
  stopping at once on NRC `0x22` — the written flash doesn't add up, which no retry can change). Crypto verified against the bootloader's own test vectors.
  Gates enforced by `EcuFlasher`: wired cable only (never Bluetooth), valid factory checksums for a supported
  calibration (foreign / other-tool / corrupt ROMs refused), the SH72543/SH72544 signature confirmed, battery
  ≥ 12 V, **engine off** (OBD-II RPM must read 0). **Restore** writes a loaded backup straight back — the
  recovery after a bad write. **Boot-loop recovery**: an ECU an interrupted write left in its flash kernel
  answers no normal connect, so *Recover a stuck ECU* opens the cable without identifying the car, probes a
  bare RequestDownload (`74 20` = kernel alive; a healthy ECU refuses it and is left alone) and writes the
  saved stock backup back (complete, valid factory checksums). *Not yet confirmed on a running ECU;
  `--flashdemo` opens the screen offline.*
- **FR-S / BRZ / 86 (Denso SH72531)** — the read + write **engine** is ported from FastECU (on-board kernel;
  seed/key and payload cipher unit-tested). The **read (backup) is wired and usable today**; the **write is
  not enabled** — the write code is complete and guardrailed (refuses anything but a 1.25 MB image with a
  valid `subarudbw` checksum over a cable, never touches the boot area below `0x8000`) but is deliberately not
  connected to any button until it's byte-compared against FastECU on a bench. The flash screen shows this
  and keeps write/restore off for these cars.

## Build
```
dotnet run --project tests/RayTuned.Check -c Release
dotnet publish src/RayTuned.App -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```
It's built as 32-bit (**win-x86**) on purpose: the Tactrix OpenPort 2.0 driver is a 32-bit DLL and the app
has to load it. The result is one self-contained `dist\RayTuned.exe` — nothing else to install.

## Running without clicking
- `RayTuned.exe rom.bin --defs <folder> --table "<name>" --select r1,c1,r2,c2 --shot out.png` — opens a ROM,
  picks a table, saves a picture of the window and closes (`--defs` isn't saved to settings).
- `RayTuned.exe --livedemo [--shot out.png]` — the live-data screen against the built-in simulator (no car).
- `RayTuned.exe --flashdemo [--shot out.png]` — the flash screen offline.

## Folders
- `src/RayTuned.Core` — everything that reads, checks, logs, backs up and writes ROMs. No screens.
- `src/RayTuned.App` — the Windows program.
- `tests/RayTuned.Check` — checks the core against the real ROMs in `Documents\GT86 Files` (never bundled).
- `dist/RayTuned.exe` — the built program.

Settings (definition folders, recent files, starred tables) and logs live under `%AppData%\RayTuned`.

## Credits
RayTuned is original C#, but it would not exist without:
- **Jengacat / FastECU** — the read/flash techniques and bootloader sequences for both the Hitachi WRX and
  the Denso SH72531, and the `subaru-dit-defs` / `subaru-h4na-defs` definitions and SUBUDS loggers.
- **RomRaider** and the **EcuFlash** definition format — the open map definitions RayTuned reads.

Licensed under the **GNU GPL v3** (see `LICENSE`), the same license as the projects above.

> Tuning changes how your engine runs. Read, back up, and understand what you're changing before you write
> anything. Use it at your own risk.
