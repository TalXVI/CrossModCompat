# ValheimPerformanceOptimizations

Covers ValheimPerformanceOptimizations 2.5.3 with Valheim 1.0.32. The materials entry also needs Valheim Visuals 1.5.2, and the animation entry also needs Zen.ModLib 1.15.3.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Grass floats or sinks after terrain edits

Fix group: `VPO.TerrainGrass`. Runs on clients. Stays `inactive` if `Threaded terrain collision baking enabled` is off.

**What you see.** Editing terrain while `Threaded terrain collision baking enabled` is on can make grass float or sink. The grass rebuilds against the old ground height while a nearby terrain collider is still updating.

**What ValheimPerformanceOptimizations does.** `ThreadedHeightmapCollisionBakePatch.IsHeightmapReadyPatch` postfixes `ClutterSystem.IsHeightmapReady` and calls `ThreadedHeightmapCollisionBakePatch.IsHeightmapReady(mainCamera.transform.position)`. That helper iterates `Heightmap.s_heightmaps` and calls `s_heightmap.IsPointInside(pos, 0f)`, so it tests only the single heightmap tile directly under the camera. It ignores neighboring heightmaps within `ClutterSystem.m_distance` whose colliders are still baking (`HeightmapFinished[map] == false`), so grass rebuilds against their stale colliders.

**What CrossModCompat changes.** CrossModCompat postfixes `ThreadedHeightmapCollisionBakePatch.IsHeightmapReady`. When VPO's check returns `true`, CrossModCompat checks every heightmap within `ClutterSystem.instance.m_distance` of the player, or of the camera in free-fly. If any heightmap is not marked ready in `HeightmapFinished`, CrossModCompat returns `false`. If VPO's `RebuildCollisionMeshPatch` is not attached to `Heightmap.RebuildCollisionMesh`, startup verification leaves the group `inactive`.

**A fix in ValheimPerformanceOptimizations.** Inside `ThreadedHeightmapCollisionBakePatch.IsHeightmapReady`, pass `ClutterSystem.m_distance` to `IsPointInside` and center the check on the local player unless the camera is in free-fly.

## Ground keeps its old collision when changed twice

Fix group: `VPO.TerrainBaking`. Runs on clients and the server. Stays `inactive` if `Threaded terrain collision baking enabled` is off.

**What you see.** With `Threaded terrain collision baking enabled` on, changing the ground again while ValheimPerformanceOptimizations is still updating its collision can leave the old collider in place. You then sink into the ground or stand above it until the terrain changes again.

**What ValheimPerformanceOptimizations does.** `ThreadedHeightmapCollisionBakePatch.RebuildCollisionMeshPatch` rewrites `Heightmap.m_collisionMesh` vertices on the main thread and calls `VPOTerrainCollisionBaker.RequestAsyncCollisionBake`. In `LateUpdate()`, `VPOTerrainCollisionBaker` schedules a `BakeCollisionJob` (`Physics.BakeMesh`) on a worker thread and moves the requests into `pendingHeightmaps`. It calls `pendingBake.Complete()` only in the next frame's `Update()`, right before assigning `sharedMesh`. If `RebuildCollisionMesh` runs again for a heightmap already in `pendingHeightmaps` before `pendingBake` completes, `SetVertices` mutates `m_collisionMesh` while the worker job is baking it. That race leaves a stale collider in place.

**What CrossModCompat changes.** CrossModCompat prefixes `RebuildCollisionMeshPatch` and checks `VPOTerrainCollisionBaker._instance.pendingHeightmaps`. If the incoming `Heightmap` is already baking, CrossModCompat calls `pendingBake.Complete()` first so the new mesh update runs cleanly against the finished bake. If VPO's `RebuildCollisionMeshPatch` is not attached to `Heightmap.RebuildCollisionMesh`, startup verification leaves the group `inactive`.

**A fix in ValheimPerformanceOptimizations.** Whenever a heightmap already in `pendingHeightmaps` is about to overwrite `m_collisionMesh`, call `pendingBake.Complete()` in `VPOTerrainCollisionBaker` or at the start of `RebuildCollisionMeshPatch`.

## Build preview turns off and on every frame

Fix group: `VPO.Placement`. Runs on clients.

**What you see.** While you hold a build tool, the preview piece turns off and back on every frame. Anything that relies on the piece staying active never runs. With AdvancedTerrainModifiers, precision tool overlays don't show up. With the precision raise tool, the mouse wheel does nothing and you can't see how high the ground will go.

**What ValheimPerformanceOptimizations and HarmonyX do.** `CharacterTransformCacheTranspiler` transpiles every method on `Character` and its subclasses that reads `this.transform`, including `Player.UpdatePlacement`. Valheim's `Player.UpdatePlacement` ends with a `foreach` loop over `m_ghostRippleDistance`. That loop's `try` and `finally` blocks sit right before the `!InPlaceMode() || IsDead()` branch that runs `m_placementGhost.SetActive(false)`. HarmonyX 2.9's `ILManipulator.WriteTo` silently drops a `leave` or `leave.s` instruction when that instruction sits last before `BeginFinallyBlock`. Transpiling `Player.UpdatePlacement` triggers that bug. Once the `foreach` loop's `finally` block finishes during `Player.Update`, execution falls straight into `m_placementGhost.SetActive(false)`. `Player.LateUpdate` then calls `UpdatePlacementGhost` and turns `m_placementGhost` back on. Components on the ghost, such as AdvancedTerrainModifiers' `OverlayVisualizer`, get disabled before they can run normally. Disabling the ghost stops `OverlayVisualizer.Update`, which calls `OnRefresh`, where `RaiseGroundOverlayVisualizer.OnRefresh` calls `GroundLevelSpinner.Refresh()`.

**What CrossModCompat changes.** CrossModCompat transpiles `Player.UpdatePlacement` to insert a `nop` immediately after any `leave` or `leave.s` instruction that precedes `BeginFinallyBlock`. That `nop` stops HarmonyX 2.9 from stripping the jump.

**A fix in ValheimPerformanceOptimizations.** Exclude `Player.UpdatePlacement` from `CharacterTransformCacheTranspiler`, or insert a `nop` after `leave` before `BeginFinallyBlock` until HarmonyX fixes `ILManipulator.WriteTo`.

## Valheim Visuals normal-map boost misses VPO material copies

Fix group: `VPO.Materials`. Runs on clients. Needs Valheim Visuals 1.5.2.

**What you see.** Valheim Visuals' normal-map boost misses the material copies that ValheimPerformanceOptimizations renders with.

**What the two mods do.** `PieceMaterialReplacer.TryCreate` clones vanilla materials onto five custom shaders with `enableInstancing = true`: `VPO/Piece`, `VPO/StaticRock`, `VPO/Vegetation`, `VPO/Creature`, and `VPO/Standard`. When the source material has `enableInstancing == false`, `TryCreate` also resets `_BumpScale` to `1f` on `VPO/StaticRock` replacements. Valheim Visuals' `Materials.Visit` tracks only materials whose shader name appears in `GameShaders.NormalMapped`. Because `GameShaders.NormalMapped` lists only vanilla shader names, `Materials.Visit` never picks up VPO's replacement materials. `Materials.Boost` already records `(bumpMapInstanceId, boostedValue) -> original` in `Materials.Boosted` so `Materials.Visit` can recover the unboosted baseline on a cloned material later. `MaterialSweep.Tick` waits 20 seconds between scans. `MaterialSweep.Walk` visits materials in batches and skips `Materials.Visit` while normal boost is off. A replacement created after boosting stays untracked until the next sweep and misses `Materials.Restore()` if boost turns off before then. On a non-instanced `VPO/StaticRock` replacement whose `_BumpScale` VPO reset to `1f`, `Materials.Visit` can also look up `1f` in `Materials.Boosted` and match an unrelated boosted value instead of keeping `1f` as the baseline.

**What CrossModCompat changes.** CrossModCompat adds the five `VPO/*` shader names to `GameShaders.NormalMapped._names` and clears its `_known` cache. A postfix on `PieceMaterialReplacer.TryCreate` checks whether the source material already has a baseline in `ValheimVisuals.Materials.Original` while the replacement is not tracked there yet. If the source is tracked and the replacement is not, the postfix records the source's baseline for the replacement in `Materials.Original`. If the source was not instanced and the replacement uses `VPO/StaticRock`, the postfix records the replacement's own `_BumpScale` instead. It also adds the replacement to `Materials.Fresh` for the next `Materials.Flush`. Changing the boost or turning it off already reaches the copy through `Materials.Original`.

**A fix in Valheim Visuals.** Add the five `VPO/*` shader names to `GameShaders.NormalMapped`. To track replacement copies immediately, including restores while boost is off, register replacements as `PieceMaterialReplacer.TryCreate` creates them or resolve their baseline from `PieceMaterialReplacer.VanillaByReplacement`. For non-instanced `VPO/StaticRock` copies, keep VPO's `1f` `_BumpScale` baseline instead of looking up `1f` in `Materials.Boosted` during a later sweep.

## Delayed attack animation changes dropped with Zen.ModLib

Fix group: `VPO.Animation`. Runs on clients. Needs Zen.ModLib 1.15.3.

**What you see.** Zen.ModLib's attack animation fix delays some animation changes, but ValheimPerformanceOptimizations treats those delayed changes as repeats and drops them before they reach the animator.

**What the two mods do.** Both mods prefix `ZSyncAnimation.SetBool(int, bool)`. `Zen.FixVanilla.FixExploitAttackAnim.ZSyncAnimation_SetBool` intercepts calls for the local player within 0.2 s of an attack, saves the requested value in `ZSyncAnimPending`, and rewrites `ref bool value` to `false`. `ValheimPerformanceOptimizations.Patches.AnimatorParameterCachePatch.SetBoolPrefix` caches the last bool value per bit in `BoolBitsByInstanceId` for recognized parameter hashes on owned views, and passes unknown hashes and non-owners through. When the incoming `value` matches the cached bit, `SetBoolPrefix` returns `false` to skip the original method. If VPO's prefix runs before Zen.ModLib's prefix, VPO caches the original value before Zen can rewrite it, or drops Zen's replayed update as a repeat.

**What CrossModCompat changes.** CrossModCompat adds an empty ordering prefix on `ZSyncAnimation.SetBool` with `after = ["ZenDragon.Zen.ModLib"]` and `before = ["dev.ontrigger.vpo"]`. In `Start()`, it verifies that Zen.ModLib's prefix runs before VPO's.

**A fix in ValheimPerformanceOptimizations or Zen.ModLib.** Declare explicit Harmony ordering: `[HarmonyAfter("ZenDragon.Zen.ModLib")]` on `AnimatorParameterCachePatch.SetBoolPrefix`, or `[HarmonyBefore("dev.ontrigger.vpo")]` on `FixExploitAttackAnim.ZSyncAnimation_SetBool`.

## Related fixes on other pages

- **Distant buildings, cull distances, and source materials with FarLands.** Covered under `FarLands.Rendering` in [FarLands](FarLands.md#distant-buildings-cull-distances-and-materials-with-valheimperformanceoptimizations).
- **Structural support hold while loading with SteadyFrame.** Covered under `SteadyFrame.Structures` in [SteadyFrame](SteadyFrame.md#structural-support-hold-never-starts-while-pieces-are-still-loading).
- **ValPerfMonitor breaking ZDO text saving when timing VPO.** Covered under `ValPerfMonitor.GenericHooks` in [ValPerfMonitor](ValPerfMonitor.md#measuring-generic-hooks-breaks-zdo-text-saving).
- **Grass waiting for HearthBelow's voxel ground rebuilds.** Covered under `Grass.HearthBelow` in [HearthBelow](HearthBelow.md#grass-is-buried-or-floating-after-terrain-edits-in-a-dug-zone).
