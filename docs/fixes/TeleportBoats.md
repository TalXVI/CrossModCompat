# TeleportBoats

Covers TeleportBoats 0.1.9 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Boats land in the sky, on the beach, or get left behind

Fix group: `TeleportBoats.Landing`. Runs on clients.

**What you see.** TeleportBoats gets the height of the waves wrong, and the error grows the longer you play. Your boat can fall from the sky, end up on the beach, or stay behind.

**What TeleportBoats does.** `BoatTransport.TryGetWaterSurfaceHeight` checks each `WaterVolume` in `WaterVolume.Instances` to find the water surface height. It runs both when `CapturePlacementSnapshot` captures the boat's starting waterline offset and when `IsClearWaterPose` tests candidate landing spots. To query the surface height, `TryGetWaterSurfaceHeight` calls `WaterVolume.GetWaterSurface(position, Time.time)`.

In Valheim, `WaterVolume.GetWaterSurface(Vector3 point, float waveFactor = 1f)` already reads wave time internally from `WaterVolume.s_wrappedDayTimeSeconds`. Its second parameter is `waveFactor`, a multiplier (default `1f`) passed into `CalcWave` to scale four of the ten wave terms, while the other six use `waveFactorBig`. Passing `Time.time` multiplies those four wave terms by the number of seconds since the game started. After a few minutes, the computed surface swings far above or below the real water. A high reading drops the boat from midair or lets dry ground pass the `waterSurface > groundHeight + 0.25f` check. When those swings exceed `maxVerticalDistance` (3 m), drop below `groundHeight + 0.25f`, or push the sample point outside the water collider, `TryGetWaterSurfaceHeight` rejects the candidate samples (`OutsideCollider`, `GroundTooHigh`, or `SurfaceTooFar`). If no candidate passes, the boat stays behind.

**What CrossModCompat changes.** A transpiler on `BoatTransport.TryGetWaterSurfaceHeight` replaces the `Time.time` getter call immediately before `WaterVolume.GetWaterSurface` with the constant `1f`, matching Valheim's default `waveFactor`. The rest of TeleportBoats' landing search, clearance checks, and boat placement stay untouched.

**A fix in TeleportBoats.** In `BoatTransport.TryGetWaterSurfaceHeight`, call `GetWaterSurface(position)` or pass `1f` instead of `GetWaterSurface(position, Time.time)`.
