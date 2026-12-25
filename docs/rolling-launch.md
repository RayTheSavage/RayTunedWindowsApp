# Rolling launch

RayTuned can add a rolling launch to the ROM: it builds boost while you're already moving, then lets it go. Launch control that builds
boost comes with it, and flat-foot shift if you want it.

> **It has run on one 2020 WRX so far, for one drive** on December 24, 2026. Rolling launch and launch control both worked. Flat-foot shift
> has only run in an emulator. Unlike a change to a table, it adds code. If that code has a fault, the engine may stall or not start.
> The code sleeps while the engine is off, so you should still be able to write another ROM, but nobody has tried that.
> [What could go wrong](launch-control.md#if-something-goes-wrong). Have your backup ready, and another way to recover the ECU if you can.

It works on **one calibration so far: `LF9G002T`**, the 2020 WRX with a manual gearbox.

[Map switching](map-switching.md) can have rolling launch too. A ROM has [launch control](launch-control.md), rolling launch or map
switching, one at a time, so they can't get in each other's way. [What each one does](launch-control.md#which-one).
[Boost by gear](boost-by-gear.md) goes with any of them.

## Turn it on

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Rolling launch**.
3. Type the **launch rpm**, for a launch from a stop.
4. For flat-foot shift, tick it and type its rpm.
5. Select **Turn on**. `Ctrl+Z` takes it out again.

![Rolling launch](screenshots/rolling-launch.png)

If launch control was on by itself, this takes its place and keeps its settings.

## In the car

Do this | What happens
---|---
In gear, hold cruise **Cancel** and floor it | **Rolling launch** holds the engine at the rpm it was at, and pulls timing to build boost
Let go of Cancel | Full power, straight away
Stopped, clutch in, foot flat | **Launch control** holds the launch rpm and pulls timing to build boost
Clutch in with your foot flat while driving | **Flat-foot shift**, if it's on, holds its rpm while you change gear

A rolling launch only works from 40 to 180 km/h (25 to 112 mph), between 2,500 and 5,500 rpm, with the engine warm. It ends by itself:

- when you brake, push the clutch in or lift off
- after 5 seconds. **If your foot is still down, full power comes back at once**

To use it again, let go of Cancel first. If the button is stuck when the ECU starts, it does nothing.

**It jerks.** It holds the rpm by cutting fuel to all four cylinders while the car is in gear. On the car it ran on, the rpm swung by 800 to
1,000 about five times a second. That's hard on the clutch, gearbox and axles, so keep holds short. Use it on a track,
in a straight line, with space around you.

## The settings

They're in the **Rolling Launch** folder, at the top of the table list.

Setting | Starts at | What it does
---|---|---
Rolling Launch Boost Target | 150 kPa (7.1 psi) | Timing is pulled until boost gets here
Rolling Launch Time Limit | 5 s | The longest hold. **0 turns rolling launch off** and leaves launch control on
Rolling Launch Pedal | 80% | The least pedal. Under it, the hold ends
Rolling Launch Lowest Speed, Top Speed | 40 and 180 km/h | It only works between them
Rolling Launch Lowest RPM, Highest RPM | 2,500 and 5,500 rpm | It only starts between them
Launch RPM | What you typed | The engine speed held for a launch from a stop
Launch Boost Target | 150 kPa (7.1 psi) | The same as above, for a launch from a stop
Launch and Flat-Foot Pedal | 60% | The least pedal for both
Launch Top Speed | 5 km/h | Launch control works up to here
Flat-Foot Shift RPM | Off (12,800) | The engine speed held during a shift. At or above the rev limit turns it off
Flat-Foot Lowest Speed | 20 km/h | Flat-foot shift works from here up
Launch Timing Pull per kPa | 0.5° | How hard it pulls, for each kPa that's missing
Launch Timing Pull Limit | 25° | The most it may pull. **0 turns boost building off** and keeps the rpm limit
Launch Lowest Timing | −15° | It never goes below this
Launch Timing Pull Time Limit | 8 s | The longest pull. It then needs as long again to cool down
Launch Lowest Coolant Temperature | 158 °F (70 °C) | No timing is pulled on an engine colder than this, and rolling launch doesn't work

The timing settings are used by rolling launch and launch control. They're starting points, not a tune: what they make depends on the car.
On the one it ran on, five rolling launches of 1 to 2.5 seconds reached 8 to 11 psi, and a 1.6 second launch reached 5.7 psi. Watch knock
correction in your logs: it went to −1.4° in two of the five.

## Before you write it

- [The checks](tuning.md#whats-checked-before-a-save) compare both boost targets with the overboost limit.
- The [Flash](flashing.md) page asks you to confirm that you can recover the ECU.
- Try launch control from a stop first. For the first rolling launches, set the time limit to 1 second and use a low rpm.
- Fuel cuts and late timing are hard on the turbo and the catalytic converter. Leave time to cool down in between.

In a log, a rolling launch looks like a full-throttle pull whose rpm stops climbing, with very late timing. Leave those parts out when you
use auto-tune. The [AI helper](ai-helper.md) can read the settings, but can't change them.

## Turn it off

Select **Manage…**, then **Turn off…**. The program is the factory one again, byte for byte. The rest of your tune stays as it is.

## Other cars

The code is made for one calibration at a time, because the program is laid out differently in each. RayTuned offers it only where
that has been worked out and tested, and refuses a ROM whose program another tool has changed.
