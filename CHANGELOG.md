# Changelog

## Not released yet

- **Pops and bangs** for the 2015–2021 WRX with a manual gearbox, on [16 calibrations](docs/launch-control.md#which-cars): pops from the
  exhaust when you lift off the gas. Pick **Off**, **Mild**, **Medium**, **Loud** or **Extreme** under **ROM features**. It adds no code, only
  numbers in factory tables, and goes with all the others. **It's hard on the catalytic converter, the turbo and the exhaust valves**, the louder
  levels most of all. It has only run in an emulator so far, never on a car. See [Pops and bangs](docs/pops-and-bangs.md).
- **DAM warning light** for the 2015–2021 WRX with a manual gearbox, on [16 calibrations](docs/launch-control.md#which-cars): the check
  engine light flashes while DAM is under 1.00, and three times after each start so you can see that it works. Turn it on under
  **ROM features**. It goes with all the others. **DAM Initial Value has to be 1, or the light flashes on every drive until DAM climbs there**,
  and RayTuned tells you if it isn't. It has run on one 2020 WRX (`LF9G002T`) for a few days, and the light flashed after a start. Low DAM hasn't
  flashed it in a car yet. On the other calibrations it has only run in an emulator. See [DAM warning light](docs/dam-warning-light.md).
- **Pops and bangs and the DAM warning light also work with a CVT**, on [ten calibrations](docs/supported-cars.md#rom-features-with-a-cvt) of the 2015–2021 WRX and the
  2016–2018 Forester XT. That's emulator only, and the transmission's own computer isn't in the emulator.
- **Map switching and flex fuel with a CVT**, on the same ten: four maps on the 2019–2021 WRX and two on the others, changed with cruise
  Cancel while stopped. There's no launch control, rolling launch or flat-foot shift, because those need a clutch. Flex fuel takes a 0–5 V
  sensor there, not a CAN box, because the ECU needs that place for the CVT. **Emulator only, never on a car with a CVT.** See
  [With a CVT](docs/map-switching.md#with-a-cvt).
- **ROM features for the 2013–2020 BRZ, FR-S and 86**, on [eleven US calibrations](docs/brz-frs-86.md#which-cars): map switching with four
  maps, flex fuel, pops and bangs, and the IAM warning light (their name for DAM), plus launch control and flat-foot shift with a manual. The engine can start on the last map
  used, and with a manual a phone can set each map's launch rpm, if you tick those.
  Flex fuel takes a CAN box, which costs no sensor, or a 0–5 V sensor on the EVAP pressure sensor wire, which ends the ECU's fuel tank leak test.
  It corrects the port and the direct injectors together.
  **Emulator only, never on a car**, and writing these cars hasn't been tried on a real one either. See
  [ROM features on a BRZ, FR-S or 86](docs/brz-frs-86.md).
- **Live data and logs never use another car's addresses.** When the logger definitions didn't list an ECU's ID, RayTuned went by the most
  similar one, and could show wrong knock or timing without saying so. That could happen with a calibration that isn't in the definitions, and
  with some tunes, because they change the ID. Now it goes by the calibration, and the live screen says so. If it can't be sure, it reads the
  standard OBD-II values. The table of ECU IDs behind it covers 213 of the 292 older turbo calibrations. **Some tuned cars with one of the other 79
  that showed knock before won't until it's added.** The 2020 WRX (`LF9G002T`) was right all along, and still is.
- **Eight more manual WRX calibrations have the ROM features**: launch control, rolling launch, map switching, boost by gear, pops and bangs and the
  DAM warning light. They're the US `LF75400S`, `LF75402S` and `LF75403S` (2015), `LF75402H` (2016), `LF79101P` (2017), `LF9C101P` (2018) and
  `LF9G001T` (2020), and `LF75301K` (2016) from Singapore. Each runs the same program as one that had them already. Flex fuel is left out of these
  eight for now. **Emulator only, never on a car.**
- **Target boost and wastegate duty on the 2017 and 2018 WRX** came from a place 2 bytes off, on a car that isn't in the logger definitions. A car
  that is, which is nearly every one, was right all along.
- **A car that doesn't report its calibration can be read and written.** RayTuned finds it by its ECU ID instead, and the **Flash** page says so.
  Before, it tried an older way of reading that some ECUs refuse. A tune changes the ID, so this works while the ECU has a factory one. If
  RayTuned can't place the ID either, the message now has it, so that car can be added. **Tested on a pretend ECU, not on a car.**
- **A VIN of all zeros counts as no VIN.** The car was shown as another make, and every car like it would have shared one tune history.
- **Whole 4 MB files of the 2022+ WRX open**, and of the 2023+ Ascent, Legacy XT and Outback XT. Before, only the 4,032 KB kind did. The extra
  64 KB at the front is kept as it was, and a tune is saved at the size its file was opened. These ROMs show their calibration now too, which
  they didn't at either size. RayTuned still doesn't read or write these cars.
- **ROM files of the 2022+ BRZ and GR86 open.** They're a little smaller than RayTuned expected, and the factory leaves a second checksum blank on these
  cars that RayTuned took for damage. That would also have made it read the car twice, and call the ROM damaged. RayTuned still doesn't write to these cars.
- **More ROM files of the 2017–2021 non-turbo Impreza, XV, Crosstrek, Forester and Legacy open**, in [four other sizes](docs/supported-cars.md). A tune is saved
  at the size its file was opened. Checked with 234 real files, together with the BRZ's.
- **The 2019–2021 Ascent can be written.** The list said so before, but RayTuned couldn't find the calibration in these ROMs, so it refused them all.
  The flashing code from eight real Ascent ROMs took the write in an emulator, and each ROM started afterward. **It hasn't been tried on a real Ascent**,
  and the **Flash** page says so. Do a test write first.
- **The 2020–2021 Legacy XT and Outback XT are "not yet" for writing.** The list said they worked, and that was wrong: their ECU has to be written a different
  way. RayTuned refused their ROMs before as well, but now it says why. They can still be edited, logged and read.
- **A WRX's file is never written to an Ascent, or the other way around.** They're the same size, so RayTuned only asked if you were sure. In the emulator, the
  ECU takes the wrong one, its checksum is right, and then it doesn't start.

## 0.2.1

- **Auto-tune on a timing table stops at the lowest value the table can hold.** It could suggest less than that, and then **Apply all** refused
  and changed nothing. It also says when the table can't go low enough to cover the knock in the log.

## 0.2.0

- **Writing has worked on a real car**, a 2020 WRX, with an OBDX Pro VX over USB. The Flash page no longer shows its amber note for the
  2019–2021 WRX. It still does for every other kind of ECU. See [what's been proven](docs/supported-cars.md#whats-been-proven).
- **Launch control** for the 2015–2021 WRX with a manual gearbox, on [16 calibrations](docs/launch-control.md#which-cars): pick the launch
  rpm as you turn it on under **ROM features**, with flat-foot shift if you want it. See [Launch control](docs/launch-control.md).
- **Rolling launch** for the same cars: in gear, hold cruise Cancel and floor it to build boost, then let go. Launch control that
  builds boost and flat-foot shift come with it. See [Rolling launch](docs/rolling-launch.md).
- **Map switching** for the same cars: four maps in one ROM, or two on the 2015–2018 WRX, changed with the cruise Cancel button, plus launch
  control that builds boost, flat-foot shift, and rolling launch if you want it. It starts on map 1, or on the last map used if you tick
  that. See [Map switching and launch control](docs/map-switching.md).
- **The launch rpm from a phone**, for rolling launch and map switching: tick it, write the ROM once, and a phone app that supports it can change
  the launch rpm without another write. With map switching, each map has its own. It's off until you tick it. It has worked on one
  2020 WRX with map switching. With rolling launch by itself it has only run in an emulator. See [The launch rpm from a phone](docs/rolling-launch.md#the-launch-rpm-from-a-phone).
- **Boost by gear** for every 2015–2021 WRX with a manual gearbox. It uses the ECU's own torque limit for each gear, a
  table Jengacat found, and says what boost each gear gets. No code is added. See
  [Boost by gear](docs/boost-by-gear.md).
- **Flex fuel** for the same 16 calibrations as map switching, which it's part of. The ECU reads the ethanol content from a CAN box, or from a
  0–5 V sensor on a tumble valve wire or the rear O2 wire, gives the engine the fuel that mixture needs, and mixes in an ethanol map. **It has
  only run in an emulator so far, never in a real ECU.** See [Flex fuel](docs/flex-fuel.md).
- **The ethanol content in live data and logs** when the tune in the car has flex fuel, with the sensor's status, how much of the ethanol map is in
  use, and the fuel added. An alarm and a log check watch for a lost sensor and for more ethanol than the tune allows.
- A window with a lot in it is never taller than the screen. It scrolls, and its buttons stay in view.
- Graphs of a table whose rows have names, like the gears, show the names instead of counting them.
- The code that launch control, rolling launch and map switching add sleeps while the engine is off, so a fault in it shouldn't stop you from writing another ROM.
- A ROM has launch control, rolling launch or map switching, one at a time, so they can't get in each other's way. Boost by gear goes with
  any of them. **Rolling launch with its launch control, and map switching, have worked on one 2020 WRX** (`LF9G002T`).
  So has boost by gear. On every other calibration, and for launch control by itself, they've only run in an emulator so far.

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
