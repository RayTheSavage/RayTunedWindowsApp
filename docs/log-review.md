# Reviewing a log

Open **Logs**. Your own logs are listed on the left. **Open a log…** opens one from anywhere: the RayTunes Android app, a COBB
Accessport, RomRaider or EcuTek.

| Log from | Status |
|---|---|
| RayTuned, RayTunes (Android), RomRaider | Supported |
| COBB Accessport | Supported, both `.csv` and the compressed `.csv.gz` that newer ones save |
| EcuTek | Should open, but hasn't been tested with a real file. [Tell us](https://github.com/RayTheSavage/RayTunedWindowsApp/issues) if yours doesn't |

A log needs a time column. Metric units are fine.

You don't have to unpack a `.csv.gz` log first. If it was cut short, RayTuned opens the part that's there and says so under the name.

## Checks

![What the checks found](screenshots/logs-checks.png)

RayTuned reads the whole log and tells you what stands out:

| Check | Looks for |
|---|---|
| **Knock** | Timing pulled for knock, and how often |
| **DAM**, or **IAM** on a BRZ, FR-S or 86 | Any drop below 1.00 |
| **Full-throttle fuel** | A turbo engine running outside 0.73 to 0.80 lambda. The first second after the pedal goes down doesn't count, because the mixture is still on its way there |
| **Fuel vs. commanded** | Leaner than the ECU asked for |
| **Fuel trims** | More than 10% in either direction |
| **Boost vs. target** | 2 psi or more over or under. Spooling, lifting off, and the first second after a gear change don't count |
| **Peak boost** | Over 22 psi |
| **Coolant**, **Intake air** | Over 225 °F, over 140 °F |
| **Ethanol sensor** | With [flex fuel](flex-fuel.md): a sensor that was lost or never gave a reading, or more ethanol than the tune allows |

Each result says when it happened. **Show on chart** goes to that moment, and the other button opens the table to look at. A
check that couldn't run says which channel it needs.

For a second opinion on a finding, select **Ask AI about this** beside it, or **Ask AI** at the top for the whole log. See
[AI helper](ai-helper.md).

These limits are general ones for a street car on gasoline. Your engine and fuel may need others.

## Chart

![The chart](screenshots/logs-chart.png)

Choose the channels on the left. Scroll to zoom, drag to move, click to place the line, and double-click to see the whole log.
Shaded areas are full-throttle pulls.

**Markers** come from `Ctrl+M`, from alarms, or from the box under the channel list. Select one to go to it.

## Pulls and power

![An estimated power curve](screenshots/logs-pulls.png)

RayTuned finds each full-throttle pull of at least 1.5 seconds and 1,500 rpm. For each one you see the peak boost, airflow, fuel
and knock, and an estimated power curve.

Enter the car's weight with you in it, and the tire diameter. If the log has no vehicle speed, enter the total gear ratio (gear
× final drive) as well.

The estimate comes from how fast the car sped up, on a flat road, with 15% drivetrain loss. **Use it to compare pulls on the
same road, not as a dyno number.**

**Acceleration** lists the times it finds in the log: 0 to 30, 0 to 60, 0 to 100 and 60 to 130 mph, 60 feet, the eighth mile and
the quarter mile.

## Compare two pulls

![Two pulls over each other](screenshots/logs-compare.png)

Put two pulls over each other, from the same log or two different ones, by engine speed or by time. RayTuned shows the peaks
side by side and which pull was quicker. That's only fair in the same gear on the same road.

## Scatter

![Fuel trim against MAF voltage](screenshots/logs-scatter.png)

Plot any channel against any other, colored by a third. **Average** draws the line through the middle, and **Full throttle
only** leaves out the rest. Click a dot to see that moment on the chart.

## Statistics

![Statistics](screenshots/logs-statistics.png)

The lowest, highest, average and middle value of every channel, and how many readings it has.

## Math channels

![Math channels](screenshots/logs-math.png)

Make your own channels from the ones in a log. On the **Chart** tab, select **Math channels…**. They appear in every log that has
what they need. Three are there to start with: total fuel trim, boost error and fuel error.

| | |
|---|---|
| **Names** | `rpm` `boost` `targetboost` `map` `load` `maf` `mafv` `afr` `lambda` `targetlambda` `stft` `ltft` `timing` `fbkc` `flkc` `dam` `throttle` `pedal` `speed` `wgdc` `coolant` `iat` `oil` `rail` `railtarget` `baro` `targettorque` `incam` `incamtarget` `excam` `excamtarget` |
| **Any other channel** | Its full name in square brackets: `[Fuel Rail Pressure]` |
| **Functions** | `abs(x)` `min(a, b)` `max(a, b)` `sqrt(x)` `round(x)` `rate(x)` (change per second) `avg(x, seconds)` `if(test, a, b)` |

Examples:

```
boost - targetboost
(lambda / targetlambda - 1) * 100
if(pedal > 90, fbkc, 0)
avg(afr, 0.5)
```
