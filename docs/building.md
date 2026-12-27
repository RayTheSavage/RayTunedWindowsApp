# Building from source

You need Windows 10 or 11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/RayTheSavage/RayTunedWindowsApp.git
cd RayTunedWindowsApp
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

That builds one file, `dist\RayTuned.exe`, which runs on any Windows 10 or 11 PC with nothing else to install. Add `-Zip` to make
the portable zip as well.

It's built as 32-bit on purpose, because the Tactrix OpenPort's driver is a 32-bit DLL.

## What's where

| Folder | What's in it |
|---|---|
| `src/RayTuned.Core` | ROMs, definitions, checksums, talking to the ECU, logging, log analysis. No screens |
| `src/RayTuned.App` | The program: screens, and the drivers for the cables |
| `tests/RayTuned.Check` | Checks for the core, run against simulated ECUs |
| `tests/RayTuned.Screens` | Runs the real program off screen on the simulator, and takes pictures |
| `tools/publish.ps1` | Builds what you hand out |

## Run the checks

```powershell
powershell -ExecutionPolicy Bypass -File tests\run-checks.ps1
```

This takes less than a minute. Some checks need real ROM files and are skipped without them. ROMs aren't included here.

To run every screen, you need a stock ROM of your own and a folder with its definitions:

```powershell
powershell -ExecutionPolicy Bypass -File tests\run-screens.ps1 -Rom stock.bin -Defs C:\definitions
```

It uses its own data folder, so your settings, logs and ROMs aren't touched. To retake the pictures in this documentation, add
`-Parts docs -Scale 1.5 -Out docs\screenshots`, and use the folder with Jengacat's `…_RomRaider.xml` files, or the ones RayTuned has installed in `%AppData%\RayTuned\definitions\jengacat`.
For the pictures of a BRZ too, use `-Parts docs,docsbrz` and add `-BrzRom` and `-BrzDefs`.

## If you share a build

RayTuned is under the GNU GPL, version 3. If you pass on a copy of the program, the source it was built from has to be available
too, under the same license. Keep `LICENSE` and `THIRD-PARTY-NOTICES.txt` with it; the portable zip has both.
