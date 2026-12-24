# Contributing

Thanks for helping. Reports from real cars are worth the most right now.

## Report a problem or a result

[Testing RayTuned](docs/testing.md) says what to try on a car. For a problem, use **Help**, **Report a problem…** in RayTuned, or
[open an issue](https://github.com/RayTheSavage/RayTunedWindowsApp/issues/new/choose) and include:

- the car: model, year, engine and market
- the **calibration ID**, such as `LF9G002T`
- the cable
- what you did, what you expected, and what happened, with the exact message
- for a write, the matching part of `flash-log.txt`

**Never post a ROM or a VIN.** ROMs are copyrighted, and a VIN identifies somebody's car. From a log, attach
only the `.csv`: the `.meta.json` file beside it has some or all of the VIN.

## Definitions

Tables and logger channels come from Jengacat's [subaru-dit-defs](https://github.com/Jengacat/subaru-dit-defs) and
[subaru-h4na-defs](https://github.com/Jengacat/subaru-h4na-defs). A wrong or missing table is best reported there.

## Code

1. Open an issue first for anything bigger than a small fix.
2. [Build it](docs/building.md) and run `tests\run-checks.ps1`. Add a check for what you changed.
3. Keep changes that write to the ECU separate from everything else, and say how you tested them.

A few rules that don't change:

- A write needs a wired cable, right checksums, the right ECU, enough voltage and the engine off. Nothing may weaken that.
- Nothing is ever written into a tune to mark it.
- No ROMs, VINs or keys in the repository.
- Code from other projects must have a license that fits the GPL, version 3, and be credited in `THIRD-PARTY-NOTICES.txt`.

By contributing, you agree that your work is under the [GNU GPL, version 3](LICENSE).
