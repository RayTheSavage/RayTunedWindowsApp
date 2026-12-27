# ROM features on a BRZ, FR-S or 86

The 2013–2020 BRZ, FR-S and 86 have map switching, flex fuel, launch control with flat-foot shift, pops and bangs, and the IAM warning light
too. This page says how they differ from the same features on a WRX.

> **None of this has ever run in a real ECU.** It has only run in an emulator, on the real program from each ROM. Writing hasn't been tried on
> a real BRZ, FR-S or 86 yet either, with or without these. Except for pops and bangs, these add code. If that code has a fault, the engine
> may stall or not start. The code sleeps while the engine is off, so you should still be able to write another ROM, but nobody has tried
> that. [What could go wrong](launch-control.md#if-something-goes-wrong). Try it on a bench ECU first, or have another way to recover the ECU.

## Which cars

| Year | Manual | Automatic |
|---|---|---|
| 2013–2014 | `ZA1JB01C` | `ZA1JB01D` |
| 2015 | `ZA1JD00C` | |
| 2016 | `ZA1JF40C` | `ZA1JF00D` |
| 2017 | `ZA1JK00C` | |
| 2018 | `ZA1JN10C`, `ZA1JN20C` | |
| 2019 | `ZA1JS10C` | |
| 2020 | `ZA1JV00C` | `ZA1JV01D` |

These are all US cars. What counts is the ID your car shows, not the year. For the other US calibrations either the factory ROM or the definition
is missing, and RayTuned doesn't offer the features there.

## What each car gets

| | Manual | Automatic |
|---|---|---|
| [Map switching](#map-switching), four maps | Yes | Yes |
| [Flex fuel](#flex-fuel) | Yes | Yes |
| [Launch control and flat-foot shift](#launch-control-and-flat-foot-shift) | Yes | No, they need a clutch |
| [Pops and bangs](#pops-and-bangs) | Yes | Yes |
| [IAM warning light](#iam-warning-light) | Yes | Yes |

They all go together, and they're under **ROM features** at the bottom left, as on a WRX.

[Rolling launch](rolling-launch.md) and [boost by gear](boost-by-gear.md) are for a turbo.

## Map switching

Four maps in one ROM. You change them as on a WRX: [stopped, engine running, foot off the gas, hold cruise **Cancel** for a second](map-switching.md#in-the-car).
The rev counter jumps to 1,000 rpm for map 1, 2,000 for map 2, and so on. Tapping Cancel shows the map you're on.

![Map switching on a BRZ](screenshots/brz-map-switching.png)

Each map has its own | All maps share
---|---
Requested torque | Rev limit
Ignition timing and knock advance | MAF scaling and injectors
Fueling under load, and how it's split between the port and direct injectors | Axis values, and what the ECU has learned about knock
Intake and exhaust cam timing | The [level of pops](#pops-and-bangs)

- **It starts on map 1**, also after a stall. To start on the map you used last, tick **Start on the last map used**.
  [What to know first](map-switching.md#which-map-it-starts-on). If the battery was off, it starts on map 1.
- Don't use maps for different fuels without allowing for the shared knock learning. For ethanol, turn on [flex fuel](#flex-fuel).
- With an automatic, each map has only its tables. There are no launch settings.

If the rev counter doesn't move when you tap Cancel while stopped, the maps can't be changed on your car, and it stays on map 1.

## Flex fuel

The ECU reads how much ethanol is in the tank from a sensor you add, gives the engine the fuel that mixture needs, and mixes in an ethanol map
as the content goes up. It's part of map switching: map 4 becomes the ethanol map, and Cancel goes through maps 1 to 3.
[How it works](flex-fuel.md) is the same as on a WRX, and so are the percentages, the channels for [live data and logs](flex-fuel.md#in-live-data-and-logs)
and [the first drives](flex-fuel.md#the-first-drives).

![Flex fuel on a BRZ](screenshots/brz-flex-fuel.png)

Sensor | How it's connected | What it costs you
---|---|---
**CAN box** | To the same CAN bus as the ECU. The [same boxes](flex-fuel.md#what-you-need) as on a WRX | Nothing. The ECU listens in a place that only its maker's development tools use, so automatics can have one too
**0–5 V on the EVAP pressure sensor wire** | In place of the signal of the pressure sensor in the EVAP leak check pump | The ECU sees a steady normal pressure there, so it can't check the fuel tank for leaks any more. EVAP codes may come on, such as P0455, P0456 or P2404, and the car may not pass an emissions test

There are no tumble valve wires on this engine, and RayTuned doesn't use its rear O2 wire. [OpenFlash's flex fuel kit](https://openflashperformance.freshdesk.com/support/solutions/articles/42000031364-how-to-v1-install-openflash-performance-gt86-flex-fuel-kit)
for these cars uses the same EVAP wire, and its guide shows where it is. Check it in the wiring diagram for your own car, and never put more than 5 V on it.

- **Both sets of injectors get the right fuel.** The ECU works out how much fuel a cylinder needs, and only then shares it between the port and
  the direct injectors. The ethanol content is counted before that, so the factory's own limits for each injector still hold. The extra fuel when you
  press the gas quickly follows it too.
- **How much ethanol the factory fuel system can feed isn't known here.** E85 needs about 41% more fuel than pump gas with 10%, and nobody has measured
  whether the pump and injectors keep up. It comes set to go back to your map above 35% ethanol. Raise that in steps, and log the AFR and the fuel rail
  pressure at full throttle.
- **The ECU has a limit of its own for the direct injectors.** In the emulator there's room for 50% ethanol everywhere. With 85%, it runs out at a load of about
  1.2 g/rev near the rev limit, and the mixture gets 3 to 5% leaner than asked. A higher number in the ethanol map's **Port Injection Ratio** gives more of
  the fuel to the port injectors.
- **Cranking fuel isn't changed**, because the code sleeps until the engine runs. At 30% ethanol it's about 8% short, and at 85% about 29%. For more than 30%, raise the
  **Cranking Fuel Multiplier (RPM)** table yourself. It scales all of the cranking fuel, and is 1.00 everywhere from the factory.
- The ethanol map has its own ignition timing, fueling, cams and torque. Timing is where ethanol helps an engine without a turbo.
- Tapping Cancel shows the map and then the ethanol content, 1,000 rpm for each 10%. With 10% in the tank and map 1, both are 1,000.
- The tune lets anyone read the flex fuel settings and its six live values without the ECU's security unlock. That's how RayTuned sees that it's there.

## Launch control and flat-foot shift

For manual cars, by itself or with map switching, which gives each map its own settings. It works like [on a WRX](launch-control.md#in-the-car):

- **Launch control**: stopped, clutch in, foot flat. The engine holds the launch rpm by cutting fuel. Let the clutch out to go.
- **Flat-foot shift** is off until you give it an rpm. While driving, keep your foot flat and push the clutch in to change gear.

There's no boost to build, so it doesn't pull timing, and the settings for that aren't there. The launch rpm goes from 2,000 up to 50 rpm below the
tune's rev limit, which is 7,400 with the factory one. [The settings](launch-control.md#the-settings).

The launch rpm is part of the tune, so the ECU always has it.

### The launch rpm from a phone

With map switching on a manual, tick **Let a phone set the launch rpm**, and write the ROM once. A phone app that supports these cars can then
pick another launch rpm for each map, from 2,000 to 6,000, without writing the ROM again. It's off until you tick it.
[How it works](rolling-launch.md#the-launch-rpm-from-a-phone) is the same as on a WRX, but the messages aren't, so **an app that only knows the
WRX can't do it here**.

- The ECU keeps the phone's numbers with the key off. If the battery was off, or you write a tune with other launch rpms, it goes back to the
  ones in the tune.
- The tune adds a few addresses to the ECU's own list of what can be read and written without its security unlock: the launch settings to read,
  and 8 bytes for the phone's numbers to write. Everything else stays as locked as it was.
- Launch control by itself, without map switching, doesn't have this.

## Pops and bangs

Keeps the fuel on for a moment after you lift, and fires it late. It only changes factory tables.
**It's hard on the catalytic converter and the exhaust valves**: [read this first](pops-and-bangs.md).

![Pops and bangs on a BRZ](screenshots/brz-pops-and-bangs.png)

Level | Fuel stays on for | Fired at | When you lift above
---|---|---|---
Mild | 0.5 s | -5° | 4,000 rpm
Medium | 1.0 s | -10° | 4,000 rpm
Loud | 1.7 s | -15° | 3,000 rpm
Extreme | 2.5 s | -20° | 3,000 rpm

- -20° is the latest these tables can hold.
- **It doesn't pop in neutral or standing still.** The ECU uses another timing table there.
- **A manual has to be warm**, about 175 °F (80 °C). An automatic pops with a cold engine too.
- In the 300 rpm below the engine speed in the list, it already fires part of the way late, without the longer wait.

Table | What a level does to it
---|---
Fuel Cut Cylinder Step Delay, for each gear | The time in the list above, from the engine speed in the list up
Base Timing Idle (Moving), or (Moving, MT) | The timing in the list above. The factory table ends at 2,000 rpm or below, so three of its columns get higher engine speeds
Fuel Cut Hold (Hot Catalyst) Temperature, on 2017 and newer cars | High enough that it never happens. The factory keeps the fuel on for longer with a very hot catalytic converter, which would be far too hot with late timing

A level also sets two factory numbers that have no table of their own: the wait with cruise control on goes from 5 seconds to 0, and the late timing
starts at once. **Off** puts everything back.

If you've put your own numbers in the columns that a level needs, RayTuned won't set one until that table is back to stock.

## IAM warning light

The check engine light flashes while IAM is under 1.00, and three times after each start. IAM is how much of its extra timing the ECU trusts
the fuel with, and 1.00 is all of it. A WRX calls the same thing DAM, so there this is the [DAM warning light](dam-warning-light.md#in-the-car),
and it works the same way.

The table to set to 1 has another name on these cars: **Knock Learning Initial Value**. The factory has 0.70 in it, so **with a factory value
the light flashes on every drive until IAM has climbed to 1.00**. RayTuned opens the table when you turn the light on.

## If you try it

[Ask first](testing.md#the-rom-features). Then start with a plain write of your own backup, before any of these. Nobody has written one of
these cars with RayTuned yet.
