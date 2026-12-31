# Mod Performance Logger for Sea Power

Performance Logger for Sea Power, makes report logs in the BepInEx folder inside the game directory. For players and
modders to determine what is slowing down the game.

It times the code of every running mod, the game's own physics and update methods, and the steps of Unity's frame, and
writes down who used the time. It changes nothing in the game or in other mods. It is meant for finding the cause of
lag: switch it off or delete it afterwards.

Current version: **1.1.0**. Its tests pass outside the game, but it has not been used in a real mission yet. Version 1.0.0 has been.

## Install and measure

You need Sea Power with BepInEx and [R.A.T.S. Keel](https://steamcommunity.com/sharedfiles/filedetails/?id=3835527459), which starts the logger.

1. Close the game and copy the folder `Install/Mod Performance Logger` to `Sea Power_Data\StreamingAssets` in the game folder.
2. Start the game, switch the mod on under Mods, and restart if the game asks for it.
3. Wait in the main menu until the line at the top says "Performance logger ready", about half a minute. The menu stutters while the timers are put in.
4. Load a mission that lags and play it for at least 5 minutes with your usual mods.
5. Go back to the main menu or quit. The files are in `BepInEx\ModPerformanceLogger` in the game folder.

| File | What is in it |
|---|---|
| `*_report.txt` | who uses the physics time and the frame time, per mod and per method; memory clean-ups; a summary of errors |
| `*_slow-frames.txt` | every slow frame and what ran in it |
| `*_seconds.csv` | one line per second of the mission |
| `*_errors.txt` | errors that a mod swallowed or passed on, and where they started (only if there were any) |

To remove it, close the game and delete the folder from `StreamingAssets`.

## Settings

`BepInEx\config\com.brikan.seapower.modperformancelogger.cfg`, written at the first start:

| Setting | Default | What it does |
|---|---|---|
| `SlowPhysicsMs` | 25 | frames with this much physics time go into the slow-frames file |
| `SlowFrameMs` | 80 | the same for frames that took this long in all |
| `DetailMods` | empty | names of mods, separated by `;`, whose every method is timed: for a second look at an expensive mod |
| `TraceErrors` | true | note where errors start in methods where a mod has a Harmony finalizer |
| `ExactPlaceIn` | `SeaPower.ObjectBase::HandleEngageTasks` | game methods in which an error is pinned to a single instruction |

## Reading the report

- Mod code that the game calls through events, without a Harmony patch or a script of its own, counts as Sea Power's.
- More units and weapons from a mod make the game's own code slower. That time counts as Sea Power's too.
- A method that is hit by many memory clean-ups is not to blame for each of them. Section 6 of the report shows them on their own.

## The source

| Folder | What it is |
|---|---|
| `Install/Mod Performance Logger/` | the mod as it is installed |
| `Source/src/` | the source of the DLL: `Probe.cs` timers, `Finder.cs` what is timed, `Loop.cs` the steps of Unity's frame, `Stats.cs` sums and report, `Errors.cs` where errors start, `Plugin.cs` run and files |
| `Source/tests/` | the tests, which run without the game |
| `Source/harness/` | a small program that runs the tests in the game's own Mono runtime (`Host.cs`), and the tools below |

What the logger does and does not do:

- It writes only its own files: the results folder and its config file.
- It makes no network connections and starts no other programs.
- It contains no game code. The DLLs it is built against are copied from your installed game at build time and are not part of this repository.

Building needs Windows, the .NET SDK (8 or later) and an installed copy of Sea Power with BepInEx:

    cd Source
    .\build.ps1

The script looks for the game in two usual Steam folders. If yours is elsewhere, pass `-Game "<game folder>"`. It builds the
DLL, runs the tests in .NET Framework and in the game's Mono, and puts everything in `%USERPROFILE%\perflogbuild`.
With `-Package` it also copies the new DLL into `Install`. Nothing is written to the game folder.

The DLL in `Install` is built from exactly this source: on December 31, 2026 a build from a fresh copy of this repository with
.NET SDK 11.0.101 gave the same file, byte for byte.

## Tools for looking inside mods

These were used to find out why a mod is slow and where an error comes from. The logger does not need them. They read DLLs from
your own installation and change nothing in the game or in a mod. `.\build.ps1 -Tools` builds the two programs.

| File in `Source/harness/` | What it does |
|---|---|
| `Program.cs`, `scan.csproj` | `scan.exe`: lists the methods of a DLL, shows a method's code (IL), finds what calls it, and searches whole DLLs for expensive calls. Start it without arguments for its commands |
| `ilx.py` | Python helpers around `scan.exe` that shorten its output |
| `InMono.cs`, `InMono.csproj` | puts the logger's timers into real mod DLLs in the game's Mono, without starting the game, to check which methods can be timed |
| `strip.ps1` | makes the copy of the game's code that `InMono` needs, in the build folder; the game's own file is only read |

`scan.exe` uses [Mono.Cecil](https://github.com/jbevain/cecil), which the build downloads. If your game is not in
`D:\SteamLibrary\steamapps\common\Sea Power`, set `SEAPOWER_GAME` to the game folder for these tools. `PERFLOG_OUT` sets another
build folder than `%USERPROFILE%\perflogbuild`.

## License

Open for noncommercial use: you may use, study, change and share it, but not sell it or use it commercially without the
author's written permission. The code is under the PolyForm Noncommercial License 1.0.0, everything else under Creative
Commons BY-NC 4.0. See [LICENSE.md](LICENSE.md).
