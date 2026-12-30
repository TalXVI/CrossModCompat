# OdinArchitect

Covers OdinArchitect 1.9.10 with Valheim 1.0.32. The planter growth entry also needs ImpactfulSkills 0.30.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Planter plants keep unrestricted biome and weather limits permanently

Fix group: `Planting.PlanterGrowth`. Runs on clients and the server. Needs ImpactfulSkills.

**What you see.** ImpactfulSkills can let plants grow in any biome and ignore heat and cold. With OdinArchitect installed, a plant in an OdinArchitect planter can keep those lifted limits for as long as the plant stays loaded. That happens even after you turn off ImpactfulSkills' farming perk and OdinArchitect's planter exemptions, or after you remove the planter.

**What the two mods do.** Both mods patch `Plant.UpdateHealth(double)` to relax `m_biome`, `m_tolerateHeat`, and `m_tolerateCold` during the check and restore those fields afterward:

- In a `Prefix`, `ImpactfulSkills.patches.PlantBiome+PlantsGrowInAnyBiome` saves the original fields into a `GrowLimits` struct and sets `m_biome = (Heightmap.Biome)895`, `m_tolerateHeat = true`, and `m_tolerateCold = true`. A `Postfix` restores the original fields.
- In a `Prefix`, `OdinArchitect.PlantUpdateHealthPatch` checks `PlanterConfig.IgnoreBiome`, `PlanterConfig.IgnoreWeather`, and `PlanterSoil.IsOverSoil`, then saves the current fields into a `ValueTuple<Heightmap.Biome, bool, bool, bool>`. It sets `m_biome = (Heightmap.Biome)(-1)` when `IgnoreBiome` is on, and sets `m_tolerateHeat` and `m_tolerateCold` to true when `IgnoreWeather` is on. A `Finalizer` restores the saved tuple.

When ImpactfulSkills' prefix runs before OdinArchitect's prefix, OdinArchitect saves ImpactfulSkills' widened values as its backup. ImpactfulSkills' postfix restores the plant's real limits first. OdinArchitect's finalizer runs last and overwrites the plant with the widened values, which stay on that loaded `Plant` instance until it unloads.

**What CrossModCompat changes.** After both mods register their hooks on `Plant.UpdateHealth`, CrossModCompat checks that each mod owns its single expected patch and applies an IL manipulator to the patched method. If OdinArchitect's prefix already runs before ImpactfulSkills' prefix, CrossModCompat leaves the method unchanged. When ImpactfulSkills' prefix runs right before OdinArchitect's prefix, CrossModCompat inserts a call immediately after OdinArchitect's prefix. Whenever both mods applied changes, that call replaces OdinArchitect's saved tuple with ImpactfulSkills' saved original `Biome`, `TolerateHeat`, and `TolerateCold`. OdinArchitect's finalizer then restores the plant's real limits at the end of `UpdateHealth`.

**A fix in OdinArchitect or ImpactfulSkills.** Nest the two hooks in matching order, for example by using `Prefix` and `Finalizer` in both mods with coordinated Harmony priority. Alternatively, cache each prefab's true growth limits instead of relying on the live `Plant` fields being unmodified when the second prefix runs.
