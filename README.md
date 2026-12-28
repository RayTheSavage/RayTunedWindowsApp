<div align="center">

<img src="docs/images/logo.png" width="64" alt="">

# RayTuned for Windows (BETA)

**Professional tuning software for Subarus. Free and open source.**

Edit the ROM, log the car, see the log on your tables, and write the tune back, all in one program.

[Getting started](docs/getting-started.md) · [OBDX Pro VX guide](docs/obdx-pro-vx.md) · [Google Antigravity](docs/ai-helper.md) · [Supported cars](docs/supported-cars.md) · [Help test it](docs/testing.md) · [Documentation](docs/README.md)

</div>

![Editing a WRX's ignition timing table](docs/screenshots/tune-table.png)

- **Works with Google Antigravity.** Ask an AI about your logs and tune, and review the changes it suggests.
- **No license to buy.** Not for the program, not for each car.
- **Nothing is locked.** Your tunes are plain files that you can open anywhere, and nothing is added to them.
- **No account.** Everything stays on your PC, unless you turn on the AI helper.
- **Open source.** You can read every line that talks to your car.

## What it does

### Google Antigravity, right beside your tune

Ask about a log, a table, or what to do next, without leaving RayTuned. [Google Antigravity](https://www.antigravity.google/) reads your
logs, the open tune and the car's history, and explains what it sees.

![Asking Google Antigravity about a log](docs/screenshots/ai-chat.png)

On the 2015–2021 WRX it can suggest changes too. **You see every table before and after, and choose what goes in.**

![Reviewing a change from the AI](docs/screenshots/ai-review.png)

- **Your own Google account.** You sign in to Google's program, and RayTuned never sees the sign-in.
- **Fixed limits.** RayTuned checks every suggestion. More timing or boost takes three clean pulls logged on that very revision.
- **It can't reach the car.** It can't open files or run commands through RayTuned either.
- **Off until you turn it on.** You can also connect an AI app you already use.

The pictures show a made-up drive and a sample answer. An AI makes mistakes, so check what it tells you. RayTuned isn't made by Google
or connected to it.

[Set up the AI helper](docs/ai-helper.md)

### Edit with the log right on the table

Live or recorded values sit in the cells they belong to, and the cell the engine is in moves as you drive. **Auto-tune** suggests
new values for the two things a log can really answer: MAF scaling from fuel trims, and ignition timing from knock. You choose what
to apply.

![MAF scaling suggestions from a log](docs/screenshots/autotune-maf.png)

[Editing a tune](docs/tuning.md) · [Logs on your tables and auto-tune](docs/auto-tune.md)

### Watch the engine live

The ECU's own values, including knock correction and DAM. Graphs, a knock panel, and **alarms** for knock, lean fuel, high boost
and heat that work on every page. Add an AEM, 14Point7 or Zeitronix wideband over a serial port.

![Live values and a knock alarm](docs/screenshots/live.png)

[Live data and logging](docs/logging.md)

### Let the log tell you what's wrong

Nine automatic checks read the whole log. Each finding says when it happened and opens the table to look at.

![What the checks found](docs/screenshots/logs-checks.png)

Then dig in: charts with markers, estimated power for every pull, 0 to 60 and quarter-mile times, scatter plots, math channels, and
two pulls laid over each other. It opens logs from RayTunes for Android, RomRaider and the COBB Accessport too.

| | |
|---|---|
| ![Two pulls over each other](docs/screenshots/logs-compare.png) | ![An estimated power curve](docs/screenshots/logs-pulls.png) |

[Reviewing a log](docs/log-review.md)

### Flash with a safety net

Four steps: back up, choose, check, write. RayTuned checks the file, the ECU, the cable, the battery and the engine before the
button works. **Test write** goes through a real write up to the erase and stops. If a write is ever cut off, there's a way to
**recover**.

![The flash page, on the simulator](docs/screenshots/flash-ready.png)

[Reading and writing the ECU](docs/flashing.md)

### Never lose a version

Every tune you save, read or write is kept, car by car, with what changed and your notes.

![The history of a car](docs/screenshots/history.png)

[Tune history](docs/history.md)

### And the rest

- **ROM features** for the 2015–2021 WRX with a manual gearbox: [launch control](docs/launch-control.md),
  [rolling launch](docs/rolling-launch.md), [map switching](docs/map-switching.md), [flex fuel](docs/flex-fuel.md),
  [boost by gear](docs/boost-by-gear.md), [pops and bangs](docs/pops-and-bangs.md) and a
  [warning light for low DAM](docs/dam-warning-light.md). Map switching, flex fuel and the last two are also there for the 2015–2021 WRX
  and 2016–2018 Forester XT [with a CVT](docs/supported-cars.md#rom-features-with-a-cvt). The 2013–2020 [BRZ, FR-S and 86](docs/brz-frs-86.md) have
  map switching, flex fuel, pops and bangs and the warning light, and launch control with a manual.
- Compare two ROMs and copy tables between them.
- A look through your changes before every save: lean fuel, a lot of timing, boost past the sensor's range, and other common slips.
- Read and clear [trouble codes](docs/codes.md).
- A built-in **simulator**, so you can learn all of it, flashing included, without a car.
- A [portable copy](docs/getting-started.md#1-get-raytuned) that runs from a thumb drive.

## Supported cars

| | Edit | Log | Read | Write |
|---|:---:|:---:|:---:|:---:|
| **2014–2021 WRX**, WRX S4, Levorg, 2014–2018 Forester XT | ✓ | ✓ | ✓ | ✓ |
| **2013–2020 BRZ, FR-S and 86** | ✓ | ✓ | ✓ | ✓ |
| 2013–2015 Forester XT | ✓ | ✓ | ✓ | ✓ |
| 2014–2018 turbo Legacy and Outback | ✓ | ✓ | ✓ | ✓ |
| 2019–2021 Ascent | ✓ | ✓ | ✓ | ✓ |
| 2013–2021 non-turbo Impreza, Crosstrek, XV, Forester, Legacy and Outback | ✓ | ✓ | ✓ | ✓ |
| 2011–2016 non-turbo cars with an SH7058 | ✓ | OBD-II | ✓ | own ROM only |
| 2020–2022 Legacy XT and Outback XT, 2022 Ascent, 2022+ BRZ and GR86 | ✓ | ✓ | ✓ | not yet |
| 2022+ WRX, 2023+ Ascent, Legacy XT and Outback XT | ✓ | OBD-II | – | – |

The years are a guide. What counts is the calibration ID, and editing needs a definition for it. The
[full list](docs/supported-cars.md) has the ECUs, the calibration IDs and what's been tested.

## Supported cables

| Cable | How |
|---|---|
| **OBDX Pro VX** | USB, no driver on Windows 10 and 11. [Step-by-step guide](docs/obdx-pro-vx.md) |
| **Tactrix OpenPort 2.0** | USB, with the Tactrix driver. [Setup](docs/other-cables.md) |
| Other J2534 cables | With a 32-bit driver. Not tested. [What it needs](docs/other-cables.md#other-j2534-cables) |

## Get started

1. Download the zip from [Releases](https://github.com/RayTheSavage/RayTunedWindowsApp/releases), unzip it, and run `RayTuned.exe`.
   There's nothing to install. You can also [build it yourself](docs/building.md) with one command.
2. Select the gear, then **Download definitions**.
3. Choose **Simulator** in the cable list and select **Connect** to look around.

Then follow [Getting started](docs/getting-started.md).

## Use at your own risk

Changing an engine's calibration can damage the engine, and a write that's interrupted can leave the car unable to start. Keep a
stock backup, put a charger on the battery, and follow the emissions laws where you live. RayTuned comes with no warranty.

## Thanks

RayTuned stands on other people's open work:

- **Jengacat**: the [subaru-dit-defs](https://github.com/Jengacat/subaru-dit-defs) and
  [subaru-h4na-defs](https://github.com/Jengacat/subaru-h4na-defs) definitions, and the FastECU fork whose read and write methods
  RayTuned follows.
- **miikasyvanen**: [FastECU](https://github.com/miikasyvanen/FastECU).
- **fenugrec**, **rimwall** and **miikasyvanen**: npkern, the program that reads and writes the SH7058 from inside the ECU. The one in
  RayTuned is built from
  [this version of FastECU-kernels](https://github.com/miikasyvanen/FastECU-kernels/tree/40cb8a297646c337290dc756ad5fc1b73a0b5ab6).
- **RomRaider** and **EcuFlash**: the open definition formats.

[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) lists each project with its license and source. Problems and results from real cars
are welcome: see [Contributing](CONTRIBUTING.md).

RayTuned is under the [GNU General Public License, version 3](LICENSE). It isn't made by or connected with Subaru, Toyota, OBDX Pro,
Tactrix, COBB, EcuTek or RomRaider; their names belong to their owners.
