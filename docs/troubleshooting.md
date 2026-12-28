# Troubleshooting

Find the message you see. If it isn't here, open **Help**, **Report a problem…** in RayTuned. It puts together what's needed, and
[Testing RayTuned](testing.md#tell-us-how-it-went) says what to do with it.

## Connecting

| Message | What to do |
|---|---|
| **No cable found** | Plug the cable in and open the cable list again. If it still isn't there, look for it in Windows Device Manager. A J2534 cable needs its maker's driver |
| **COM5 is already in use** | Another program has the cable open. Close OBDX Pro Manager, FastECU and any other OBD program, then connect again |
| **The OBDX Pro VX didn't answer in DVI mode** | Unplug it from USB and from the car, wait ten seconds, and plug both back in. If it still happens, [update its firmware](obdx-pro-vx.md#update-the-firmware) |
| **The cable is connected, but the ECU didn't answer** | Turn the ignition on. Push the plug all the way into the OBD-II port |
| **Couldn't connect** | Check the ignition, the plug, and that no other tuning program is using the cable |
| **J2534 … failed** | The cable's driver reported a problem. Unplug the cable, plug it back in, and try again. If that doesn't help, reinstall its driver |

Still stuck? **Options**, **Connection help**, **Show connection traffic** records what's sent and received while the window is
open. It can include the VIN, so check it before you share it.

## Live data

| What you see | What to do |
|---|---|
| **The ECU isn't answering** | The ignition is off or the cable came loose |
| **Reading standard OBD-II values. No logger definition matches this ECU** | Update the definitions under **Options**. If it stays, this ECU has no logger definition yet, so knock and DAM aren't available |
| **A tune changed this ECU's ID, so knock isn't available** | RayTuned can't be sure which addresses are your ECU's, so it doesn't guess. Send a [problem report](testing.md) with your calibration ID, and that car can be added |
| Values look wrong | Under **Options**, **Connection help**, select **Read the ECU's identifiers** and include the result in an issue. Leave out the VIN |
| Readings come in slowly | Log fewer channels, under **Channels…** |
| **Something is sending on that port, but not in this controller's format** | Choose the right wideband controller under **Options**, and check its serial output setting |
| **Nothing came in on that port** | The wideband is off, its serial output is off, or it's another port |

## Opening a ROM

| Message | What to do |
|---|---|
| **None of your definition folders has a definition for it** | Update the definitions. If there's still none, nobody has published one for that calibration. You can still back up and restore the car |
| **RayTuned doesn't recognize this file** | It isn't a ROM from a supported ECU, it's incomplete, or another tool has encrypted it |
| **This definition is for a ROM changed by another tuner** | Its tables would point at the wrong places on a factory ROM. Choose another definition |
| **… is a factory ROM. Pick another name** | RayTuned doesn't save over a factory ROM, so you always have the original. Save the tune under a new name |

## Reading and writing

Unless a message says that the ECU was erased, nothing in the car has changed.

| Message | What to do |
|---|---|
| **The battery is at … V. It needs at least 12.0 V** | Put a charger on the battery and select **Check again** |
| **The engine is running** | Turn it off, then turn the ignition back on |
| **Reading the battery voltage and engine speed…** | Wait a moment. The buttons turn on when RayTuned knows both |
| **The file is for calibration …, but this ECU has …** | The file isn't made for this car. Only go on if you know exactly why it differs |
| **… a different kind of ECU** | The file can't go into this car |
| **… is encrypted by another tuning tool** | RayTuned writes only plain ROMs. Read the ROM from the car, or use a file saved by RayTuned |
| **… so it can't tell how to read it** | The ECU didn't report a calibration or an ID that RayTuned knows. Send a [problem report](testing.md) with that message, and the car can be added |
| **RayTuned doesn't write to 2022 and newer cars yet** | There's no way around this one |
| **RayTuned couldn't confirm the ECU's type, so it won't write** | Turn the ignition off for ten seconds, connect again and retry. If it stays, please open an issue |
| **The ECU refused the programming session** | The voltage is out of range, or the engine is running or the car is moving |
| **Incomplete: the ECU stopped answering** (while reading) | The file was saved but can't be used as a backup. Check the cable and the charger, and read again |
| **The ECU was erased and the write didn't finish** | **Leave the ignition on and the charger connected**, and write again now. If the connection is gone, see [Recover a stuck ECU](flashing.md#recover-a-stuck-ecu) |
| **ROM checksum error** (after a write) | Keep the ignition on and select **Write the backup back…** |

`flash-log.txt` in the [data folder](files-and-privacy.md) has the steps of every read and write. **Report a problem…** puts the
latest ones in the report.

## The program

| What you see | What to do |
|---|---|
| Windows warns before it opens | RayTuned isn't code-signed. Only run a copy from this repository or one you built |
| **Closing now would leave the car unable to start** | A write is running. Wait until it has finished |
| Definitions won't update | Check the internet connection. The ones you have keep working |
