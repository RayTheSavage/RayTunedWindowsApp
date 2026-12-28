# Tune history

![The history of a car](screenshots/history.png)

RayTuned keeps every tune you save, every ROM you read from a car, and every ROM you write to one, sorted by car. You don't have
to do anything.

For each version you see:

- whether it was **saved**, **read from the car** or **written to the car**, and when
- which tables changed, how many cells, and the largest change
- your notes. Type under **Notes** at any time; it's a good place for what a log showed

## What you can do with a version

| Button | What it does |
|---|---|
| **Open this version** | Opens that exact ROM in the editor |
| **Compare with the open tune** | Lists the tables that differ between the two |
| **Save a copy…** | Saves it as a file wherever you like |
| **Remove…** | Takes it off the list and deletes the copy in the history. Files you saved yourself stay |

A version is compared with the ROM that was read from the car, or with what was on the car before. That's why it's worth
reading the car's ROM before your first change.

The list names a car by its model and the last six characters of its VIN. The full VIN isn't kept. Tunes saved before you've
connected to a car are listed under their calibration ID, and so is a car that doesn't report a VIN.
