# HearthBelow

Covers HearthBelow 0.7.1 (Hexium) with Valheim 1.0.32. Surface fill support for the Foundation Rune also uses RuneMagic 1.5.1 when installed, and the GPU grass entry needs FarLands 1.7.6 or SteadyFrame 1.3.10.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Surface edits over a dug hole leave the hole open

Fix groups: `Terrain.HearthBelow` and `Terrain.HearthBelow.Replay`. Runs on clients and the server. Optional: RuneMagic 1.5.1.

**What you see.** Leveling, raising, or smoothing the surface over a HearthBelow hole with the Hoe leaves the hole open. RuneMagic's Foundation Rune does the same over a hole because HearthBelow reapplies the original saved hole over the updated ground. Filling a hole counts against HearthBelow's per-zone dig limit at one record per filled column. If that zone does not have enough room left for the operation's fill records, that operation does not save a fill. If you or a server later load the world without CrossModCompat installed, the original hole reappears because HearthBelow still stores the original carve records.

**What HearthBelow does.** `HearthBelow.Patches.TerrainComp_InternalDoOperation_Patch.Prefix` checks `VoxelWorld.IsCarvedGroundAt(pos)`, which returns `true` only when `pos.y < surface - 0.35f` inside a carved zone. A surface Hoe click sits at surface height, so `IsCarvedGroundAt` returns `false` and vanilla `TerrainComp.LevelTerrain`, `RaiseTerrain`, or `SmoothTerrain` runs normally. RuneMagic's `FoundationRune.adjustTerrain` writes directly to `TerrainHolder.levelDeltas` and `modifiedHeights` in the same way. For a positive raise, vanilla `TerrainComp.RaiseTerrain` also skips any vertex whose surface heightmap is already strictly above the target height (`target < height`), even when a hole is carved underneath. None of those paths update HearthBelow's saved `CarveOp` list in the zone's ZDO (`CarveData.ZdoKey`), so HearthBelow replays the original cuts over the modified ground.

**What CrossModCompat changes.** CrossModCompat splits this fix into two groups so saved fills still replay even if a tool hook turns off:

- `Terrain.HearthBelow` wraps each call to `TerrainComp.LevelTerrain`, `RaiseTerrain`, and `SmoothTerrain` in a per-operation `Begin` and `End` transaction. When RuneMagic is installed, it wraps `FoundationRune.adjustTerrain` in the same way. Each transaction is scoped to a single `TerrainComp`, so multi-heightmap `TerrainOp.Awake` calls and multi-step `InternalDoOperation` calls run separate transactions per operation and zone. CrossModCompat also transpiles their vertex loops, including the skipped-vertex branch in `RaiseTerrain`. On the zone owner, the transaction syncs saved carve data once per operation, scans each affected owned voxel column for a cut floor below the heightmap surface, and queues one fill record per column. When the operation finishes, it checks whether the existing saved ops plus the new fill records fit within `HearthBelowPlugin.MaxOpsPerZone` (`Max Carves Per Zone`, 5000 by default). If they fit, it assigns one op ID, appends the records to the ZDO byte array through `CarveData.Serialize`, applies them immediately to the live `VoxelZone`, and calls `VoxelZone.Rush`. If that batch does not fit, it skips saving the fill and logs one warning for that zone.
- `Terrain.HearthBelow.Replay` decodes those fill records during HearthBelow's voxel replay. Each record is a `CarveOp` with `Type = 200` and `FloorHeight` set to the cut floor. Its `Sequence` field packs a 32-bit `"DNC\x01"` tag together with the float offset from the surface heightmap. The tag stays `"DNC\x01"` from `DeepNorthCompat` so older saves keep their fills. CrossModCompat transpiles `VoxelZone.ComputeOpBounds` and `VoxelZone.ApplyOpDensity` for `Type = 200` ops so they compute their Y bounds and raise voxel density from `FloorHeight` up to `surface + offset` without removing material. Because HearthBelow ignores unknown `Type` values, HearthBelow can still read the stream without CrossModCompat.

**A fix in HearthBelow.** Add a native surface-fill `VoxelOpType` to `CarveOp` and handle it in `ComputeOpBounds` and `ApplyOpDensity`. When surface `TerrainComp` edits raise, level, or smooth over an active `VoxelZone` column whose cut floor sits below the heightmap, emit fill ops for those columns.

## Grass is buried or floating after terrain edits in a dug zone

Fix group: `Grass.HearthBelow`. Runs on clients.

**What you see.** After you edit the ground in an area dug with HearthBelow, grass can end up buried or floating. Valheim puts the grass back before HearthBelow finishes rebuilding the ground.

**What Valheim and HearthBelow do.** Valheim's `ClutterSystem.IsHeightmapReady` checks only `Heightmap.HaveQueuedRebuild(mainCamera.transform.position, m_distance)`. Once a zone's `VoxelZone` mesh has replaced the heightmap (`!VoxelZone.IsSwapPending`), HearthBelow rebuilds modified voxel chunks across multiple frames and tracks pending work in `VoxelZone.DirtyChunkCount` and `_baking`. Valheim does not check those pending chunks, so `ClutterSystem` rebuilds grass against the old voxel collider.

**What CrossModCompat changes.** CrossModCompat postfixes `ClutterSystem.IsHeightmapReady`. When vanilla returns `true`, CrossModCompat checks every `Heightmap` within `ClutterSystem.m_distance` of the player, or of the main camera in free-fly. If any heightmap has an active `VoxelZone` (`!IsSwapPending`) with `DirtyChunkCount > 0` or `_baking.Count > 0`, CrossModCompat returns `false` so grass waits until HearthBelow finishes rebuilding.

**A fix in HearthBelow.** Postfix `ClutterSystem.IsHeightmapReady` to return `false` while any active `VoxelZone` within `ClutterSystem.m_distance` still has dirty or baking chunks.

## GPU grass floats over dug holes with FarLands or SteadyFrame

Fix group: `Grass.ColliderGround`. Runs on clients. Needs FarLands 1.7.6 or SteadyFrame 1.3.10.

**What you see.** When GPU grass is enabled in FarLands or SteadyFrame, digging a hole with HearthBelow can leave the grass floating at the original ground height.

**What the mods do.** FarLands and SteadyFrame both embed `ValheimMods.Shared.GpuGrass`. By default, the background worker places grass from a copy of the heightmap. When `GpuGrass.ForeignBuild(ClutterSystem)` returns `true`, grass placement switches to Valheim's collider-based `GetGroundInfo` path while GPU grass rendering and grass distance stay active. `ForeignBuild` checks Harmony patch owners on `ClutterSystem.GenerateVegPatch`, `ClutterSystem.GetGroundInfo`, and `InstanceRenderer.AddInstance`. HearthBelow replaces the terrain collider with its voxel mesh without patching those methods or changing the heightmap copy. Unless another mod already triggers `ForeignBuild`, `ForeignBuild` returns `false` and the worker places grass at the uncarved heightmap height.

**What CrossModCompat changes.** CrossModCompat prefixes `ValheimMods.Shared.GpuGrass.ForeignBuild` in every installed copy, including both FarLands and SteadyFrame when both are present. The prefix sets `__result = true` and returns `false` to skip the original method, so GPU grass samples HearthBelow's actual collider height.

**A fix in FarLands and SteadyFrame.** In `ValheimMods.Shared.GpuGrass.ForeignBuild`, detect HearthBelow or check whether any `VoxelZone` is active, and fall back to the collider ground path.

## Related fixes on other pages

- **Precision tools inside or over a HearthBelow hole.** Covered under `Terrain.HearthBelow.Precision` in [AdvancedTerrainModifiers](AdvancedTerrainModifiers.md#precision-tools-inside-or-over-a-hearthbelow-hole).
- **Decorative Ship Construction removing HearthBelow cave roofs.** Covered under `OdinShip.Construction` in [OdinShip](OdinShip.md#decorative-ship-construction-reshapes-terrain-and-has-non-solid-supports).
- **Grass waiting for ValheimPerformanceOptimizations terrain colliders.** Covered under `VPO.TerrainGrass` in [ValheimPerformanceOptimizations](ValheimPerformanceOptimizations.md#grass-floats-or-sinks-after-terrain-edits).
