# OdinArchitect

Covers OdinArchitect 1.9.6 with Valheim 1.0.32. The planter growth entry also needs ImpactfulSkills 0.29.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Errors when the object you're looking at disappears near an elevator

Fix group: `OdinArchitect.Elevators`. Runs on clients.

**What you see.** If whatever you're aiming at disappears while you're near an elevator, such as an item you just picked up, the elevator logs an error.

**What OdinArchitect does.** `OdinArchitect.MultiFloorElevator.Update` calls `localPlayer.GetHoverObject()`, which returns `Player.m_hovering`. It checks the result with a plain C# reference check (`brfalse`) instead of Unity's overloaded `Object` null check, then calls `hoverObject.GetComponentInParent<MultiFloorElevator>()`. When the hovered `GameObject` was just destroyed, its C# wrapper reference stays non-null even though the native Unity object is gone. `GetComponentInParent` then throws a `NullReferenceException` in the shipped game player until Valheim's next hover update clears `m_hovering`.

**What CrossModCompat changes.** A prefix on `OdinArchitect.MultiFloorElevator.Update` skips the update when `Player.m_localPlayer.GetHoverObject()` is a destroyed Unity object (`!ReferenceEquals(target, null) && target == null`). Once Valheim clears `m_hovering`, `Update` runs normally again.

**A fix in OdinArchitect.** In `MultiFloorElevator.Update`, use Unity's null check (`(bool)hoverObject` or `(UnityEngine.Object)hoverObject != null`) before calling `hoverObject.GetComponentInParent<MultiFloorElevator>()`.

## Planter plants keep unrestricted biome and weather limits permanently

Fix group: `Planting.PlanterGrowth`. Runs on clients and the server. Needs ImpactfulSkills.

**What you see.** ImpactfulSkills can let plants grow in any biome and ignore heat and cold. With OdinArchitect installed, a plant in an OdinArchitect planter can keep those lifted limits for as long as the plant stays loaded. That happens even after you turn off ImpactfulSkills' farming perk and OdinArchitect's planter exemptions, or after you remove the planter.

**What the two mods do.** Both mods patch `Plant.UpdateHealth(double)` to relax `m_biome`, `m_tolerateHeat`, and `m_tolerateCold` during the check and restore those fields afterward:

- In a `Prefix`, `ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome` saves the original fields into a `GrowLimits` struct and sets `m_biome = (Heightmap.Biome)895`, `m_tolerateHeat = true`, and `m_tolerateCold = true`. A `Postfix` restores the original fields.
- In a `Prefix`, `OdinArchitect.PlantUpdateHealthPatch` checks `PlanterConfig.IgnoreBiome`, `PlanterConfig.IgnoreWeather`, and `PlanterSoil.IsOverSoil`, then saves the current fields into a `ValueTuple<Heightmap.Biome, bool, bool, bool>`. It sets `m_biome = (Heightmap.Biome)(-1)` when `IgnoreBiome` is on, and sets `m_tolerateHeat` and `m_tolerateCold` to true when `IgnoreWeather` is on. A `Finalizer` restores the saved tuple.

When ImpactfulSkills' prefix runs before OdinArchitect's prefix, OdinArchitect saves ImpactfulSkills' widened values as its backup. ImpactfulSkills' postfix restores the plant's real limits first. OdinArchitect's finalizer runs last and overwrites the plant with the widened values, which stay on that loaded `Plant` instance until it unloads.

**What CrossModCompat changes.** After both mods register their hooks on `Plant.UpdateHealth`, CrossModCompat checks that each mod owns its single expected patch and applies an IL manipulator to the patched method. If OdinArchitect's prefix already runs before ImpactfulSkills' prefix, CrossModCompat leaves the method unchanged. When ImpactfulSkills' prefix runs right before OdinArchitect's prefix, CrossModCompat inserts a call immediately after OdinArchitect's prefix. Whenever both mods applied changes, that call replaces OdinArchitect's saved tuple with ImpactfulSkills' saved original `Biome`, `TolerateHeat`, and `TolerateCold`. OdinArchitect's finalizer then restores the plant's real limits at the end of `UpdateHealth`.

**A fix in OdinArchitect or ImpactfulSkills.** Nest the two hooks in matching order, for example by using `Prefix` and `Finalizer` in both mods with coordinated Harmony priority. Alternatively, cache each prefab's true growth limits instead of relying on the live `Plant` fields being unmodified when the second prefix runs.
