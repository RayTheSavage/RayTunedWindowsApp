# Reading and writing the ECU

Everything that reads or writes the ECU is on the **Flash** page. It has four steps, from top to bottom.

> **Read this page before you write to a car.** Once the erase starts, it can't be stopped, and the car can't start until the
> write has finished. Reading and writing have worked on one real car so far, a 2020 WRX: see
> [what's been proven](supported-cars.md#whats-been-proven). For a first write on any other kind of car, use a bench ECU or have
> another way to recover it.

In a real car, the page also shows a note in amber when RayTuned hasn't written to a real car of that kind yet.

Practice first: choose **Simulator** in the cable list and go through all four steps. No car is changed.

![Ready to write, on the simulator](screenshots/flash-ready.png)

## Before you start

- **Put a charger on the battery.** RayTuned needs at least 12 V, and the battery drains while the ignition is on.
- **Ignition on, engine off.**
- Turn off the fans, lights and radio.
- Plug the laptop into its own charger.
- Use a **wired** cable. RayTuned never writes over Bluetooth.
- Allow enough time. Reading and writing each take a few minutes.

## 1. Back up the car's ROM

1. Connect to the car.
2. Select **Read from the car**. This only reads. Nothing in the car changes.
3. When it's done, select **Show file** and copy the backup to another drive or the cloud as well.

RayTuned checks the backup as soon as it's read, and says whether it's a factory ROM, a tune, or damaged. If you already have
a backup of this car, load it with **Use a saved backup…**

Keep this file for as long as you have the car. It's how you get back to where you started.

After a read, the ECU may stay in its reading mode. Either write now, or turn the ignition off for ten seconds and connect
again.

## 2. Choose what to write

- **The open tune** is the file you're editing. Save it first, so there's a file of exactly what goes into the car.
- **Another file** is any ROM on your PC.

## 3. Check

RayTuned checks everything it can before the **Write** button works:

| Check | Why |
|---|---|
| The file is a complete ROM with right checksums | A damaged file would leave the car unable to run |
| No large change to fuel, timing, rev limit or boost stands out | Catches slips. It's a warning, not a stop |
| The file matches the ECU's calibration | The wrong one can stop the car from running. If it differs, you have to say you're sure |
| The cable is wired | A dropped wireless link in the middle of a write is not recoverable by itself |
| The battery is at 12 V or more | The ECU can fail to write when the voltage is low |
| The engine is off | The ECU can't be written while it's running |
| There's a complete backup | You need one to go back. Without it, you have to accept the risk |
| [Launch control](launch-control.md), [rolling launch](rolling-launch.md), [map switching](map-switching.md), [flex fuel](flex-fuel.md) or the [DAM warning light](dam-warning-light.md) is on | Only if one is. They add code to the ECU, and have run on one car at most, so you have to say that you can recover this one |

A file for a **different kind of ECU** is always refused. So is a WRX's file for an Ascent, or the other way around: that ECU would take it, and then not start.

**Check again** reads the battery voltage and the engine speed again.

## Test write

**Test write** goes through a real write up to the erase, then stops. It unlocks the ECU, confirms its type and prepares it.
Nothing in the car changes.

![A test write that passed](screenshots/flash-test.png)

Always do this before the first write on a car. Afterward, turn the ignition off, wait ten seconds, turn it back on, and
connect again.

A test can't show that the erase and the write themselves will work. It does show that RayTuned can talk to this ECU, unlock
it, confirm its type and get it ready.

## 4. Write

1. Select **Write to the car…** and read the question that comes up.

   ![The last question before a write](screenshots/flash-confirm.png)

2. Select **Erase and write**.
3. **Don't touch the cable, the key or the laptop** until it says it's finished.
4. Turn the ignition off, wait ten seconds, and turn it back on.

![A finished write](screenshots/flash-done.png)

What RayTuned does in that time:

1. Checks the engine and the ECU's type once more. If it can't confirm the type, nothing is erased.
2. Unlocks the ECU and prepares it.
3. Erases the ECU and writes the new ROM. If the cable misses a beat, that piece is sent again.
4. Asks the ECU to check the result. It says **Finished** only when the ECU's own checksum is right.

Every write is recorded in [History](history.md), and the steps are saved in `flash-log.txt` in the
[data folder](files-and-privacy.md). If one fails, **Report a problem…** puts them in a [report](testing.md#tell-us-how-it-went).

After the first start, let the engine idle and warm up. Then record a log and look for knock and fuel before you go to full
throttle.

## Go back to your backup

1. Load the backup in step 1, if it isn't there already.
2. Connect to the car.
3. Select **Write the backup back…**

It goes through the same checks as any other write.

## Recover a stuck ECU

If a write was cut off, the car won't start and the ECU won't connect in the normal way. It's usually waiting for a program, and
can still be written.

1. **Leave the ignition on** and the charger connected, if you can.
2. If RayTuned is still connected, just select **Write to the car…** again.
3. If the connection is gone, disconnect, load your backup in step 1, and select **Recover a stuck ECU…**

RayTuned first checks that the ECU really is waiting. If it's running normally, nothing is written.

If the ECU doesn't answer at all, check the cable, the ignition and the charger, then try again. If it still doesn't, the ECU
needs to be recovered on a bench by somebody with the tools for it.

## Cars that can't be written

- **2022 and newer cars** are never written, whatever their calibration. Some of them can be read.
- **The 2011–2016 non-turbo cars with an SH7058** can only be written with a ROM whose first 32 KB match what's already in the
  car. RayTuned never erases that part, because it holds the way back in after a failed write.
- **ROMs from other tuning tools** are often encrypted, and RayTuned refuses them. It writes plain ROMs only.

The full list is on [Supported cars](supported-cars.md).
