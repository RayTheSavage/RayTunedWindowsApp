# Changelog

## Next version

- **Launch control** for the 2015–2021 WRX with a manual gearbox, on [16 calibrations](docs/launch-control.md#which-cars): pick the launch
  rpm as you turn it on under **ROM features**, with flat-foot shift if you want it. See [Launch control](docs/launch-control.md).
- **Rolling launch** for the same cars: in gear, hold cruise Cancel and floor it to build boost, then let go. Launch control that
  builds boost and flat-foot shift come with it. See [Rolling launch](docs/rolling-launch.md).
- **Map switching** for the same cars: four maps in one ROM, or two on the 2015–2018 WRX, changed with the cruise Cancel button, plus launch
  control that builds boost, flat-foot shift, and rolling launch if you want it. It starts on map 1, or on the last map used if you tick
  that. See [Map switching and launch control](docs/map-switching.md).
- **Boost by gear** for every 2015–2021 WRX with a manual gearbox. It uses the ECU's own torque limit for each gear, a
  table Jengacat found, and says what boost each gear gets. No code is added. See
  [Boost by gear](docs/boost-by-gear.md).
- Graphs of a table whose rows have names, like the gears, show the names instead of counting them.
- The code that launch control, rolling launch and map switching add sleeps while the engine is off, so a fault in it shouldn't stop you from writing another ROM.
- A ROM has launch control, rolling launch or map switching, one at a time, so they can't get in each other's way. Boost by gear goes with
  any of them. **Rolling launch with its launch control, and map switching, have worked on one 2020 WRX** (`LF9G002T`).
  On every other calibration, and for launch control by itself and boost by gear on all of them, they've only run in an emulator so far.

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
