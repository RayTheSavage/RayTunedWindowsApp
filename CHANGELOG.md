# Changelog

## 0.1.0

The first version of the rebuilt RayTuned for Windows.

**Reading has worked on a real 2020 WRX. Writing isn't confirmed on a real car yet.** Both pass every check against simulated
ECUs. See [what's been proven](docs/supported-cars.md#whats-been-proven).

- **Editor:** tables by category and level, search, favorites, tabs and separate windows, 2D and 3D graphs, stock and difference
  views, compare and copy between ROMs, undo and redo, checksums fixed on save, and checks before a save.
- **Cars:** turbo and non-turbo Subarus from about 2011 on, and the FR-S, BRZ, 86 and GR86. 2022 and newer cars aren't written.
- **Live data:** the ECU's own values with knock correction, DAM and cam angles, standard OBD-II as a fallback, graphs, channel
  sets, a knock panel, alarms and serial widebands. The automatic set has what it takes to tune fuel, boost, timing and cams.
- **Logs:** nine automatic checks, charts, markers, estimated power, acceleration times, compare, scatter, statistics and math
  channels. Opens logs from RayTunes for Android, RomRaider and COBB,
  compressed ones (`.csv.gz`) included.
- **Logs on tables, and auto-tune** for MAF scaling and ignition timing.
- **AI helper:** ask an AI about your tune and logs in a chat beside them. It runs on Google Antigravity with your own account, reads the
  open tune, your logs and the history, and suggests changes for the 2015–2021 WRX. You review every table, within fixed limits. You can
  also connect an AI app you already use. Off until you turn it on.
- **Flash:** back up, check, test write, write, restore and recover.
- **Trouble codes:** read and clear stored, pending and permanent codes.
- **For testers:** a problem report that you read before you share it, a note on the Flash page when RayTuned hasn't written to that kind
  of ECU in a real car yet, and a notice when a new version is out. See [Testing RayTuned](docs/testing.md).
- **Privacy:** logs keep only the last six characters of the VIN.
- **History:** every version of every tune, car by car.
- **Cables:** OBDX Pro VX over USB, Tactrix OpenPort 2.0 and other 32-bit J2534 cables, and a simulator.
