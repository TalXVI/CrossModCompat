# QuickTeleport

Covers QuickTeleport 2.0.9 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Endless loading screen at a blocked portal

Fix group: `QuickTeleport.BlockedPortals`. Runs on clients.

**What you see.** If there is no floor in front of a portal, such as when a portal faces a steep slope, Valheim waits 15 seconds and then puts you on top of the ground. QuickTeleport keeps resetting that timer, so you never leave the loading screen.

**What QuickTeleport does.** In vanilla `Player.UpdateTeleport(float dt)`, `m_teleportTimer` counts up each frame, and the player moves to `m_teleportTargetPos` once it passes `2f`. For a distant teleport (`m_distantTeleport`), Valheim calls `ZoneSystem.instance.FindFloor(m_teleportTargetPos, out height)` once `m_teleportTimer > 8f` and `ZNetScene.instance.IsAreaReady(m_teleportTargetPos)` is true. If `FindFloor` finds no floor, Valheim waits until `m_teleportTimer > 15f`, places the player at `ZoneSystem.instance.GetSolidHeight(m_teleportTargetPos) + 0.5f`, and ends the teleport. Non-distant teleports such as dungeon doors wait only for `m_teleportTimer > 2f` and `IsAreaReady`, then fail right away if `FindFloor` fails and send the player back with `$msg_portal_blocked`.

QuickTeleport's `PlayerUpdateTeleportPatch.Prefix` takes over the timer by setting `__instance.m_teleportTimer = teleportSession.Policy.Advance(dt, IsScreenBlack())` and zeroing `dt`. `TeleportPolicy.Advance` accumulates nonnegative `dt` in `TeleportPolicy.Elapsed`. Once `MoveRequested` is true, `Advance` always returns a fixed constant: `2.001f` for non-portal teleports and `8.001f` for portals. Because `m_teleportTimer` stays pinned at `8.001f` every frame, `m_teleportTimer > 15f` is never reached when `FindFloor` fails. The player stays on the loading screen until they close the game.

**What CrossModCompat changes.** CrossModCompat postfixes `TeleportPolicy.Advance(float, bool)`. When the return value is above `8f` and `TeleportPolicy.Elapsed` has passed `15f`, the postfix replaces the return value with `Elapsed`. The postfix leaves non-portal teleports at `2.001f` untouched, because Valheim already handles them without a 15-second wait. Once the area is ready and 15 seconds have passed, `Player.UpdateTeleport` runs its vanilla fallback and places the player on top of the ground.

**A fix in QuickTeleport.** In `TeleportPolicy.Advance`, for portal teleports after `MoveRequested` is true, return `Math.Max(8.001f, Elapsed)` or pass `Elapsed` once it exceeds `15f` so Valheim's 15-second fallback can still run.
