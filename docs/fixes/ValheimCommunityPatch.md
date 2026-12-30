# ValheimCommunityPatch

Covers ValheimCommunityPatch 0.52.2 with Valheim 1.0.32. The unloaded base entry also supports AzuWorkbenchTweaks 1.0.8 (Hexium) when installed.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Creatures spawn inside an unloaded base's upgraded or tweaked range

Fix group: `VCP.UnloadedBases`. Runs on clients and the server (vanilla `SpawnSystem.UpdateSpawning` requires a local player, and ValheimCommunityPatch skips `SpawnInsideBasePatch` on headless dedicated servers unless `Patch Every Side` is on). Optional: AzuWorkbenchTweaks 1.0.8 (Hexium).

**What you see.** ValheimCommunityPatch's `Fix Spawns Inside Bases` setting (on by default) keeps creatures from appearing inside your base before the base loads. However, it does not count the extra range from upgrades on workbenches and other base-protecting crafting stations, or the range configured in AzuWorkbenchTweaks. You can still come home to wolves inside your walls.

**What ValheimCommunityPatch and AzuWorkbenchTweaks do.** When `Fix Spawns Inside Bases` (`SpawnInsideBasePatch.Enabled`) is enabled, `ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch.RefreshTable` scans `ZNetScene.m_namedPrefabs` for `EffectArea` components with `EffectArea.Type.PlayerBase` and records each prefab's static radius. `IsUnderUnloadedBase(Vector3 point)` then checks unloaded ZDOs against that prefab table. Valheim adds upgrade range (`m_rangeBuild + extensionCount * m_extraRangePerLevel`) to `m_effectAreaCollider` only after a `CraftingStation` loads and runs `CraftingStation.GetExtensions()`. AzuWorkbenchTweaks edits only live instances as they load too. Its `WorkbenchRangeIncrease` prefix on `CraftingStation.Start` sets `m_rangeBuild` from the `WorkbenchRange` field (`WorkBenchRange`). It also resizes the `PlayerBase` `EffectArea` from the `WorkbenchEnemySpawnRange` field (`WorkBenchRange (Playerbase size)`), or falls back to `WorkbenchRange` when that value is `<= 0`. Meanwhile, `StationExtensionAwakePatch` prefixes `StationExtension.Awake` to set `m_maxStationDistance` from the `WorkbenchAttachmentRange` field (`WorkBench Extension`) when `WorkbenchRange >= 5`. Because neither Valheim nor AzuWorkbenchTweaks changes the prefabs, `SpawnInsideBasePatch` sees only the base prefab radius.

**What CrossModCompat changes.** CrossModCompat postfixes `SpawnInsideBasePatch.IsUnderUnloadedBase`. When ValheimCommunityPatch returns `false`, CrossModCompat searches nearby sector ZDOs for unloaded `CraftingStation` entries whose prefab carries a `PlayerBase` `EffectArea`. For each station, it counts matching nearby `StationExtension` ZDOs under Valheim's `FindExtensions` naming and stacking rules, and reads `AzuWorkbenchTweaksPlugin.WorkbenchAttachmentRange` when AzuWorkbenchTweaks is installed. It then computes the effective radius as `max(WorkbenchEnemySpawnRange, baseRange + count * m_extraRangePerLevel)` and substitutes `WorkbenchRange` for `baseRange` when AzuWorkbenchTweaks is installed. If `point` lies within that radius, `IsUnderUnloadedBase` returns `true`.

**A fix in ValheimCommunityPatch.** Widen `s_searchRadius` to cover upgraded stations and AzuWorkbenchTweaks' configured ranges. In `SpawnInsideBasePatch.IsUnderUnloadedBase`, check nearby `StationExtension` ZDOs for unloaded `CraftingStation` entries, apply `m_extraRangePerLevel`, and read AzuWorkbenchTweaks' range config entries when that mod is present.

## Steps in the ground and loading errors along zone borders

Fix group: `VCP.TerrainSeams`. Runs on clients and the server.

**What you see.** Digging along the line where two zones meet can leave a step in the ground when ValheimCommunityPatch's `Fix Terrain Height Seams` is turned on. The same setting can also cause an error while an area loads and leave the ground there unfinished.

**What ValheimCommunityPatch does.** When `Fix Terrain Height Seams` (`HeightSeamReconcilePatch.Enabled`, on by default) is enabled, `ValheimCommunityPatch.Patches.Terrain.HeightSeamReconcilePatch.ApplyModifiersPostfix` caches each heightmap's border heights in `Borders` (`Dictionary<int, Border>`). When `Reconcile` asks a neighbor to rebuild via `Heightmap.Poke(1, false)`, it sets `Borders[id].Asked` based on whether that neighbor has `m_doLateUpdate == 0`. On a later rebuild, `ApplyModifiersPostfix` increments `border.Unsteady` only when the heightmap was already tracked, `Asked` is `true`, and at least one border vertex differs by more than `0.001f` from the cached height. Otherwise, it resets `border.Unsteady` to `0`. Once `Unsteady >= 3` (`MaxUnsteadyRebuilds`), `Reconcile` stops asking neighbors so mods that produce non-deterministic terrain do not loop forever. Two issues follow:

- Real terrain edits (`TerrainComp.InternalDoOperation`) and synced terrain loads (`TerrainComp.Load`) change border heights without clearing `border.Asked`. Digging repeatedly along a zone seam bumps `Unsteady` to 3, shuts off seam reconciliation, and leaves a step.
- In `ApplyModifiersPostfix`, `FindNeighbours` populates the `neighbours` array and `RebuildQueuedAcrossSeam` calls `Heightmap.Poke(0, false)` on queued neighbors before `Reconcile` runs. Rebuilding that neighbor can re-enter `ApplyModifiersPostfix`, hit the missing-compiler guard (`TerrainComp.FindTerrainCompiler(...) == null && TerrainCompDuplicatePatch.FindSavedCompilers(...)`), and call `Borders.Remove(instanceID)`. When `Reconcile` then looks up `Borders[id]` for that neighbor's instance ID, it throws `KeyNotFoundException` and aborts the heightmap rebuild.

**What CrossModCompat changes.** CrossModCompat postfixes `TerrainComp.InternalDoOperation`, and postfixes `TerrainComp.Load` when `Load` returns `true`, to clear `border.Asked = false` for that `TerrainComp`'s `Heightmap`. Real edits no longer trip the unsteady-rebuild limit. CrossModCompat also prefixes `HeightSeamReconcilePatch.Reconcile` to null out any entry in the `neighbours` array whose instance ID was removed from `Borders`.

**A fix in ValheimCommunityPatch.** When `TerrainComp.InternalDoOperation` or `TerrainComp.Load` modifies a heightmap, clear `border.Asked`. In `Reconcile`, guard `Borders` lookups or skip neighbors whose `Border` entry was removed during `RebuildQueuedAcrossSeam`.

## Related fixes on other pages

- **Craft and Upgrade tab double-click sound.** Covered under `UI.TabAudio` in [Valheim](Valheim.md#craft-and-upgrade-tabs-play-the-click-sound-twice), where CrossModCompat suppresses ValheimCommunityPatch's `DoubleClickSoundPatch.PlaySfxPrefix` for those two tabs so controller vibration and sound cooldown stay intact.
- **Love Potion trolls and extra spawns with StarLevelSystem.** Covered under `StarLevelSystem.LovePotion` ([Love Potion trolls spawn without a star](StarLevelSystem.md#love-potion-trolls-spawn-without-a-star)) and `StarLevelSystem.Twins` ([Extra creatures appear inside your base](StarLevelSystem.md#extra-creatures-appear-inside-your-base)) in StarLevelSystem.
