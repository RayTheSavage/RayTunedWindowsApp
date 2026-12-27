# Flex fuel

Mix ethanol into your pump gas without writing another tune each time. The ECU reads how much there is from a sensor you add, gives the
engine the fuel that mixture needs, and mixes in a second set of boost, timing and fuel tables as the content goes up.

> **It has never run in a real ECU.** It passes every test in an emulator that runs each ROM's own program, with sensors that work, fail and
> send nonsense. A wrong ethanol reading gives the engine the wrong amount of fuel, which can damage it. Like
> [map switching](map-switching.md), it adds code, and a fault in that could make the engine stall or not start.
> [What could go wrong](launch-control.md#if-something-goes-wrong). Try it on a bench ECU first, and have your backup ready.

It works on the 2015–2021 WRX with a manual gearbox, but not on every calibration that has the other features:
[which ones](launch-control.md#which-cars). It's also there for
[ten calibrations with a CVT](supported-cars.md#rom-features-with-a-cvt), but only with a **0–5 V sensor**, not with a CAN box. The 2013–2020
BRZ, FR-S and 86 have it too, with either: [what's different there](brz-frs-86.md#flex-fuel).

## What you need

An **ethanol content sensor** in the fuel line, with a box that turns its signal into one of these:

Sensor | How it's connected | What it costs you
---|---|---
**CAN box** | To the same CAN bus as the ECU. Zeitronix ECA-2 CAN, Total Racing Products' kit and their Mission Control are ready to pick, and you can describe any other | Nothing. The ECU listens in a place meant for the automatic gearbox, which a manual car doesn't have. **A car with a CVT needs that place itself, so it can't have a CAN box**
**0–5 V on a tumble valve wire**, left or right | In place of that side's position signal | The ECU goes by the other side for both, so that one has to stay connected and work
**0–5 V on the rear O2 wire** | In place of the rear O2 sensor's signal | The ECU can't check the catalytic converter any more. Codes for the rear O2 sensor or the catalyst may come on, and the car may not pass an emissions test

These are the wires of a WRX or Forester. A [BRZ, FR-S or 86](brz-frs-86.md#flex-fuel) has another one. Look them up in the wiring diagram for your own car, and never put more than 5 V on one.

**The EGR valve can't be used.** It's a stepper motor, so it has no 0–5 V wire to the ECU. **COBB's CAN gateway** may work as another box,
but COBB hasn't published what it sends, so someone has to look at that on a car first.

**The factory fuel system** can feed the engine up to about 30% ethanol, going by COBB's guide for the WRX. More needs a bigger pump, and
often bigger injectors.

## Turn it on

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Flex fuel**.
3. Pick your sensor. For a wire, fill in its voltage at 0% and at 100%. They're often 0 and 5 V, or 0.5 and 4.5 V.
4. Leave the percentages as they are to start with, and select **Turn on**. `Ctrl+Z` undoes it.

![Flex fuel](screenshots/flex-fuel.png)

It's part of map switching, and turns that on too. The **last map becomes the ethanol map**, so the cruise Cancel button goes through one
map less: three on the 2019–2021 WRX, and only map 1 on the 2015–2018 one. It starts as a copy of your own tables, or keeps what you had in
that map. Launch control, rolling launch, boost by gear and the launch rpm from a phone all work with it.

## What it does with the ethanol content

Ethanol | Tables | Fuel
---|---|---
Up to 10% | The map you picked | Follows the content
10% to 30% | A mix of that map and the ethanol map. Halfway, at 20%, it's half of each | Follows the content
30% to 35% | The ethanol map | Follows the content
Over 35% | Back to the map you picked, because the fuel system may not keep up | Follows the content
No reading, or one that can't be right | Back to the map you picked, within about three seconds | Stays as it was

You can change these percentages under **Manage…**. The ECU takes its time to follow the sensor, about 2% a second, so a bad moment in the
signal doesn't upset the engine.

It remembers the last good reading with the key off. After you write a ROM, or after the battery was off, it takes the first good one at once.
Until then it goes by 10%.

**Cranking fuel isn't changed.** The code sleeps until the engine runs. At 30% ethanol, cranking gets about 8% too little, which may take
a little longer to start in the cold. For much more than that, raise the **Cranking Fuel Pulse Width** tables yourself.

## In the car

Tap cruise **Cancel** while stopped, with the engine running. The rev counter shows the map, then the ethanol content: 1,000 rpm for each
10%, up to 8,000. Pump gas with 10% shows 1,000. **If it drops to 0 there, the ECU has no reading.**

## In live data and logs

![The ethanol in live data](screenshots/flex-fuel-live.png)

When you connect, RayTuned asks the ECU whether its tune has flex fuel. If it does, these channels are there, and the first four are in the
automatic set:

| Channel | What it is |
|---|---|
| **Ethanol Content** | What the ECU goes by, in % |
| **Ethanol Sensor Status** | Good, waiting, lost, or over the limit. In a log file it's a number: 0 waiting, 1 good, 2 lost, 3 over the limit |
| **Ethanol Map Mix** | How much of the ethanol map is in use. 0% is the map you picked |
| **Ethanol Fuel Added** | Compared with pump gas with 10% ethanol. Pure gasoline shows about -4% |
| **Ethanol Sensor Voltage** | What a sensor on a wire puts out. Always 0 with a CAN box |
| **Ethanol CAN Slot** | 1 to 3 while the ECU listens for a CAN box. For finding faults |

- **Waiting** and **lost** mean the content isn't a live reading. It's the last number the ECU had, so it's shown faint.
- They're empty with the engine off, because the ECU only works them out while it runs.
- If you choose your own channels, the content always comes with its status.
- An alarm goes off when the sensor is lost, or when there's more ethanol than the tune allows. The [log check](log-review.md) looks for both.
- AFR stays on the gasoline scale, where 14.7 is lambda 1, whatever is in the tank.

To see it without a car, turn on flex fuel in a tune and connect to the simulator.

## Tune it

![The fuel for each ethanol content](screenshots/flex-fuel-on.png)

- **Ethanol Map** is a folder with its own copy of every table that a [map](map-switching.md#tune-the-maps) has, with names that end in
  **[Ethanol]**. Set it up for the most ethanol you'll use. The ECU works out everything between.
- **Ethanol Fuel Correction**, under **Flex Fuel**, is the extra fuel for each ethanol content, compared with the 10% in pump gas. It's worked out from
  how much air each fuel burns. If the fuel trims move when the ethanol content does, correct it here.
- **Ethanol Before the First Reading** is what the ECU goes by until it has one.

Don't scale the injectors or the fuel targets for ethanol yourself. That would count it twice.

## The first drives

1. Leave the ethanol map the same as map 1.
2. Compare the ethanol content in live data, or on the rev counter, with what the sensor's own display or app says. Don't drive until they agree.
3. On pump gas, log **AFR**, **short term** and **long term fuel trim**. They should be as they were without flex fuel.
4. With the engine running at a stop, unplug the sensor and wait five seconds. The status should turn to **lost**, a tap on Cancel should show
   the map and then 0, and the engine should keep running as it was. If it still says **good**, stop: the ECU can't tell that the sensor is gone. What each wire reads with nothing
   on it hasn't been measured on a car.
5. Add a little ethanol, drive, and look at the trims again. They should stay about the same.
6. Only then add timing and boost to the ethanol map, a little at a time.

## Turn it off

Select **Manage…**, then **Turn off…**. Map switching stays on. The last map keeps the ethanol map's tables, so Cancel skips it until you
raise **Number of Maps** under **Map Switching**. Copy another map to it first if you want to use it on pump gas.

Turning off map switching takes all of it out.
