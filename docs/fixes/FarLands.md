# FarLands

Covers FarLands 1.8.3 with Valheim 1.0.32. The height limits entry also uses Heightmap Unlimited JvL 2.0.2 when installed, and the rendering entry needs ValheimPerformanceOptimizations 2.5.3.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Distant terrain stays hidden after leaving a dungeon

Fix group: `FarLands.Tiles`. Runs on clients.

**What you see.** When you enter or leave a dungeon, an error fires and the rest of the distant terrain can stay hidden after you come back out.

**What FarLands and Valheim do.** When `FarLands.TileView` creates a tile, it builds an inactive `GameObject("FarLands tile")` via `Object.SetActive(false)`, attaches `RenderGroupSubscriber`, and sets `Group = RenderGroup.Overworld`. Valheim's `RenderGroupSubscriber.Group` setter calls `Register()` immediately and adds `OnGroupChanged` to `RenderGroupSystem`'s `Overworld` event even though the object has never been active. When `TileView.Destroy()` later destroys a spare tile that was never activated, Unity does not run `OnDisable()`, so `RenderGroupSubscriber.Unregister()` never fires. On the next dungeon transition, `RenderGroupSystem.LateUpdate` flips `Overworld.Active` and invokes its `GroupChanged` delegate. The destroyed subscriber throws when it writes `m_renderer.enabled`, and that exception stops the remaining subscribers from turning back on.

**What CrossModCompat changes.** CrossModCompat prefixes `FarLands.TileView.Destroy` and calls `RenderGroupSubscriber.Unregister()` on `TileView.Object` before `Object.Destroy` runs.

**A fix in FarLands.** Unregister the `RenderGroupSubscriber` inside `TileView.Destroy`, or wait to set `RenderGroupSubscriber.Group` until the tile is activated.

## Distant terrain does not match height limits

Fix group: `Terrain.FarLands`. Runs on clients. Optional: Heightmap Unlimited JvL 2.0.2.

**What you see.** With Heightmap Unlimited JvL installed, smoothed ground edits past 8 m still stop at 8 m in the distance. Edits outside your configured limits are not clamped to those limits either. Distant terrain and the trees on it can shift height as you get closer. Without Heightmap Unlimited JvL, older out-of-range terrain edits are not clamped to Valheim's 8 m limits in the distance. FarLands may rebuild its distant scenery cache the first time you open a world with CrossModCompat installed, or after you change height limits.

**What FarLands does.** `FarLands.TerrainCompData.Parse` reads saved terrain height data and computes each vertex offset through `TerrainCompData.Delta(level, smooth)`. `Delta` clamps `level + smooth` to `[-8, 8]` only when `Math.Abs(level) <= 8f` and `Math.Abs(smooth) <= 1f`, and returns the unclamped sum otherwise. That rule clips smoothed edits past 8 m even when Heightmap Unlimited JvL raises the limits (200 m by default). At the same time, values outside the active bounds, or outside vanilla's 8 m bounds without a limit mod, stay unclamped instead of matching `TerrainComp.ApplyToHeightmap`. FarLands also keys its distant terrain and forest caches on `WorldIdentity.Of` and its building cache on `FarBuildings`' `identity` string. Neither key includes the active height limits.

**What CrossModCompat changes.** CrossModCompat patches `TerrainCompData.Parse` with a Cecil `ILManipulator` because `Parse` contains a `catch ... when` filter that HarmonyX's transpiler pipeline does not round-trip cleanly. The manipulator reads `Digitalroot.HeightmapUnlimitedJvL.Main.MinAbs()` and `Main.Max()` when Heightmap Unlimited JvL is installed, or uses `8f` and `8f` without it, and clamps `level + smooth` to `[-minDistance, maxOffset]`. Startup verification also checks `TerrainComp.ApplyToHeightmap` to confirm that its clamp matches those bounds. A postfix on `WorldIdentity.Of` and a transpiler on `FarBuildings`' cache-opening lambda append `|dnc-terrain2|<min>|<max>` to the cache identity. The `dnc-terrain2` prefix stays from `DeepNorthCompat` so existing caches stay valid. When height limits change, FarLands invalidates and rebuilds cached distant terrain, forests, and buildings the next time the world opens.

**A fix in FarLands.** In `TerrainCompData.Parse` and `TerrainCompData.Delta`, read the active height limits from Heightmap Unlimited JvL (`Main.Min()` or `Main.MinAbs()`, and `Main.Max()`), and fall back to `-8f` and `8f` when that mod is not installed. Vanilla `TerrainComp` stores no limit fields because Heightmap Unlimited JvL rewrites the `8f` literals in IL. Include the active bounds in `WorldIdentity.Of` and `FarBuildings`' cache identity.

## Distant buildings, cull distances, and materials with ValheimPerformanceOptimizations

Fix group: `FarLands.Rendering`. Runs on clients. Needs ValheimPerformanceOptimizations 2.5.3.

**What you see.** When ValheimPerformanceOptimizations draws pieces, rocks, trees, and plants in batches, three things break with FarLands. Hidden buildings keep drawing after FarLands switches to distant buildings. Batched pieces, trees, and rocks disappear early before FarLands takes over. Distant buildings, rocks, trees, leviathans, sea ice, and understorey can also be missed, misclassified, or look wrong in the distance.

**What the two mods do.**

- **Hidden buildings.** `FarLands.PieceHider.SwitchOff` and `RestoreSome` hide and restore loaded pieces through `Renderer.forceRenderingOff`. ValheimPerformanceOptimizations renders batched pieces with `IndirectRendering.IndirectInstance` components managed by `VPOBatchedPrefab`. VPO disables the `MeshRenderer` and enables `IndirectInstance`, and `IndirectInstance` ignores `forceRenderingOff`. `VPOBatchedPrefab.ResumeIndirectRendering` also enables every `IndirectInstance` in its `instances` array, so it turns pieces back on even after FarLands has hidden them.
- **Cull distances.** `FarLands.GameLods.Set` lowers the final `LODGroup` transition height on prefabs and live instances so loaded pieces, trees, and rocks stay visible until FarLands' distant scenery replaces them. ValheimPerformanceOptimizations computes `IndirectInstance.lodStartDistance` and `lodEndDistance` only once in `LodRanges.Assign`, so batched objects keep their old cull distance.
- **Source materials.** ValheimPerformanceOptimizations' `PieceMaterialReplacer` swaps materials onto copies with `VPO/*` shaders and keeps the originals in `PieceMaterialReplacer.VanillaByReplacement`. FarLands checks `sharedMaterials` and shader names, including `Custom/StaticRock`, `Custom/Vegetation`, and `Standard`, inside `GameLooks.Materials`, `RockTypes.IsBigRock`, `RockTypes.IsLeviathan`, `ModelLayer.HasCopy` (also called by `RockTypes.IsSeaIce`), `TreeTypes.IsBigPlant`, and `TreeTypes.IsUnderstorey`. Because those copies carry `VPO/*` shaders, FarLands fails to match them.

**What CrossModCompat changes.**

- **Hidden buildings.** CrossModCompat transpiles `PieceHider.SwitchOff` and `RestoreSome` to track hidden `MeshRenderer` instances and set `IndirectInstance.enabled = !hidden && !VPOBatchedPrefab.fallback` alongside `forceRenderingOff`. When `RestoreSome` skips a null renderer, CrossModCompat removes that unloaded renderer from the tracked set. A postfix on `VPOBatchedPrefab.ResumeIndirectRendering` re-disables any `IndirectInstance` whose `MeshRenderer` is currently hidden by FarLands. If the group rolls back, `RestoreSuspended` restores surviving suspended indirect instances according to each parent `VPOBatchedPrefab.fallback` state.
- **Cull distances.** A postfix on `FarLands.GameLods.Set` calls `LodRanges.Assign(root)`. It then toggles `enabled` off and back on for each enabled `IndirectInstance` under `root` so VPO picks up the new cull ranges.
- **Source materials.** CrossModCompat postfixes `GameLooks.Materials` and prefixes the material predicates in `RockTypes.IsBigRock`, `RockTypes.IsLeviathan`, `ModelLayer.HasCopy`, `TreeTypes.IsBigPlant`, and `TreeTypes.IsUnderstorey`. Each hook looks up the material in `PieceMaterialReplacer.VanillaByReplacement` and substitutes the original material before FarLands inspects it.

**A fix in FarLands or ValheimPerformanceOptimizations.** In FarLands, resolve replacement materials through `PieceMaterialReplacer.VanillaByReplacement`, refresh `LodRanges.Assign` after `GameLods.Set`, and sync `IndirectInstance.enabled` with `PieceHider`. For hiding and cull distances, ValheimPerformanceOptimizations can instead honor `Renderer.forceRenderingOff` on indirect instances and refresh LOD ranges when `LODGroup.SetLODs` changes. Material lookups still require `PieceMaterialReplacer.VanillaByReplacement` on FarLands' side.

## Related fixes on other pages

- **GPU grass floating over HearthBelow holes.** Covered under `Grass.ColliderGround` in [HearthBelow](HearthBelow.md#gpu-grass-floats-over-dug-holes-with-farlands-or-steadyframe).
