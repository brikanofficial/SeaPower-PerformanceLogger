MOD PERFORMANCE LOGGER 1.1.0

INSTALL
1. Close Sea Power.
2. Copy this whole folder "Mod Performance Logger" to
   <Sea Power folder>\Sea Power_Data\StreamingAssets\
   (in Steam: right-click Sea Power, Manage, Browse local files)
3. Start the game, switch the mod on under Mods and restart if the game asks for it.

MEASURE
1. Stay in the main menu until the line at the top says "Performance logger ready". That takes about half a minute,
   and the menu stutters while the timers are put in.
2. Load a mission that lags and play it for at least 5 minutes, with the lag in it. Leave the other mods as they are.
3. Go back to the main menu or quit the game. The files are in
   <Sea Power folder>\BepInEx\ModPerformanceLogger\
     ..._report.txt       who uses the physics time, per mod and per method
     ..._slow-frames.txt  every slow frame and what ran in it
     ..._seconds.csv      one line per second of the mission
     ..._errors.txt       errors that a mod swallowed or passed on, and where they started (only if there were any)

NEW IN 1.1.0
- Errors: the logger notes the place where an error starts before other mods pass it on, which erases that place.
- Memory clean-ups: their pauses are measured and shown on their own (section 6 of the report). They no longer count for
  the method that happened to be running, so the "worst" and "max" values are the methods' own work.
To update, copy the folder over the old one while the game is closed.

REMOVE
Close the game and delete the folder "Mod Performance Logger" from StreamingAssets. Nothing else was changed.
The results folder and BepInEx\config\com.brikan.seapower.modperformancelogger.cfg can be deleted too.
