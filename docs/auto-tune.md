# Logs on your tables and auto-tune

RayTuned puts logged values into the table cells they belong to. The small number in a cell is what the engine did there, right under
the number that was used. If there's a suggestion for the cell, that shows instead, with an arrow.

![Live data on an ignition table](screenshots/live-on-table.png)

## See a log on a table

- **Live:** connect to the car and open a table. The cell the engine is in is outlined, and follows the engine as you drive.
- **From a saved log:** select **Load log…** on the right, or **Use on tables** on the Logs page.

The **Log** list above the table chooses which value the cells show, such as the worst feedback knock or the total fuel trim.
`Ctrl+T` turns the values on and off. Select a cell to see its average, its range and the number of samples.

## Auto-tune

A log can answer two questions directly, and RayTuned suggests new values only for those:

| Table | What it uses | What it suggests |
|---|---|---|
| **MAF scaling** | Fuel trims in steady, warm cruising, or measured against commanded fuel at full throttle | An airflow curve that brings the trims back toward zero |
| **Ignition timing** | Where the ECU pulled timing for knock | Less timing in those cells and the ones around them |

Every other table (boost, fuel targets, limits, cams) holds a goal that somebody chose. A log can't say what the goal should
be, so those tables show the logged values and leave the decision to you.

### MAF scaling

![MAF scaling suggestions](screenshots/autotune-maf.png)

1. Log 20 to 30 minutes of steady driving with the engine warm. Include the fuel trims, the MAF sensor voltage and the throttle
   or pedal.
2. Open the log on **MAF Sensor Scaling**.
3. Look at the **Suggested** column. **Samples** shows how much data is behind each one.
4. Select **Apply all**, or select some cells and use **Apply to selected**.
5. Save, flash, and log again. Repeat until the trims stay within about ±3%.

Samples taken while the throttle was moving are left out, and no cell changes by more than 10% in one pass. If the
corrections would make the curve stop rising, RayTuned suggests nothing: look for an air leak or a bad log first.

### Ignition timing

![Ignition timing suggestions](screenshots/autotune-timing.png)

1. Log full-throttle pulls with the knock channels on.
2. Open the log on the ignition table the engine uses at full throttle. On a turbo car that's usually the one marked
   *TGV Open, AVCS Active*.
3. Check the cells with a suggestion, then apply them.
4. Flash that change by itself and log again.

A single small correction isn't enough for a suggestion; it has to repeat, or be 2.1° or deeper. Auto-tune only ever *lowers*
timing, by 5° at most in one pass. Deeper knock than that needs a look at the fuel and the engine before anything else.

A table can only go so low: on a WRX that's -16°. Suggestions stop there. If that doesn't cover the knock in some of the cells, RayTuned
says in how many. Less timing can't fix those, so check the fuel and boost there.

> Suggestions are a starting point. Read each one and decide whether it makes sense before you apply it. Nothing reaches the
> car until you save the tune and flash it.
