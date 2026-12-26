# Supported cars

What counts is the **calibration ID** in the ECU, not the year on the title. RayTuned reads the ID when you connect, and shows
it for every ROM you open. The years here are a guide.

## Turbo

| Car | ECU | ROM | Calibration starts with | Edit | Log | Read | Write |
|---|---|---|---|:---:|:---:|:---:|:---:|
| 2014–2018 WRX, WRX S4, Forester XT, Levorg, turbo Legacy and Outback | SH72543R | 2 MB | LF73, LF75–LF79, LF9B, LF9C, LV9H, LV9N, LV3C, AV9D | ✓ | ✓ | ✓ | ✓ |
| 2019–2021 WRX, 2019–2020 Levorg | SH72544R | 2.5 MB | LF9D, LF9F, LF9G, LF9J, LF9K, LF9L | ✓ | ✓ | ✓ | ✓ |
| 2019–2021 Ascent, 2020–2021 Legacy XT and Outback XT | SH72544R | 2.5 MB | LT8D, LT8F, LT8H, LG7D, LG7F | ✓ | ✓ | ✓ | ✓ |
| 2013–2015 Forester XT | SH7059 | 1.5 MB | AF56, AF5G, AF6A, LF61, LF6A, LF7B | ✓ | ✓ | ✓ | ✓ |
| 2022 Ascent, Legacy XT and Outback XT | SH72544R | 2.5 MB | LT8J, LG7G | ✓ | ✓ | ✓ | not yet |
| 2022+ WRX, 2023+ Ascent, Legacy XT and Outback XT | RH850 | 4 MB | LHB | ✓ | OBD-II | – | – |

## Non-turbo

| Car | ECU | ROM | Calibration starts with | Edit | Log | Read | Write |
|---|---|---|---|:---:|:---:|:---:|:---:|
| 2013–2020 BRZ, FR-S and 86 | SH72531 | 1.25 MB | ZA1 | ✓ | ✓ | ✓ | ✓ |
| 2013–2020 Impreza, XV, Crosstrek, Forester, Legacy and Outback | SH72531 | 1.25 MB | EA1, EB4, EM2 | ✓ | ✓ | ✓ | ✓ |
| 2011–2016 Impreza, XV, Crosstrek and Forester | SH7058 | 1 MB | EP5 | ✓ | OBD-II | ✓ | own ROM only |
| 2017–2021 Impreza, XV, Crosstrek and Forester | MPC5743R | 1.5 MB | EH3, XH3, XS1 | ✓ | ✓ | ✓ | ✓ |
| 2019–2021 Impreza, XV, Crosstrek, Forester and Legacy | MPC5746R | 4 MB | XE1, XHV | ✓ | ✓ | ✓ | ✓ |
| 2022+ BRZ and GR86 | MPC5746R | 4 MB | XF2, ZF2, ZSU | ✓ | ✓ | ✓ | not yet |

**Other cars:** any car with standard OBD-II over CAN can show and record the standard values, and its trouble codes can be read.

### What the columns mean

- **Edit** needs a definition for the ROM's exact calibration. Not every calibration has one yet. A ROM without one can still be
  backed up and restored.
- **Log ✓** means the ECU's own values, such as knock correction. **OBD-II** means the standard values only, without knock.
- **Own ROM only** means the first 32 KB of the file must match what's in the car, because that part is never erased.
- **Not yet** covers every car from 2022 on. RayTuned also refuses to write any car whose VIN says 2022 or later.

Capitals matter: `LF9C000B` and `LF9C000b` are different calibrations.

## What's been proven

RayTuned is at version 0.2.1. Here is exactly how far it has been tested.

| What | Status |
|---|---|
| Opening, editing and saving ROMs | Checked with real ROM files for the 2014–2021 WRX and the BRZ, FR-S and 86. Checked with made-up ROMs for the rest |
| Live data and logging | **Worked on a real 2020 WRX** with the engine off. Not yet tried with the engine running. Checked against simulated ECUs for every other car |
| Reading the ECU | **Worked on a real 2020 WRX.** The whole ROM came out byte for byte the same as the tune in the car. Every other ECU follows FastECU's method and passes every check against a simulated one |
| [Rolling launch](rolling-launch.md), with its launch control | **Worked on a real 2020 WRX**, on one drive, with calibration `LF9G002T`. Flat-foot shift hasn't been tried in the car, nor the launch rpm from a phone without map switching. On the [other 2015–2021 calibrations](launch-control.md#which-cars) it has only run in an emulator |
| [Map switching](map-switching.md) | **Worked on a real 2020 WRX**: the logs show it using map 2's boost and wastegate tables, and holding a launch rpm set from a phone, back when one number went for all maps. A launch rpm for each map from a phone, and starting on the last map used, haven't been confirmed in the car. That's calibration `LF9G002T` too: on the others it has only run in an emulator |
| [Launch control](launch-control.md) by itself | **Never run in a real ECU.** It passes every test in an emulator that runs each ROM's own program |
| [Boost by gear](boost-by-gear.md) | **Worked on a real 2020 WRX**, going by the owner's logs. For the 2015–2021 WRX with a manual gearbox. It's a factory table, with no code added. The other years haven't been tried on a car, but their programs use the table the same way |
| [Flex fuel](flex-fuel.md) | **Never run in a real ECU.** It passes every test in an emulator that runs each 2015–2021 WRX ROM's own program, with each kind of ethanol sensor. No sensor or CAN box has been connected to a car with it yet |
| Writing the ECU | **Worked on a real 2020 WRX.** A whole tune went in over USB in just over three minutes, and the ECU's own checksum was right. It hasn't been tried on a car with any other kind of ECU. Those follow FastECU's method, and pass every check against a simulated one |

The 2020 WRX has calibration `LF9G002T`. It was read and logged on December 23, 2026. The log used an OBDX Pro VX through
OBDX Pro's own J2534 driver. It was written on December 25, 2026, with the same adapter in RayTuned's direct USB mode. Writing through
a J2534 driver, such as a Tactrix OpenPort 2.0's, hasn't been tried on a car yet.

The simulated ECUs copy how the real ones answer, including refusals, dropped messages and interrupted writes. That finds a lot
of mistakes, but it isn't the same as a car.

If you'd like to try RayTuned on your car, [Testing RayTuned](testing.md) goes through it step by step, and says how to tell us
how it went.
