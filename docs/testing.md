# Testing RayTuned

Thanks for helping. RayTuned is in beta. Reading, logging and writing have worked on one real car, a 2020 WRX. **Writing hasn't been
tried on a car with any other kind of ECU yet.** [What's been proven](supported-cars.md#whats-been-proven) has the details.

Go through the stages in order, and stop at any stage you like. A result from stage 1 alone is worth a lot, and so is hearing that
everything worked.

> You test at your own risk. The first three stages don't change anything in the ECU. The fourth does, and it isn't for everyone.

## What you need

- A car on the [supported cars](supported-cars.md) list. Any car other than a 2019–2021 WRX tells us something new.
- A wired cable: an [OBDX Pro VX](obdx-pro-vx.md) over USB, or a [Tactrix OpenPort 2.0](other-cables.md).
- A Windows 10 or 11 laptop, and its charger.
- From stage 2 on, a charger for the car's battery.

## Without the car

1. Follow [Getting started](getting-started.md): get RayTuned, download the definitions, and try the simulator.
2. On the simulator, go through all four steps on the **Flash** page once. You'll know every screen before you're at the car.

## Stage 1: connect and log

Nothing in the car changes.

1. Turn the ignition on, choose your cable and select **Connect**.
2. Check the bottom of the window: is it the right car, with a calibration ID?
3. Open **Live**. Do the values make sense? Look at coolant temperature, battery voltage, knock correction and DAM.
4. Start the engine and check them again.
5. Select **Record**, let it run for a minute, and stop. Open the log under **Logs**.
6. Read the trouble codes on the **Codes** page. You don't have to clear them.

If you record while driving, have somebody else use the laptop, or start the recording before you set off.

## Stage 2: read the ROM

This only reads. Connect the charger, turn the ignition on, and leave the engine off.

1. On the **Flash** page, select **Read from the car**.
2. When it's done, turn the ignition off for ten seconds, connect again, and read it a second time.
3. Open one backup, then use **File**, **Compare with another ROM…** with the other. There should be no differences.
4. Copy a backup to another drive or the cloud.
5. Start the car, and check that it runs as before.

## Stage 3: test write

A test write unlocks the ECU and goes through every step up to the erase, then stops. Nothing is erased.

1. Load your backup in step 1, and choose the same file in step 2.
2. When step 3 shows no problems, select **Test write**.
3. Turn the ignition off, wait ten seconds, and start the car. It should run as before.

## Stage 4: a real write

Please ask first by [opening an issue](https://github.com/RayTheSavage/RayTunedWindowsApp/issues). One car of each kind is
enough to start with. Only do this if **all** of these are true:

- Stages 1 to 3 worked on this car, and your two backups were the same.
- A charger is on the battery, and the laptop is on its own charger.
- You can recover the ECU another way, such as on a bench, or you can do without the car until somebody can.

Then:

1. Read [Reading and writing the ECU](flashing.md) to the end, including
   [Recover a stuck ECU](flashing.md#recover-a-stuck-ecu).
2. Write your own backup first, with no changes in it. It's a full erase and write, but the car ends up with exactly what it had.
   (On the 2011–2016 non-turbo cars with an SH7058, RayTuned sees that nothing differs and writes nothing. Go on to number 4.)
3. Turn the ignition off, wait ten seconds, and start the car. Then read the ROM again and compare it with your backup.
4. If all of that worked, write a tune with one small change, such as a rev limit that's 100 rpm lower. Start the car, read the ROM
   again and compare it with your tune.
5. Write your backup back.

**If a write stops halfway, leave the ignition on and the charger connected**, and follow
[Recover a stuck ECU](flashing.md#recover-a-stuck-ecu).

## The ROM features

[Launch control](launch-control.md), [rolling launch](rolling-launch.md), [map switching](map-switching.md), [flex fuel](flex-fuel.md)
and the [DAM warning light](dam-warning-light.md) put code in the ECU that isn't Subaru's. They're for the 2015–2021 WRX with a manual gearbox. Map switching, flex fuel and the light are also there for
[ten calibrations with a CVT](supported-cars.md#rom-features-with-a-cvt), and all but rolling launch for
[eleven of the BRZ, FR-S and 86](brz-frs-86.md#which-cars). Only a car with calibration `LF9G002T`
has run any of it. [What's been proven](supported-cars.md#whats-been-proven) says which parts.

You can turn them on in a copy of your tune and look through the settings without writing anything. If you'd like to try one in the car:

1. Go through stage 4 first. **Then ask before you write a tune with one of these in it**, whichever calibration you have.
2. With `LF9G002T`, start with rolling launch, which has run in a car. With any other manual car, start with launch control by itself, which
   adds little code. With a CVT, start with the DAM warning light, which adds the least.
3. Read [If something goes wrong](launch-control.md#if-something-goes-wrong), and the page of the feature you're trying, before you write.
4. Flex fuel needs an ethanol sensor. Watch the mixture on [the first drives](flex-fuel.md#the-first-drives).
5. With the DAM warning light (IAM on a BRZ, FR-S or 86), tell us whether the check engine light flashes three times just after the engine starts.
6. With map switching on a CVT, leave all the maps the same at first. Tell us whether the rev counter moves when you tap Cancel while stopped,
   whether your car has EyeSight, and whether a warning light comes on.
7. With a BRZ, FR-S or 86, first write your own backup back and tell us that it worked, because nobody has written one of these cars with RayTuned
   yet. After that, start with the IAM warning light.

A 2015–2018 WRX, or a BRZ, FR-S or 86, with any of them would tell us the most, and so would any of these cars with an ethanol sensor.

[Boost by gear](boost-by-gear.md) adds no code. It's a factory table, so it's a tune change like any other.

[Pops and bangs](pops-and-bangs.md) adds no code either, but it's hard on the catalytic converter and the turbo. If you want to try it, start
with Mild, and tell us how it sounds and which exhaust you have.

## The AI helper

You're welcome to try the [AI helper](ai-helper.md) on a log. Its suggestions haven't been tried in a car, so please don't write
one to a car as part of this test.

## Tell us how it went

**It worked:** [fill in the short form](https://github.com/RayTheSavage/RayTunedWindowsApp/issues/new?template=car_report.yml),
or select **Tell us what worked** under **Options**.

**It didn't:** in RayTuned, open **Help**, **Report a problem…** The same button shows up when a connection, a read or a write
fails.

![A problem report](screenshots/report.png)

1. Say what you did, and what happened instead of what you expected.
2. Read the report. Everything that would be shared is in the window, and nothing is sent from there.
3. Select **Copy and open GitHub**, and paste it into the last box of the form. Anyone can read what's posted there. Without a
   GitHub account, select **Save…** and send the file to the person who gave you RayTuned.

A log helps when the values look wrong. Attach the `.csv`.

**Please never post a ROM, a full VIN, or the connection traffic.**

## Getting the next version

RayTuned looks for a new version once a day, and says so at the bottom of the window. It never installs one by itself. To
update, close RayTuned and put the new `RayTuned.exe` in place of the old one. Your definitions, logs and backups stay where
they are.
