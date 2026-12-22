# Tactrix OpenPort and other J2534 cables

J2534 is a standard way for Windows programs to talk to a car through a cable. RayTuned can use a J2534 cable whose driver is
installed on the PC.

For the OBDX Pro VX, use [its own guide](obdx-pro-vx.md) instead.

## Tactrix OpenPort 2.0

1. Install the OpenPort driver from [Tactrix](https://www.tactrix.com). If you use EcuFlash, you already have it.
2. Plug the cable into the car's OBD-II port and into the PC.
3. Turn the ignition on.
4. Open the cable list at the top right of RayTuned and choose the OpenPort.
5. Select **Connect**.

Close EcuFlash, RomRaider and any other program that might be using the cable first.

## Other J2534 cables

RayTuned lists the J2534 drivers it finds on the PC. A cable can work if it has:

- a **32-bit** J2534 driver, because RayTuned is a 32-bit program, and
- support for plain CAN at 500 kbps (`CAN` in the maker's list of J2534 protocols).

Only wired cables may be used to write to a car. Other brands haven't been tested with RayTuned, so try one on live data and a
ROM read long before you think about a write.

## If the cable isn't listed

1. Open the cable list again. RayTuned looks for cables each time.
2. Check that the cable shows up in Windows Device Manager when you plug it in.
3. Install or reinstall the maker's driver.

See [Troubleshooting](troubleshooting.md) for messages that come up while connecting.
