# QuickTeleport

Covers QuickTeleport 2.1.0 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Blocked dungeon doors with SteadyFrame

Fix group: `QuickTeleport.DungeonDoors`. Runs on clients. Needs SteadyFrame 1.5.1.

**What you see.** With `Dungeon fade` set to two seconds, you can get stuck on the loading screen if there's no floor at the destination.

**What the mods do.** QuickTeleport's `PlayerUpdateTeleportPatch.Prefix` sets the timer in `Player.UpdateTeleport` to the result of `TeleportPolicy.Advance` and zeros the frame time. For a dungeon door, the timer stays at 2.001 seconds once the screen goes black. If the floor check fails, SteadyFrame's `TeleportGates.KeepWaiting` waits until the timer passes the fade duration plus half a second.

**What CrossModCompat changes.** A postfix on `Advance` lets the dungeon timer keep counting once elapsed time passes 2.001 seconds. The game can then send you back if the exit is blocked. The portal timers stay unchanged.

**A fix in QuickTeleport.** Once the screen goes black on a dungeon trip, return the greater of `DungeonMoveTimer` and `Elapsed`.
