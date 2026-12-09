# RayTuned for Windows

A desktop tuning program for Subarus, written fresh in C# (.NET 8, WPF). 
## Stages
1. **Tune editor**: done.
   - Open a ROM, and the matching definition is picked from your folders (EcuFlash or RomRaider).
   - Edit tables (grid, 3D graph, line chart) and switches.
   - Tools: set / add / % / nudge / interpolate / smooth / copy-paste / back to stock, with undo and redo.
   - Save a tune with checksums fixed — the factory ROM plus your changes, with no RayTuned marking of any kind
     written into the file (so a saved tune, and the ROM flashed from it, stays fully open with nothing to identify
     it). Keep your stock backup to return to factory; reopening a saved tune edits it in expert mode.
   - Rebuild the factory ROM from an older signed RayTune (tunes made before signing was removed).
   - ROMs: 2015–2018 WRX (2 MB), 2019–2021 WRX (2.5 MB) and FR-S / BRZ / 86 (1.25 MB). A ROM RayTuned
     doesn't have a stock fingerprint for (all 2.5 MB ones, for now) opens as "Unverified" and is edited in
     Expert Mode, like any unrecognised ROM.
2. **Connect and ROM backup**: done (read-only).
   - Adapters: Tactrix OpenPort 2.0 (J2534, auto-found in the Windows registry) and the OBDX Pro VX over its
     USB cable, driven in native **DVI** binary mode for fast logging (~25 Hz vs ~16 in ELM; found by its
     STM32 CDC port, VID 0x0483/PID 0x5740). Both hand over raw CAN; RayTuned does ISO-TP, SSM and OBD-II
     itself. (A simulator lives in Core for the test suite only, not in the app.)
   - Connect reads supported PIDs, VIN (→ 2015–2026 WRX detection), SSM ROM ID, cal ID and voltage.
   - Back up the ROM, read twice and compared, saved as a .bin. Nothing is written. A 2015–2021 WRX is read
     Jengacat's FastECU way — extended session, SecurityAccess unlock, UDS `0x23` ReadMemoryByAddress in
     1024-byte blocks (the path that works on this ECU); FR-S / BRZ / 86 fall back to plain SSM block reads.
3. **Live data and logging**: done.
   - Over the Tactrix cable (read-only). Standard OBD-II values plus Subaru SSM values (knock DAM,
     wastegate duty, target boost, cam timing…) read with the fast 0xA8 address command.
   - Pick what to watch; live gauge tiles update as you drive. SSM values appear when RayTuned knows
     the car's addresses (FA20DIT 2015–2021, standard set ROM-independent; boost block by cal ID).
   - "Start logging" writes a RomRaider-style CSV (`%AppData%\RayTuned\logs`) with a `.meta.json`
     (VIN, ROM ID, cal ID, columns), so Datazap / MegaLogViewer / Excel open it.
   - UDS logging too (read-only): Subaru RAM values over SUBUDS (`10 03` → `2C` define-by-address →
     `22` read), including **Feedback / Fine Knock Correction** that SSM can't reach. Addresses come from a
     RomRaider SUBUDS definition (`DIT_Logger_SUBUDS.xml`) in a definition folder, matched to the ECU's ID.
     Mode 22 (`ReadDataByIdentifier`) is also wired; the full 2022+ FA24 DID catalog is a later addition.
     Not yet checked on a live ECU.
4. **Log viewer and tuning help**: done (charts, map tracing, knock summary, MAF/fuel assistant), plus:
   - **Logging on the tune tables** (not a separate screen): open any table and shade it by logged data — a
     hit-count heatmap, or the per-cell average of a channel (AFR, timing, boost, knock…). Fill it live while
     connected, or "Load log…" to read a saved drive straight onto the map it belongs to.
   - **Review a log → intelligent analyzer** ("What RayTuned found"): one automatic pass over a log surfaces
     knock events, lean/rich spots at WOT, fuel trims out of range and boost over/undershoot, each tied to the
     table to change.
   - **Review a log → analysis views**: per-channel min/max/average/spread, a channel histogram, a two-channel
     scatter (with correlation r), and a whole-log correlation heatmap.
   - **Auto-tune a table**: turn a log into cell-by-cell changes for a fuel table (measured-vs-commanded AFR,
     or closed-loop trims) or a timing table (bake in the knock the ECU pulled). Changes are always shown
     before/after and capped per pass; nothing is written until you save a tune and review it. (The MAF-scaling
     auto-tune and virtual dyno are still there too.)
   - **Wideband AFR**, two sources (picked in the Live dock):
     - *ECU A/F sensor* — the default, logged over SUBUDS (or OBD-II PID 0x34), no extra hardware. The log
       roles read Subaru's own "A/F Sensor Lambda" / "Closed Loop Lambda" channels straight into the fuel tuner.
     - *External wideband controller* on a serial port, for dyno/bench work. A line-oriented ASCII decoder
       (unit-tested) handles the plain serial-out of AEM, 14Point7 and Zeitronix gauges — pick the controller,
       COM port and baud, and "Test" shows what it's sending. Innovate's binary MTS/ISP2 stream is listed but
       its decoder is held back until it can be checked against a real unit.
     - End-to-end: logging writes a RomRaider-style CSV (+ `.meta.json`) to `%AppData%\RayTuned\logs`, and the
       external wideband is saved as its own `Wideband AFR` column alongside the SUBUDS data. The fuel tuner
       prefers that wideband column over the ECU's own sensor wherever a log carries one.
   - **Log ↔ ROM match**: when you load a ROM to auto-tune a log, RayTuned warns if the log's recorded
     calibration ID (from its `.meta.json`) isn't this ROM's, so corrections never land on the wrong map.
5. **Flashing / write**: done (unlocked per the owner's decision, 2026-12-01), 2 MB (2015–2018) and
   2.5 MB (2019–2021) WRX. Technique: Jengacat's FastECU SH72543R/SH72544R CAN bootloader.
   - The real SH72543/SH72544 bootloader sequence: vendor session 0x43 → SecurityAccess unlock (16-round
     Feistel seed/key) → kernel session 0x42 → RequestDownload for the whole code region → erase →
     per-256-byte SubaruTransferRequest (0xB6) of SSM4-encrypted blocks → transfer exit → checksum verify.
   - Crypto verified against the bootloader's own vectors (SSM4 FF FF FF FF → 94 14 78 D7; Feistel
     11223344 → 58CA0642/A01E91C4/9E8313AC). Written fresh in C#.
   - Unlocked = no bench-test gate. Gates enforced by `EcuFlasher`: wired cable only (never Bluetooth),
     the ROM must have valid factory checksums for a supported calibration (foreign/other-tool and corrupt
     ROMs refused), SH72543/SH72544 signature confirmed at 0x6000, battery ≥ 12 V.
   - A stock backup is **not read by this app** — tuners get the owner's backup file from the RayTuned
     Android app, so step 1 loads that file (optional restore point) or can read from the car. When a backup
     is supplied it's validated. **Restore**: one click writes that backup straight back to the ECU
     (`EcuFlasher.RestoreAsync`) — the recovery after a bad or failed write.
   - NOT yet confirmed on a running ECU. `--flashdemo` opens the screen offline.

## Folders
- `src/RayTuned.Core`: everything that reads, checks and writes ROMs. No screens.
- `src/RayTuned.App`: the Windows program.
- `tests/RayTuned.Check`: checks the core against the real ROMs in `Documents\GT86 Files` (never bundled).
- `dist/RayTuned.exe`: the built program. One file; nothing else to install.

## Build
```
dotnet run --project tests/RayTuned.Check -c Release
dotnet publish src/RayTuned.App -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```
It's built as 32-bit (win-x86) on purpose: the Tactrix OpenPort 2.0 driver is a 32-bit DLL, and stage 2 needs to load it.

## Screens without clicking
`RayTuned.exe rom.bin --defs <folder> --table "<name>" --select r1,c1,r2,c2 --shot out.png` opens a ROM, picks a table,
saves a picture of the window and closes. `--defs` isn't saved to settings.
`RayTuned.exe --livedemo` opens the live-data screen against the built-in simulator (no car or cable), so the
gauges can be seen offline; add `--shot out.png` to render it and close.

Settings (definition folders, recent files, starred tables) live in `%AppData%\RayTuned\settings.json`.
