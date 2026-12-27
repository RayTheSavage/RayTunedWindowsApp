# Map switching and launch control

RayTuned can put four maps in one ROM, or two on the 2015–2018 WRX, so you can change between them from the driver's seat. The same
feature adds launch control that builds boost, flat-foot shift, and a [rolling launch](rolling-launch.md) if you want it.

> **It has run on one 2020 WRX so far**, on two drives on December 25, 2026. The map changed from the driver's seat, and the logs show the
> car using map 2's boost and wastegate tables, and holding a launch rpm set from a phone. That car has calibration `LF9G002T`. On the others, and for flat-foot shift, a different
> launch rpm for each map (from the tune or a phone), and **Start on the last map used**, it has only run in an emulator. Unlike a change to a table, map switching adds code. If that code has a fault, the engine may stall or not
> start. The code sleeps while the engine is off, so you should still be able to write another ROM, but nobody has tried that.
> [What could go wrong](launch-control.md#if-something-goes-wrong). Have your backup ready, and another way to recover the ECU if you can.

It works on the 2015–2021 WRX with a manual gearbox. [Which calibrations](launch-control.md#which-cars). Ten calibrations with a CVT have the
maps too, without the launch parts: see [With a CVT](#with-a-cvt). So do the 2013–2020 BRZ, FR-S and 86: [what's different there](brz-frs-86.md#map-switching). The 2019–2021 cars get four maps.
The 2015–2018 ECU has a smaller ROM with room for **two**, so where this page says maps 2 to 4, those have only map 2.

If you don't need the maps, [launch control](launch-control.md) and [rolling launch](rolling-launch.md) are on their own too, and add far less
to the ROM. [What each one does](launch-control.md#which-one). [Boost by gear](boost-by-gear.md) goes with map switching,
and is the same for every map. [Flex fuel](flex-fuel.md) is part of it.

## Turn it on

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Map switching**.
3. Set the **launch rpm**. Every map starts with it, and you can change each one later.
4. For a rolling launch, tick it.
5. To start the engine on the map you used last, tick **Start on the last map used**. [What to know first](#which-map-it-starts-on).
6. To set each map's launch rpm from a phone later, tick that. [How it works](rolling-launch.md#the-launch-rpm-from-a-phone).
7. Select **Turn on**. You can change the ticks later, under **Manage…**.

![Map switching](screenshots/map-switching.png)

Nothing changes in how the car drives yet. The tables you had are map 1, and maps 2 to 4 start as copies of them. `Ctrl+Z` takes it all
out again. If launch control or rolling launch was on by itself, this takes its place and keeps its settings.

## Tune the maps

![The launch settings, with map switching on](screenshots/map-switching-on.png)

New folders appear at the top of the table list:

- **Map Switching** has the launch and flat-foot settings, one row for each map, and a few that all the maps share.
- **Map 2**, and on the 2019–2021 WRX **Map 3** and **Map 4**, have their own copies of the tables. Edit them like any other table.

Each map has its own | All maps share
---|---
Boost targets, boost and overboost limits, wastegate duty | Rev limit
Requested torque and torque limits | MAF scaling and injectors
Ignition timing and knock advance | Cam timing
Fueling under load | Axis values, IAT compensations, and what the ECU has learned about knock

Because the ECU's knock learning carries over from one map to the next, don't use maps for different fuels without allowing for that. For
ethanol, [flex fuel](flex-fuel.md) turns the last map into an ethanol map that the ECU mixes in by itself.

To start a map from another one, select **Manage…** under **ROM features**, choose the two maps, and select **Copy**. This copies the
tables, not the launch settings.

## In the car

Do this | What happens
---|---
Stopped, engine running, foot off the gas, hold cruise **Cancel** for a second | The next map. The rev counter jumps to 1,000 rpm for map 1, 2,000 for map 2, and so on
Tap **Cancel** while stopped | The rev counter shows the map that's in use
Stopped, clutch in, foot flat | **Launch control** holds the launch rpm and pulls timing to build boost
Let the clutch out | The cut ends straight away
Clutch in with your foot flat while driving | **Flat-foot shift** holds the engine speed while you change gear
In gear, hold **Cancel** and floor it | **Rolling launch**, if it's on, holds the engine at its rpm and builds boost until you let go. [How it works, and what ends it](rolling-launch.md#in-the-car)

A map only changes while the car is stopped with your foot off the gas, and a rolling launch only works above 40 km/h (25 mph) with your
foot down, so one press of Cancel can't do both.

If the rev counter doesn't move when you tap Cancel, don't count on knowing which map you're on: turn the engine off and start it again. That
puts you on map 1, unless **Start on the last map used** is ticked.

A tune made with the first version of map switching opens with a warning that it's from an older version. Start again from the tune you had
before you turned it on.

## Which map it starts on

Every time the engine starts, it's on **map 1**, also after a stall. With **Start on the last map used** ticked, it starts on the map you
left it on, and the rev counter shows which one that is. Cranking always uses map 1.

> **Check the rev counter after you change fuel.** If you park on a map for one fuel and fill up with another, the car starts on the
> wrong map.

The map number is saved in memory the ECU keeps with the key off, next to what it has learned. If the ECU has lost that memory, as when the
battery was disconnected, or the number is damaged, it starts on map 1. After you write a ROM it could start on either, so look.
That the ECU keeps this spot with the key off comes from the chip's manual and from reading the ECU's program. **It hasn't been tried in a
car.**

## With a CVT

On [ten calibrations with a CVT](supported-cars.md#rom-features-with-a-cvt) of the 2015–2021 WRX and 2016–2018 Forester XT, you get the maps and
[flex fuel](flex-fuel.md). The rest of this page goes for them too, except for this:

- **No launch control, rolling launch or flat-foot shift.** They need a clutch. There are no launch settings, and nothing for a phone to set.
- **Requested torque** comes twice in these ROMs. A CVT car goes by the tables with **AT/CVT** in their name, so those are the ones that
  each map has. The others do nothing in this car.
- The 2019–2021 WRX gets four maps, the older cars and every Forester XT two.
- Under **Map Switching** there are three settings: **Number of Maps**, **Start on the Last Map** and **Map Change Hold Time**.

> **It has never run on a car with a CVT.** It passes the same kind of tests as on the manual cars, in an emulator that runs each
> calibration's own program. The transmission's own computer isn't in there, so nobody knows yet how it takes a change of map. The maps only
> change while the car is stopped.

Whether cruise **Cancel** gets to the ECU the same way on a car with EyeSight hasn't been checked on a car either. If the rev counter doesn't move
when you tap it while stopped, the maps can't be changed there, and the car stays on map 1.

## The launch settings

Setting | Starts at | What it does
---|---|---
Launch RPM | What you set, or 4,000 rpm | The engine speed it holds. Anything above the rev limit turns launch control off for that map
Launch Boost Target | 150 kPa (7.1 psi) | Timing is pulled until boost gets here
Launch Timing Pull per kPa | 0.5° | How hard it pulls, for each kPa that's missing
Launch Timing Pull Limit | 25° | The most it may pull. **0 turns boost building off** and keeps the rpm limit
Launch Lowest Timing | −15° | It never goes below this
Launch and Flat-Foot Pedal | 60% | The least pedal for both
Launch Top Speed | 5 km/h | Launch control works up to here
Flat-Foot Shift RPM | 4,500 rpm | The engine speed held during a shift. Above the rev limit turns it off
Flat-Foot Lowest Speed | 20 km/h | Flat-foot shift works from here up
Rolling Launch Boost Target | 150 kPa (7.1 psi) | The same as the launch one, for a rolling launch
Rolling Launch Time Limit | 0, or 5 s if you ticked it | The longest hold, for all maps. **0 turns rolling launch off**
Number of Maps | 4, or 2 on the 2015–2018 WRX. One less with [flex fuel](flex-fuel.md) | How many the Cancel button goes through, for all maps
Start on the Last Map | 0, or 1 if you ticked it | 1 starts the engine on the map used last. 0 always starts on map 1
Map Change Hold Time | 1 s | How long to hold Cancel, for all maps
Launch Timing Pull Time Limit | 8 s | The longest pull. It then needs as long again to cool down
Launch Lowest Coolant Temperature | 158 °F (70 °C) | No timing is pulled on an engine colder than this

The other rolling launch settings are the same for all maps, and [explained on its own page](rolling-launch.md#the-settings).

These are starting points, not a tune. An emulator has no turbo, so **how much boost it really makes isn't known**. Late timing makes a
lot of heat, which is hard on the turbo and the catalytic converter. The overboost cut keeps working during a launch.

## Before you write it

- [The checks](tuning.md#whats-checked-before-a-save) look at every map, and at the launch and rolling launch boost targets.
- The [Flash](flashing.md) page asks you to confirm that you can recover the ECU.
- Start with all the maps the same. Then make one small difference, and check that it does what you expect. Leave boost building for last.

A log doesn't say which map the car was on. Before you use auto-tune on a timing table, make sure the whole log was driven on that map.
The [AI helper](ai-helper.md) can read maps 2 to 4 and the launch settings, but can't change them.

## Turn it off

Select **Manage…**, then **Turn off…**. Maps 2 to 4 and the launch settings are removed. Map 1 stays as it is, and the program is the
factory one again, byte for byte.

## If it says the space is in use

An old tune can say that something is already stored in the space it needs. If it came from an earlier version of RayTuned, save it,
open it again, and turn it on then.
