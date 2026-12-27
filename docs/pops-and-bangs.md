# Pops and bangs

Pops from the exhaust when you lift off the gas, in four levels from **Mild** to **Extreme**.

When you lift, the ECU cuts the fuel within about half a second. With pops and bangs it keeps the fuel on a little longer, and fires it so
late that it's still burning when it reaches the exhaust. The ECU already has tables for both, so nothing is added to the program.

> **It has never run on a car**, only in an emulator, on the real program from the ROM. The emulator shows when the fuel is cut and when the
> spark comes. It can't show how loud that is, or how hot the exhaust gets. Start with Mild. With a CVT there's one more unknown: the
> transmission has a computer of its own, which isn't in the emulator.

> **It's hard on the car.** The heat of that late burning goes into the catalytic converter, the turbo and the exhaust valves. Loud and
> Extreme can ruin a catalytic converter, and can shoot flames out of the exhaust. Keep away from people and dry grass.

It works on the 2015–2021 WRX with a [manual gearbox](launch-control.md#which-cars), and on the 2015–2021 WRX and 2016–2018 Forester XT
with a [CVT](supported-cars.md#rom-features-with-a-cvt). The 2013–2020 BRZ, FR-S and 86 have it too, with
[other numbers in other tables](brz-frs-86.md#pops-and-bangs).

## Set a level

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Pops and bangs**.
3. Pick a level and select **Set**. `Ctrl+Z` undoes it.

![Pops and bangs, set to Medium](screenshots/pops-and-bangs.png)

Level | Fuel stays on for | Fired at | When you lift above
---|---|---|---
Mild | 0.5 s | -5° | 3,500 rpm
Medium | 1.0 s | -12° | 3,500 rpm
Loud | 1.7 s | -18° | 3,000 rpm
Extreme | 2.5 s | -25° | 2,500 rpm

A minus means after the piston has passed the top. -25° is the latest this ECU fires at.

**Off** puts the factory numbers back. If ROM features says **Custom**, someone has put other numbers in these tables. Picking a level, or
Off, replaces them.

It goes with [launch control](launch-control.md), [rolling launch](rolling-launch.md), [map switching](map-switching.md),
[flex fuel](flex-fuel.md), [boost by gear](boost-by-gear.md) and the [DAM warning light](dam-warning-light.md). With map switching, all maps
share the level. On a car with a CVT, that's map switching, flex fuel and the DAM warning light.

## In the car

- **It pops when you lift all the way off the gas**, until the fuel is cut. Get back on the gas and the engine is back to normal at once.
- **The engine has to be warm**, about 175 °F (80 °C). With a cold engine the fuel is cut as early as before.
- **In neutral it's shorter**, because the factory's delay doesn't count there. With a CVT, that means Drive or manual mode for the full time.
- **The engine holds the car back less** until the fuel is cut, so it rolls on a little further after you lift.
- **Cruise control can set it off.** When cruise lets off, such as downhill, the ECU takes that as a lift. Mild and Medium start above the
  engine speeds of most highway driving. Loud and Extreme don't.
- **How loud it is depends on your exhaust.** Factory catalytic converters make it quieter.

If the check engine light flashes, lift and check for [codes](codes.md). The ECU doesn't look for misfires at the light load after a lift, so
the pops shouldn't cause one.

In a log, **Ignition Timing** goes far below zero just after a lift. That's what it's meant to do, and not knock. What we don't know yet is
whether the knock sensor hears the pops. After the first drives, check in a log that **DAM** (IAM on a BRZ, FR-S or 86) hasn't dropped.

## What it changes

Table | What a level does to it
---|---
Decel Fuel Cut Delay | The time in the list above, in the rows for a warm engine
Base Timing (Pedal Released, TGV Open) and (TGV Closed) | The timing in the list above, from 3,600 rpm up (Loud: 2,800, Extreme: 2,400)
Decel Fuel Cut Cruise Hold Time | 0

The last one keeps it safe with cruise control on. The factory holds the fuel cut off for up to 18 seconds near the set speed. Late timing
for that long would overheat the catalytic converter, so at any level the fuel is cut as soon as the time above is over.

**With a CVT, the timing tables also get other engine speeds.** The factory has no rows between 2,200 and 5,200 rpm there, so a level swaps nine
rows it can do without for 2,400 to 5,600 rpm. The timing below the level's own rows stays exactly the same. Off swaps them back. If you've put
your own numbers in one of those nine rows, RayTuned won't set a level until both tables are back to stock.

They're tables like any other, so you can open them and set your own. If you do, keep the cruise hold time at 0.
