# Launch control

RayTuned can add launch control to the ROM: it holds the engine at the rpm you pick while you wait to launch. Flat-foot shift comes with
it, if you want it.

> **This one has never run in a real ECU.** The launch control inside [rolling launch](rolling-launch.md) has worked on one car. This
> smaller version has only run in an emulator, on the real program from the ROM. Unlike a change to a table, it
> adds code. If that code has a fault, the engine may stall or not start. The code sleeps while the engine is off, so you should still be
> able to write another ROM, but nobody has tried that. [What could go wrong](#if-something-goes-wrong). Try it on a
> bench ECU first, or have another way to recover the ECU.

It works on the 2015–2021 WRX with a manual gearbox. [Which calibrations](#which-cars). A 2013–2020 BRZ, FR-S or 86 with a manual has it too, with
[a few differences](brz-frs-86.md#launch-control-and-flat-foot-shift).

## Which one?

[Rolling launch](rolling-launch.md) and [map switching](map-switching.md) have launch control of their own, so a ROM has one of the three.
RayTuned never puts two in one ROM. Turning on a bigger one takes the place of a smaller one, and keeps its settings.
[Boost by gear](boost-by-gear.md) and [pops and bangs](pops-and-bangs.md) aren't among the three. They only change factory tables, and go with any of them.
The [DAM warning light](dam-warning-light.md) goes with any of them too.
[Flex fuel](flex-fuel.md) is an option of map switching.

 | Launch control | [Rolling launch](rolling-launch.md) | [Map switching](map-switching.md)
---|---|---|---
Holds a launch rpm | Yes | Yes | Yes, one for each map
Flat-foot shift | Yes, off until you turn it on | Yes, off until you turn it on | Yes, one for each map
Pulls timing to build boost | No | Yes | Yes
Builds boost in gear | No | Yes | Yes, off until you turn it on
Launch rpm from a phone | No | [Yes](rolling-launch.md#the-launch-rpm-from-a-phone), off until you tick it | Yes, off until you tick it
Maps to change between | No | No | 4, or 2 on the 2015–2018 WRX
Follows an ethanol sensor | No | No | Yes, with [flex fuel](flex-fuel.md)
Places in the factory program it changes | 2 | 4, or 5 with the phone | 16, or 17 with the phone, and up to 10 more with flex fuel
What it runs as the ECU starts | Nothing | Nothing | Nothing
Hands straight back to the factory code below | 1,500 rpm | 500 rpm | 500 rpm

If all you want is launch control, use this one. It adds far less, and does nothing with the engine off, which is when a car is written.

## Turn it on

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Launch control**.
3. Type the **launch rpm**: from 2,000 up to 50 rpm below the tune's rev limit.
4. For flat-foot shift, tick it and type its rpm.
5. Select **Turn on**. `Ctrl+Z` takes it out again.

![Launch control](screenshots/launch-control.png)

To change the rpm later, select **Manage…**, type a new one and select **Apply**.

## In the car

Do this | What happens
---|---
Stopped, clutch in, foot flat | **Launch control** holds the launch rpm by cutting fuel
Let the clutch out | The cut ends straight away
Clutch in with your foot flat while driving | **Flat-foot shift**, if it's on, holds its rpm while you change gear

The factory rev limiter and overboost cut keep working as before.

## The settings

They're in the **Launch Control** folder, at the top of the table list.

Setting | Starts at | What it does
---|---|---
Launch RPM | What you typed | The engine speed it holds. At or above the rev limit turns it off
Flat-Foot Shift RPM | Off (12,800) | The engine speed held during a shift. At or above the rev limit turns it off
Launch and Flat-Foot Pedal | 60% | The least pedal for both
Launch Top Speed | 5 km/h | Launch control works up to here
Flat-Foot Lowest Speed | 20 km/h | Flat-foot shift works from here up

## If something goes wrong

The part of the ECU that takes a new ROM is in its boot area, which RayTuned never writes. But a write starts by asking the *running* program
to open it. A program that crashes every time the key is turned on can't do that, and switching the car off and on doesn't help.

So all the added code sleeps while the engine is off. With the key on, each piece looks at the engine speed and goes straight back to the
factory code. In the emulator that held even with the rest of the added code wrecked on purpose: key on and cranking ran like the
factory ROM.

If the engine stalls, cuts out or won't start after you write one of these:

1. Turn the ignition off, wait ten seconds, and turn it on. **Don't start the engine.**
2. Connect, and [write your backup](flashing.md) or a tune without the feature.

If the ECU doesn't answer even then, see [Recover a stuck ECU](flashing.md#recover-a-stuck-ecu). **None of this has been tried on a real ECU yet.**

## Before you write it

- [The checks](tuning.md#whats-checked-before-a-save) and the [Flash](flashing.md) page both say that it's in the ROM. The Flash page asks
  you to confirm that you can recover the ECU.
- Start with a low launch rpm.
- A fuel cut sends unburned fuel into the exhaust, which is hard on the catalytic converter. Keep launches short.

The [AI helper](ai-helper.md) can read the settings, but can't change them.

## Turn it off

Select **Manage…**, then **Turn off…**. The program is the factory one again, byte for byte. The rest of your tune stays as it is.

## Which cars

Launch control, [rolling launch](rolling-launch.md) and [map switching](map-switching.md) are there for these calibrations, all with a manual
gearbox. All but one are US cars:

Year | Calibrations | Without flex fuel | Maps
---|---|---|---
2015 | `LF75200S`, `LF75300S`, `LF75404S` | `LF75400S`, `LF75402S`, `LF75403S` | 2
2016 | `LF75300H`, `LF75404H` | `LF75402H`, and `LF75301K` from Singapore | 2
2017 | `LF79002P`, `LF79100P`, `LF79103P` | `LF79101P` | 2
2018 | `LF9C001P`, `LF9C100P`, `LF9C102P` | `LF9C101P` | 2
2019 | `LF9D010h`, `LF9D012h` | | 4
2020 | `LF9G002T`, `LF9G003T` | `LF9G001T` | 4
2021 | `LF9K000E` | | 4

The ones under **Without flex fuel** have everything else. [Flex fuel](flex-fuel.md) is left out of them for now.

**Only `LF9G002T` has been tried in a car**, with rolling launch, map switching and the DAM warning light. On all the others they've only run in an emulator, on
that calibration's own program. They all passed the same tests, but an emulator isn't a car. If you try one of these, have a way to
recover the ECU, and [tell us how it went](testing.md).

The code is made for each program separately, because each is laid out differently. RayTuned offers it only where that has been worked
out and tested, and refuses a ROM whose program another tool has changed. Another calibration has to go
through the same tests first, with its own factory ROM. Cars with a CVT have no clutch to launch with, but some of them have
[the maps and three other features](supported-cars.md#rom-features-with-a-cvt). The BRZ, FR-S and 86 have
[a page of their own](brz-frs-86.md).
