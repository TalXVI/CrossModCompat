# AdvancedTerrainModifiers

Covers AdvancedTerrainModifiers 1.6.2 with Valheim 1.0.32. The precision height limits entry also needs Heightmap Unlimited JvL 2.0.2, and the HearthBelow entry also needs HearthBelow 0.7.1 (Hexium).

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Players working on the ground together undo each other's work

Fix group: `Terrain.SharedGround`. Runs on clients and the server.

**What you see.** Valheim has the owner of an area save everyone's changes to the ground so nothing gets lost. AdvancedTerrainModifiers makes you the owner each time you edit the ground instead, even with vanilla tools. If you and another player work next to each other, you each save your own copy of the ground. One of you then loses your work.

**What AdvancedTerrainModifiers does.** `TerrainTools.Core.PreciseTerrainModifier.ApplyOperationPrefix` prefixes `TerrainComp.ApplyOperation` and calls `__instance.m_nview.ClaimOwnership()` whenever `!__instance.m_nview.IsOwner()`. The prefix claims ownership because the player's scrolled modifier values live only in static fields on the acting client: `RadiusModifier.lastTotalDelta`, `SharpnessModifier.lastTotalRaiseDelta`, `SharpnessModifier.lastTotalSmoothDelta`, and `GroundLevelSpinner.Value`. `TerrainOp.Settings` does not carry those four values. When two players edit ground in the same zone, each swing steals ownership and writes from that client's own `TerrainComp` state.

**What CrossModCompat changes.** CrossModCompat transpiles `ApplyOperationPrefix` to check `ZNetView.HasOwner()` instead of `IsOwner()`, so the prefix claims ownership only when nobody owns the zone. A `Priority.Last` postfix on `TerrainOp.Settings.Serialize` appends a `0x434D4347` marker and those four floats to the end of the `ZPackage`, after any bytes that HearthBelow adds. A prefix on `TerrainComp.RPC_ApplyOperation` checks for that trailer and temporarily loads the sender's four values into the static fields while the operation runs on the zone owner. A finalizer on `TerrainComp.RPC_ApplyOperation` then restores the owner's own values.

**A fix in AdvancedTerrainModifiers.** Write those four modifier values into the `TerrainOp` RPC payload and apply them during `RPC_ApplyOperation` on the zone owner. When another peer already owns the zone, skip `ClaimOwnership()`.

## Precision raise stops at 8 m with Heightmap Unlimited JvL

Fix group: `Terrain.PrecisionLimits`. Runs on clients and the server. Needs Heightmap Unlimited JvL 2.0.2. Stays off if AdvancedHeightMap is installed.

**What you see.** Even when Heightmap Unlimited JvL raises the height limits (200 m by default), the precision raise tool in AdvancedTerrainModifiers still stops at the vanilla 8 m limit. When HearthBelow handles an edit inside a dug hole, the tool can still raise only as far as HearthBelow allows.

**What the two mods do.** `TerrainTools.Core.TerrainOperations.PreciseRaiseTerrain` clamps `comp.m_levelDelta[item.Index]` with `AdvancedHeightMapAPI.GetMinHeightChange()` and `AdvancedHeightMapAPI.GetMaxHeightChange()`. When AdvancedHeightMap is not installed, those helpers return `-8f` and `8f`. Heightmap Unlimited JvL exposes its limits through `Digitalroot.HeightmapUnlimitedJvL.Main.Min()` and `Main.Max()`. Because Heightmap Unlimited JvL transpiles only vanilla `TerrainComp.LevelTerrain`, `RaiseTerrain`, and `ApplyToHeightmap`, it never patches `PreciseRaiseTerrain`.

**What CrossModCompat changes.** When Heightmap Unlimited JvL is installed and AdvancedHeightMap is absent, CrossModCompat transpiles `PreciseRaiseTerrain` to replace the `GetMinHeightChange()` and `GetMaxHeightChange()` calls with `Main.Min()` and `Main.Max()`.

**A fix in AdvancedTerrainModifiers.** When `AdvancedHeightMapAPI.IsAvailable` is `false`, read Heightmap Unlimited JvL's `Main.Min()` and `Main.Max()`. Vanilla `TerrainComp` stores no height-limit fields because Heightmap Unlimited JvL rewrites the `-8f` and `8f` literals in IL.

## Precision tools inside or over a HearthBelow hole

Fix group: `Terrain.HearthBelow.Precision`. Runs on clients and the server. Needs HearthBelow 0.7.1 (Hexium) and requires `Terrain.HearthBelow` and `Terrain.HearthBelow.Replay`.

**What you see.** Inside a hole dug with HearthBelow, precision raising and smoothing turn your 2 m square brush (1 m radius) into a 1 m circle (0.5 m radius). They also force raises of at least 0.1 m even when you scroll lower, and flatten the ground when the raise height is 0. On the surface over a HearthBelow hole, precision raising and smoothing leave the hole open because HearthBelow replays the original saved hole over the updated ground.

**What the two mods do.** `VoxelWorld.IsCarvedGroundAt(position)` returns `true` when `position.y < surface - 0.35f` in a carved zone. Inside carved ground, `HearthBelow.Patches.TerrainOp_Awake_Patch.Prefix` routes local placements straight to `TerrainComp_InternalDoOperation_Patch.ApplyAsVoxelOps` before `PreciseTerrainModifier.TerrainOpDeserializePostfix` runs for that placement. `TerrainOp.Settings.Deserialize` returns the prefab's own `m_settings` directly, and `TerrainOpDeserializePostfix` mutates that object in place by setting `m_smoothRadius` or `m_raiseRadius` to `float.NegativeInfinity` and `m_raiseDelta` to `GroundLevelSpinner.Value`. As a result, local placements stay untagged until the client has deserialized that prefab at least once. Later local placements start out with the previous deserialized placement's raise height instead of the current `GroundLevelSpinner.Value`. Even once a placement is tagged, HearthBelow's voxel methods misread those values. `VoxelWorld.RaiseAt` and `VoxelWorld.SmoothAt` clamp radius to `[0.5f, 6f]` and turn `-Infinity` into a 0.5 m radius. `SmoothAt` always passes `square: false`, and `RaiseAt` sends `delta == 0f` to `FlattenAt`. `ClampRaiseDelta` also clamps `Mathf.Abs(delta)` into `[0.1f, 8f]`, and `VoxelWorld.RPC_Carve` runs `ClampRaiseDelta` again on the zone owner. On the surface over a hole, `PreciseTerrainModifier.RaiseTerrainPrefix` and `SmoothTerrainPrefix` redirect into `PreciseRaiseTerrain` and `PreciseSmoothTerrain`. They skip vanilla `TerrainComp.RaiseTerrain` and `SmoothTerrain`, so vanilla surface-fill hooks never see those vertices.

**What CrossModCompat changes.** CrossModCompat transpiles `TerrainOp_Awake_Patch.Prefix` to detect precision `TerrainOp` objects by their `OverlayVisualizer` child. Before `ApplyAsVoxelOps` runs, the prefix tags their `TerrainOp.Settings` with a `-Infinity` radius and `GroundLevelSpinner.Value`. In `VoxelWorld.RaiseAt` and `SmoothAt`, a `-Infinity` radius selects a square footprint with radius `1f` (a 2 m square). Under that radius, `RaiseAt` skips `FlattenAt` and returns `false` when raise delta is `0f`, and allows AdvancedTerrainModifiers' `0.05f` scroll step (`0.05f <= delta < 0.1f`). In `VoxelWorld.RPC_Carve`, CrossModCompat replaces `ClampRaiseDelta` with `StepDelta` directly so the zone owner keeps received ops with `0.05f <= delta < 0.1f` without needing a `-Infinity` radius. For surface edits over a hole, CrossModCompat wraps `PreciseRaiseTerrain` and `PreciseSmoothTerrain` in `HearthTerrainPatch`'s per-operation fill transaction. It also transpiles their vertex loops, including vertices that `PreciseRaiseTerrain` normally skips because the heightmap is already above the target, to record saved fills for the carved columns underneath.

**A fix in HearthBelow.** Recognize precision `TerrainOp` prefabs or `-Infinity` radii in `TerrainOp_Awake_Patch.Prefix`, `RaiseAt`, `SmoothAt`, and `RPC_Carve`. Keep a 2 m square footprint (1 m radius), treat a 0 precision raise delta as a no-op, and allow 0.05 m steps. When surface heightmap edits raise or smooth above a cut floor, fill the carved columns underneath.

## Related fixes on other pages

- **Precision tool overlays and scroll wheel with ValheimPerformanceOptimizations.** Covered under `VPO.Placement` in [ValheimPerformanceOptimizations](ValheimPerformanceOptimizations.md#build-preview-turns-off-and-on-every-frame).
