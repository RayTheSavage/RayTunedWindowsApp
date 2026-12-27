# Editing a tune

![The editor](screenshots/tune.png)

The **Tune** page has the table list on the left, the open tables in the middle, and details about the selected cells on the
right. The badge beside the file name says what you have open: **Factory ROM** or **Tune**.

## Find a table

- **Search** by name with `Ctrl+F`.
- **Levels** go from Beginner to Debug and come from the definition. Start low: the everyday tables are there, and the list
  is much shorter.
- **★** shows only your favorites. Select the star on a table to add it.
- **Changed** shows only the tables that differ from stock. An orange dot marks a category that has one.

Tables open in tabs. The button at the top right of a table opens it in its own window, for a second monitor.

## Change values

Select cells with the mouse, or with the arrow keys and `Shift`. Then type a number and choose what to do with it:

| Button | What it does | Key |
|---|---|---|
| **Set** | Every selected cell gets this value | type it, then `Enter` |
| **Add** | Adds it. Use a minus sign to subtract | |
| **%** | Changes the cells by this percent | |
| **×** | Multiplies the cells by it | `M` |
| **−** **+** | One step down or up, the smallest change the ECU can store | `-` `+`, with `Shift` for ten steps |
| **↔** **↕** | Fills in between the ends of each row or column | `H` `V` |
| **Smooth** | Averages each cell with its neighbors | `S` |
| **Reset** | Puts the cells back to stock | `R` |

`Ctrl+Z` and `Ctrl+Y` undo and redo across every table. `Ctrl+C` and `Ctrl+V` copy and paste, also to and from a spreadsheet.
Right-click a table to export it as a CSV file or to reset the whole table.

A corner mark shows a cell that differs from stock. The ECU stores numbers in steps, so a value may land on the nearest step
to what you typed.

## Stock, tune and difference

The **Tune**, **Stock** and **Difference** buttons switch what the table shows. The panel on the right always shows the stock
value and the change for the selected cell.

![The difference from stock](screenshots/tune-difference.png)

RayTuned keeps a copy of each factory ROM you open. That's how it can show a tune against its own stock ROM later, even if
you only open the tune.

## ROM features

On a 2015–2021 WRX with a manual gearbox, RayTuned can add [launch control](launch-control.md), a [rolling launch](rolling-launch.md), or
[more maps in one ROM](map-switching.md) with both of those included. They're under **ROM features**, at the bottom left, and a ROM has
one of the three. [Which calibrations](launch-control.md#which-cars).

[Flex fuel](flex-fuel.md) is part of map switching: the fuel and an ethanol map follow an ethanol sensor.

[Boost by gear](boost-by-gear.md) is there too. It's a factory table that lowers boost in the
gears you pick, and it goes with any of them.

[Pops and bangs](pops-and-bangs.md) makes the exhaust pop when you lift off the gas. It only changes factory tables, and goes with any of them too.

The [DAM warning light](dam-warning-light.md) flashes the check engine light while DAM is under 1.00. It goes with any of them too.

On a 2015–2021 WRX or 2016–2018 Forester XT with a CVT, ROM features has [map switching without the launch parts](map-switching.md#with-a-cvt),
flex fuel, pops and bangs, and the DAM warning light.
[Which calibrations](supported-cars.md#rom-features-with-a-cvt).

On a 2013–2020 BRZ, FR-S or 86 it has map switching, flex fuel, pops and bangs, the IAM warning light (their name for DAM), and launch control if the car is a manual.
[What's different on these cars](brz-frs-86.md).

## Compare with another ROM

**File**, **Compare with another ROM…** lists every table that differs, how many cells, and the largest difference.

![Comparing two ROMs](screenshots/tune-compare.png)

Select a table, then **Open table** to look at it, or **Copy into this tune** to take the other ROM's values. If the two ROMs
have different calibration IDs, tables are matched by name, so check each one before you copy it. `Ctrl+Z` undoes a copy.

## Save

`Ctrl+S` saves the tune. `Ctrl+Shift+S` saves it under a new name.

![Saving](screenshots/tune-save.png)

- **Checksums are fixed** as the file is saved.
- **A factory ROM is never overwritten.** If that's what you have open, RayTuned asks for a new name.
- **Nothing is added to the file** that identifies RayTuned or you.
- The version goes into the [history](history.md), with your note.

Saving doesn't touch the car. That happens only on the [Flash](flashing.md) page.

### What's checked before a save

RayTuned looks through what you changed and warns you about:

- leaner fuel under load, or a lot more timing under load
- a raised rev limit, or rev limit tables that no longer agree with each other
- a boost target higher than the ECU can read, or above the overboost cut
- a MAF curve that stops rising
- a torque table that no longer matches its *Monitor* copy, which can make the ECU cut power
- [launch control](launch-control.md), [rolling launch](rolling-launch.md), [map switching](map-switching.md), [flex fuel](flex-fuel.md) and the [DAM warning light](dam-warning-light.md), because they add code, and have run on one car at most
- the DAM warning light in a tune that starts DAM under 1, because the light will flash on every drive until DAM climbs
- [pops and bangs](pops-and-bangs.md), because it makes the catalytic converter and the turbo much hotter
- [flex fuel](flex-fuel.md) set to use more ethanol than the factory fuel system can feed
- a launch boost target that [boost by gear](boost-by-gear.md) may not let the car reach

These are warnings, and you can still save. The same checks run again on the Flash page. They catch common slips; they can't
tell whether a tune is right for your engine.

## Definitions

A definition comes from Jengacat's open projects, or from a folder of your own EcuFlash or RomRaider files that you add under
**Options**. If more than one fits a ROM, RayTuned asks which to use.

If none fits, the ROM can't be edited, but on a supported car it can still be backed up and restored.
