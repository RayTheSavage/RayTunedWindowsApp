# Live data and logging

![Live values during a pull](screenshots/live.png)

Connect to the car and open **Live**. Each value shows its lowest and highest reading under it. **Reset peaks** clears them.

Select a value to add it to the graph or take it off. The list at the top right sets how much time the graph shows.

## Where the values come from

RayTuned reads the ECU's own values (SUBUDS) when it has a logger definition for the ECU. That's how you get knock correction,
DAM, target boost and commanded fuel. If no logger definition matches, it reads the standard OBD-II values instead, and says so:
those don't include knock.

**With a tune in the car:** some tunes change the ID the ECU gives. RayTuned then goes by the calibration, and the live screen says
**matched by calibration**. If it can't be sure which addresses are your ECU's, it reads the standard values and says that a tune changed the ID.
It doesn't guess, because a guess could show another car's knock.

The [supported cars](supported-cars.md) page says which cars have the ECU's own values.

## Choose the channels

Select **Channels…**

![Choosing channels](screenshots/live-channels.png)

- **Use automatic** picks everything you need to tune the whole map from one log. It's what you get until you choose yourself.
- Pick your own set when you're after one thing. Fewer channels make the less important ones update more often. On a 2015–2021 WRX the
  main ones, such as engine speed, boost, timing and knock, stay fast either way.
- **Save as set…** keeps a set under a name, such as *Full throttle* or *MAF scaling*.

The automatic set has both sides of everything you tune: what the ECU asked for, and what the engine did. A car only gets the
channels it has. On a 2020 WRX that's 28.

| To tune | It logs |
|---|---|
| **Fuel** | Measured lambda, closed-loop target, short- and long-term trims, airflow, MAF voltage, fuel rail pressure and its target, injector pulse width |
| **Boost** | Boost, target boost, wastegate duty, target torque |
| **Timing** | Ignition timing, DAM (IAM on a BRZ, FR-S or 86), feedback knock, fine knock |
| **Cams (AVCS)** | Intake and exhaust cam angle, each with its target |
| **Everything** | Engine speed, load, pedal, throttle, coolant, intake air, oil if the car has it, barometric pressure, vehicle speed |
| **Flex fuel** | Ethanol content, sensor status, ethanol map mix, fuel added. Only when the tune in the car has [flex fuel](flex-fuel.md#in-live-data-and-logs) |

If you choose your own channels, keep engine speed, airflow and what the table is looked up by, or the log can't be shown on it.
Target boost and wastegate duty on a WRX are looked up by **target torque**.

> The closed-loop target on a WRX isn't its full-throttle fuel target. It stays near 0.96 while the engine runs much richer. At
> full throttle, compare the measured lambda with your open-loop fueling table.

## Tune the cams

1. Log a drive with the automatic set.
2. Open **Intake Cam Target** or **Exhaust Cam Target**. The logged cam angle shows under each target by itself.
3. To see which target the ECU was using, choose **Intake cam target** or **Exhaust cam target** beside **Log**.

![The logged cam angle under each target](screenshots/live-on-cams.png)

A WRX has several of these tables: for the TGVs open or closed, for a high pedal, and for sea level or altitude. The one whose
numbers match the logged target is the one the ECU was using. If the cam doesn't reach its target, asking for more won't help.

The angle is from bank 1. Bank 2 is under **Channels…** if you want to compare them.

## Watch for knock

The **Knock** panel shows what the ECU is doing about knock, now and at its worst:

| Value | What it means |
|---|---|
| **Feedback knock** | Timing the ECU is pulling right now, in degrees |
| **Fine knock** | Timing it has learned to pull at this engine speed and load |
| **DAM** | How much of its timing advance the ECU trusts. 1.00 is full. An FR-S, BRZ or 86 calls it IAM, and it starts at 0.70 after a reset or a write |

Each knock event is listed with its time, engine speed and load.

## Alarms

![Alarms](screenshots/live-alarms.png)

Alarms work on every page while the car is connected. An alarm plays a sound, shows a banner, and puts a marker in the log
being recorded. Select **Alarms…** to change the limits or turn one off. These are the starting limits:

| Alarm | Goes off when |
|---|---|
| **Knock** | Timing is pulled by 2.1° or more |
| **Lean fuel** | Leaner than 12.5 AFR under load, or 13.5 on a car without a turbo |
| **High boost** | Over 22 psi, or 4 psi over target |
| **Heat** | Coolant 225 °F, oil 265 °F, or intake air 140 °F under load |
| **Ethanol** | With flex fuel: the sensor was lost, or there's more ethanol than the tune allows, for 2 seconds |

**Hear it** plays each sound, so you know them before you drive. An alarm needs its channel to be in the set you're logging.
Alarms are a help, not protection: they can't stop the engine, and they don't replace watching the log.

## Record a log

1. Select **Record** at the top right, or press `Ctrl+D`.
2. Drive.
3. Press `Ctrl+M`, or **Add marker**, to mark a moment you want to find later.
4. Press `Ctrl+D` again to stop.

The bar at the bottom shows the time, the number of samples and the file name. The PC is kept awake while a car is connected.

Logs are CSV files in the RomRaider layout, so other programs can open them. **File**, **Open the data folder** shows where
they are. Before you send a log to somebody, read [Files and privacy](files-and-privacy.md#sharing-a-log).

> Never look at the laptop while you drive. Have somebody else watch it, and do pulls only where it's legal and safe.

## How fast it reads

The number at the bottom right, such as **25 new readings/s**, is how often the car has something new to tell you. Rest the
pointer on it for the details.

Engine ECUs repeat themselves. A 2020 WRX sends its fast channels 100 times a second but only works out new values about 25 times
a second, so three of every four messages are repeats. RayTuned counts only the new ones, because the higher number would say
nothing about how much you can see. A faster cable can't raise it: the ECU sets the pace.

- **With the engine off** almost nothing changes, so there's nothing to measure and it says **values not changing**.
- **The fast channels** are the ones that matter most in a pull, such as engine speed, boost, timing and knock. The others are read
  less often. Choose fewer channels to get more of them into the fast set.
- **A log can have more rows than that.** A row is written whenever any value changes, and the channels don't all change at the
  same moment.

## Use a wideband

RayTuned can take its air/fuel readings from a wideband controller on a serial port instead of the ECU's sensor.

1. Turn on the controller's serial output. Its manual says how.
2. Under **Options**, **Air/fuel readings come from**, choose **A wideband controller on a serial port**.
3. Choose the controller (AEM X-Series, 14Point7 Spartan or SLC, or Zeitronix Zt-2 or Zt-3) and its port, then test it.

The test shows the reading it gets. If the wideband stops sending while you log, its column is left empty, so old numbers are
never written as if they were new.
