# DAM warning light

RayTuned can make the check engine light flash while DAM is under 1.00, so you know the engine has knocked without watching a log.

DAM is how much of its extra timing the ECU trusts the fuel with. 1.00 is all of it. When the engine knocks more than a little, the ECU
lowers it, and brings it back up after some driving without knock.

A BRZ, FR-S or 86 calls it **IAM**, so on those cars RayTuned calls this the **IAM warning light**.

> **It has run on one car**, a 2020 WRX with calibration `LF9G002T`, for a few days. The check engine light flashed after a start, and the engine didn't
> stall. Nobody has seen low DAM flash it in a car yet, because that engine hasn't knocked. On every other calibration it has only run in an
> emulator, on the real program from the ROM. Unlike a change to a table, it adds code. If that code has a fault, the engine may stall or not start. The code sleeps while the engine is off, so you should still be able to write
> another ROM, but nobody has tried that.
> [What could go wrong](launch-control.md#if-something-goes-wrong). Have your backup ready, and another way to recover the ECU if you can.

It works on the 2015–2021 WRX with a [manual gearbox](launch-control.md#which-cars), and on the 2015–2021 WRX and 2016–2018 Forester XT
with a [CVT](supported-cars.md#rom-features-with-a-cvt). It's also there for the 2013–2020 [BRZ, FR-S and 86](brz-frs-86.md#dam-warning-light), where the table
below is called Knock Learning Initial Value.

## Set DAM Initial Value to 1

**If the tune doesn't start DAM at 1, the light flashes on every drive until DAM has climbed to 1.00.** The factory ROM starts it at 0.69,
and goes back to that every time you turn the key. RayTuned tells you what your tune starts at when you turn the light on, and again when
you save.

The table is **DAM Initial Value**. Type `1` and press `Enter`.

With it at 1, the ECU runs full timing from the first start instead of checking the fuel first. That's fine on a tune and fuel you've
logged without knock. After a new tune or a different fuel, take a log and look for knock.

## Turn it on

1. Open your tune, or the factory ROM.
2. On the left, under **ROM details**, **ROM features**, select **Set up…** beside **DAM warning light**.
3. Select **Turn on**. If DAM Initial Value is under 1, RayTuned opens that table next. `Ctrl+Z` takes the light out again.

![The DAM warning light, on a tune that starts DAM at 0.69](screenshots/dam-warning-light.png)

It goes with [launch control](launch-control.md), [rolling launch](rolling-launch.md), [map switching](map-switching.md),
[flex fuel](flex-fuel.md), [boost by gear](boost-by-gear.md) and [pops and bangs](pops-and-bangs.md). Turning any of them on or off leaves it as it is.

## In the car

The light | What it means
---|---
Flashes three times just after the engine starts | It works. It does this at every start
Flashes, about once a second, and keeps going | DAM is under 1.00. Lift, and look for the knock in a log
Stops | DAM is back at 1.00
Stays on without flashing | A stored code, as always. [Read it](codes.md)

If it doesn't flash after a start, it isn't working in your car. Don't count on it.

**A bad misfire flashes the same light.** The factory does that to protect the catalytic converter. Lift for that too, then check for
[codes](codes.md): a misfire stores one, and low DAM doesn't. A log shows which it was: look at **DAM**.

DAM stays low when you turn the car off. So if it was low, the light flashes on the next drive too, until DAM has climbed.

The light only knows about DAM. A little knock that the ECU handles without lowering DAM doesn't flash it, so it doesn't take the place
of a log.

## What it changes

One place in the factory program goes through a few lines of added code, which let the factory decide about the light first. It stores no
code, and a scan tool doesn't see the light as on. Under 500 rpm it does nothing.
