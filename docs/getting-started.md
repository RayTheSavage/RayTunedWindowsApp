# Getting started

This takes about ten minutes, and you don't need the car for it.

## What you need

- A PC with Windows 10 or 11.
- For the car: a wired cable. RayTuned supports the [OBDX Pro VX](obdx-pro-vx.md) over USB, and the
  [Tactrix OpenPort 2.0](other-cables.md) through its driver.
- For writing to the car: a battery charger.

Check that your car is on the [supported cars](supported-cars.md) list first.

## 1. Get RayTuned

1. Download the zip from [Releases](https://github.com/RayTheSavage/RayTunedWindowsApp/releases). It's under **Assets**.
2. Unzip all of it into a folder of your own, such as **Documents**. Keep `RayTuned.portable` next to `RayTuned.exe`.
3. Run `RayTuned.exe`. There's no installer.

This copy is **portable**: it keeps everything (definitions, logs, backups, history) in a `RayTuned` folder beside the program, so
it can also run from a thumb drive. To keep those in your Windows profile instead, delete `RayTuned.portable` before you run it for
the first time.

You can also [build it from source](building.md) with one command.

> RayTuned isn't code-signed, so Windows SmartScreen may show a warning the first time. Only run a copy that came from
> this repository, or one you built yourself.

## 2. Download the definitions

A ROM is one long file of numbers. A *definition* tells RayTuned where each table is in it.

1. Select the gear at the top right to open **Options**.
2. Under **Definitions**, select **Download definitions**. Once you have them, the button says **Update definitions**.

You get Jengacat's open definitions: about 900 calibrations, for turbo and non-turbo Subarus from about 2011 on and the
FR-S, 86 and GR86. RayTuned looks once a day for newer ones and tells you. It never updates them by itself.

![Options](screenshots/options.png)

If you have your own EcuFlash or RomRaider definitions, select **Add a folder…** and choose the folder they're in.

## 3. Look around on the simulator

The simulator is a pretend car on a 45-second drive. Use it to learn the program before you plug into anything.

1. In the cable list at the top right, choose **Simulator**.
2. Select **Connect**. The first time you connect to anything, RayTuned asks you to accept that you use it at your own risk.
3. Open **Live** to watch the values, or **Flash** to practice a whole read and write.

It pretends to be the car the open ROM is for, or a WRX if none is open. Nothing you do there reaches a real car.

## 4. Open a ROM

![The first screen](screenshots/start.png)

- **From a file:** select **Open ROM…**, or drop the file on the window.
- **From your car:** connect your cable, then select **Read from car**. That opens the Flash page. See
  [Back up the car's ROM](flashing.md#1-back-up-the-cars-rom).

RayTuned finds the right definition by the ROM's calibration ID, such as `LF9G002T`. The tables appear on the left and the
ROM's details are below them.

RayTuned doesn't come with any ROMs. Yours comes from your own car.

## What to do next

A usual first session with a car:

1. [Connect the cable](obdx-pro-vx.md) and check that live values appear.
2. [Read and save the car's ROM](flashing.md#1-back-up-the-cars-rom). Copy the backup somewhere else as well.
3. [Record a log](logging.md#record-a-log) of the car as it is now.
4. [See what the log says](log-review.md) before you change anything.
5. [Make one change](tuning.md), save it, and [run a test write](flashing.md#test-write) before the first real write.

> **Use at your own risk.** Changing an engine's calibration can damage the engine, and a write that's interrupted can leave
> the car unable to start. Keep a stock backup, and follow the emissions laws where you live.
