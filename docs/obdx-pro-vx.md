# Getting started with the OBDX Pro VX

The OBDX Pro VX is a small OBD-II adapter made by [OBDX Pro](https://obdxpro.com/product/obdx-pro-vx/). RayTuned talks to it
directly over USB, in the adapter's own fast mode, so there's no extra driver or software in between.

This guide goes from the box to live data, and then to reading your ROM.

## At a glance

| | |
|---|---|
| Works with RayTuned over | **USB only.** Its Bluetooth and Wi-Fi are for other apps |
| Driver | None on Windows 10 and 11 |
| Does | Live data, logging, trouble codes, reading the ROM, writing the ROM |
| Shows up in RayTuned as | `OBDX Pro VX (COM5)`. Your number may differ |

OBDX Pro also makes the FT, GT and VT. RayTuned is made for the **VX**; the others haven't been tested.

## Before you start

- Install RayTuned and download the definitions: [Getting started](getting-started.md).
- Have a USB data cable that fits the adapter. Some cables only charge; those won't work.
- Update the adapter's firmware if it's new or has been in a drawer for a while (below).

### Update the firmware

1. Get **OBDX Pro Manager** from [OBDX Pro's downloads page](https://obdxpro.com/downloads/).
2. Connect the adapter to the PC with USB.
3. Open OBDX Pro Manager, sign in or continue as a guest, and install the update it offers.
4. **Close OBDX Pro Manager.** Only one program can use the adapter at a time.

OBDX Pro's own [setup guide](https://obdxpro.com/setup/) covers this in more detail.

## Connect to the car

1. **Turn the ignition on.** The engine can be off. If you're going to read or write the ROM, leave it off.
2. **Plug the adapter into the car's OBD-II port**, under the dash on the driver's side. Its Power light comes on.
3. **Connect the USB cable** from the adapter to the PC.
4. **Open the cable list** at the top right of RayTuned and choose **OBDX Pro VX**. The list looks for cables each time you
   open it, so there's no need to restart RayTuned.
5. **Select Connect.**

![The cable list with an OBDX Pro VX](screenshots/cable-obdx.png)

The first time, RayTuned asks you to accept that you use it at your own risk. After a few seconds the bar at the bottom shows
the car, its calibration ID, the cable and the battery voltage.

If OBDX Pro's J2534 driver is on the PC too, the adapter may be listed twice. Choose the one with the **COM** port.

### What the lights mean

| Light | What it does |
|---|---|
| **Power** | On when the adapter has power from the car or from USB |
| **Status** | Flashes blue until something connects. It's **off** while a PC program is using it, and that's normal |
| **OBD** | Flashes while it's talking to the car or to RayTuned |

## Check that it works

Open **Live**. Values should be moving within a few seconds.

![Live values from the simulator](screenshots/live.png)

With the ignition on and the engine off, engine speed is 0 and the battery is around 12 V. Start the engine and engine speed
should follow the tachometer.

The bar at the bottom says how many channels are being read and how many [new readings a second](logging.md#how-fast-it-reads)
come from the car. With the engine off it says **values not changing**, and that's normal. If it says it's reading standard
OBD-II values, no logger definition matches your ECU, and knock isn't available. See [Live data and logging](logging.md).

## Record your first log

1. Warm the engine up.
2. Select **Record** at the top right, or press `Ctrl+D`.
3. Drive. Have someone else watch the screen.
4. Select **Stop**.
5. Open **Logs** to see [what the log says](log-review.md).

## Read your car's ROM

Do this before anything else that could change the car. It only reads.

1. Turn the engine **off** and leave the ignition **on**.
2. Put a charger on the battery.
3. Open **Flash** and select **Read from the car**.
4. Wait for it to finish, then copy the saved file somewhere safe as well.

The full steps, and how to write a tune, are in [Reading and writing the ECU](flashing.md).

## Good habits

- **Use USB for everything.** RayTuned never reads or writes over Bluetooth.
- **Close other tuning and OBD programs** before you connect.
- **Unplug it when you're done.** OBDX Pro says not to leave it in the port for good: it uses the car's battery.
- **While writing, don't touch it.** Put the laptop somewhere it can't slide, and keep the cable out of the way of your feet.
- Keep it dry, and don't use it on a 24 V vehicle.

## If it doesn't work

| What you see | What to do |
|---|---|
| The adapter isn't in the list | Open the list again. Try another USB cable and another port. Look in Windows Device Manager under *Ports (COM & LPT)*: if nothing appears there when you plug it in, the PC doesn't see the adapter |
| **COM5 is already in use** | Something else has the adapter open. Close OBDX Pro Manager, FastECU and any other OBD program, then connect again |
| **The OBDX Pro VX didn't answer in DVI mode** | Unplug it from USB **and** from the car, wait ten seconds, plug both back in, then connect. If it still happens, update the firmware |
| **The cable is connected, but the ECU didn't answer** | The adapter is fine, but the car isn't answering. Turn the ignition on, and push the adapter all the way into the port |
| **The ECU isn't answering** while logging | The ignition went off or the adapter came loose |
| Values appear, but no knock or DAM | Your ECU has no logger definition yet, or those channels aren't chosen. See [Channels](logging.md#choose-the-channels) |

More messages are in [Troubleshooting](troubleshooting.md).

*OBDX Pro and OBDX Pro VX are names of their owner. RayTuned isn't made by or connected with OBDX Pro.*
