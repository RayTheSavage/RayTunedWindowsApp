# Files and privacy

## Where things are

RayTuned keeps its files in `%AppData%\RayTuned`. A portable copy keeps them in a `RayTuned` folder beside the program instead.
**File**, **Open the data folder** takes you there.

| Folder or file | What's in it |
|---|---|
| `definitions` | Table definitions from Jengacat |
| `subuds` | Logger definitions |
| `logs` | Your logs |
| `backups` | ROMs read from a car |
| `stock` | A copy of each factory ROM you've opened |
| `history` | Every version in the [history](history.md), with its ROM |
| `ai-chat` | The folder the [AI helper's](ai-helper.md) chat runs in, and a short list of what it did last time. Your chats aren't saved |
| `settings.json` | Your settings, alarm limits, channel sets and math channels |
| `flash-log.txt` | The steps of every read and write |
| `app-log.txt` | What RayTuned did lately, such as connecting, and the messages it showed. It has no VINs |
| `error.txt` | Details of a crash, if there ever was one |

Your tunes are saved wherever you choose. **Back up the `backups` folder somewhere else as well.**

To make a copy portable, put an empty file named `RayTuned.portable` beside `RayTuned.exe`.

## What goes online

RayTuned has no account, no license check and no usage tracking. It goes online by itself for two things, both on GitHub:

- Once a day, it asks which versions of Jengacat's definition files there are. When you select **Update definitions**, it downloads
  them.
- Once a day, it asks whether there's a newer RayTuned. It never downloads or installs one by itself.

You can turn off either one under **Options**. Nothing about you or the car is sent; GitHub sees an ordinary web request, as with
any page.

**Help**, **Report a problem…** puts a report together on your PC and shows you all of it. RayTuned doesn't send it.

The links under **Options** open in your web browser.

If you turn on the [AI helper](ai-helper.md#your-data), the AI reads tunes and logs through RayTuned and sends them to the company
that runs it. For the chat, that's Google. It's off until you turn it on. RayTuned never sees your Google account.

## Sharing a log

Each log is a `.csv` file with a `.meta.json` file beside it. Send only the `.csv`. The `.meta.json` file has your
markers and the last six characters of the car's VIN. **In logs from RayTunes for Android, and in older logs from RayTuned, it
has the whole VIN.**

## Sharing a ROM

- A ROM is copyrighted by the car maker. Please don't post one in an issue or a pull request here.
- RayTuned adds nothing to a tune that identifies you, the car or the program.
- A ROM read from a car has its calibration ID in it.

## Before you share a screenshot or a traffic record

The Flash page, the History page and the bar at the bottom name the car's model, and History shows the last six characters of
the VIN. **Show connection traffic** can include the whole VIN.
