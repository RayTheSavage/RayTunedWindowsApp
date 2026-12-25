# Boost by gear

Less boost in the gears you pick, so the car doesn't just spin its tires in 1st and 2nd, and all of it higher up.

The ECU already has what this needs: a **torque limit for each gear**. The factory set it as high as the car ever asks for, 350 Nm
(258 lb-ft) in every gear, so it does nothing. The table is called **Transmission Torque Limit by Gear (Manual)**, and Jengacat's
definitions have it since December 2026. If yours are older, RayTuned finds it in the ROM. Nothing is added to the program, so it's no
riskier than a change to any other table.

> **It hasn't been tried on a car yet.** It has only run in an emulator, on the real program from the ROM. Start with one gear, and check
> it in a log.

It works on the **2015–2021 WRX with a manual gearbox**. The ECU doesn't use the table with an automatic.

## How it works

The ECU looks up its boost target and wastegate duty with the torque it's asking for. In a gear with a lower limit it asks for less
torque, so it aims for less boost. It also closes the throttle a little.

So you set torque, not boost. RayTuned shows what it comes to: open **Boost by gear** and look at **Highest boost target**. With the
factory's Target Boost table:

Torque limit | Highest boost target
---|---
258 lb-ft, as it comes | 15.9 psi
240 lb-ft | 15.2 psi
220 lb-ft | 12.7 psi
200 lb-ft | 11.3 psi

These come from your own Target Boost table, so your tune will have others. The ECU still adjusts the target for intake temperature and
altitude, as it always does.

## Set it up

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **Boost by gear**, then **Open the table**.
3. Lower the gears you want. `Ctrl+Z` undoes it.

![A lower torque limit in the first three gears](screenshots/boost-by-gear-on.png)

Open **Boost by gear** again to see the boost each gear gets now.

![What each gear gets](screenshots/boost-by-gear.png)

To turn it off, select the whole table and **Reset**.

## Which row counts

When | Row
---|---
Driving, clutch out | The gear you're in
Clutch in | The last gear, for as long as the revs stay up
Stopped, launching or pulling away | **Stopped**

**Stopped** counts until the car is moving fast enough for 1st gear: about 10 mph at 4,000 rpm. Leave it alone if you only want less boost
once you're rolling. Lower it too if the tires already spin as you pull away.

The ECU works out the gear from the car's speed and the engine speed, so it expects the factory gear ratios and tire size. If you changed
either by a lot, it can pick the wrong row.

If your tune raises the other torque limits past 258 lb-ft, raise this one too in the gears that should get it. It holds torque there
otherwise.

If the ECU finds certain faults, it stops using the table, and every gear gets full torque again.

## With launch control, rolling launch and map switching

It goes with all of them.

- **[Launch control](launch-control.md) and [rolling launch](rolling-launch.md):** the launch uses **Stopped**, and a rolling launch uses
  the gear you're in. If that limit is too low for the launch boost target, boost may never get there, and timing stays pulled until
  the time limit. RayTuned warns you about that when you save.
- **[Map switching](map-switching.md):** all four maps share the same limits. The boost can still differ, because each map has its own
  Target Boost table.

## Check it in a log

Log **Target Boost**, **Engine Speed** and **Vehicle Speed**, and do a full-throttle pull in the gear you lowered and in the next one. The
target should be lower in the first, and back to normal in the second within about a tenth of a second.

The wastegate's spring sets the least boost the turbo makes. A target under that can't be reached.

The [AI helper](ai-helper.md) can read the limits, but can't change them.
