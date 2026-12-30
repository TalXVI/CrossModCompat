# SteadyFrame

Covers SteadyFrame 1.5.1 with Valheim 1.0.32. The structural support entry also needs ValheimPerformanceOptimizations 2.5.3.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Structural support hold never starts while pieces are still loading

Fix group: `SteadyFrame.Structures`. Runs on clients. Needs ValheimPerformanceOptimizations 2.5.3. Stays `inactive` if VPO's `ZNetSceneObjectManagementPatch` prefix isn't attached to `ZNetScene.CreateDestroyObjects`.

**What you see.** SteadyFrame extends Valheim's built-in 30-second wait up to 120 seconds so buildings don't collapse while nearby pieces are still loading. When ValheimPerformanceOptimizations manages object loading, SteadyFrame's extra hold never starts, so only Valheim's 30-second wait applies while pieces are still spawning.

**What the two mods do.** Vanilla `WearNTear.ShouldUpdate` holds support updates for 30 seconds after `m_createTime`. `SteadyFrame.Structures.Patch_WearNTear_ShouldUpdate_Guard` postfixes `WearNTear.ShouldUpdate` and calls `SteadyFrame.Structures.StructureGuard.MayCheck` to extend that hold up to 120 seconds while nearby sectors still have uncreated ZDOs. To find those sectors, `StructureGuard.Collect()` reads Valheim's `ZNetScene.m_tempCurrentObjects2` through its static `Pending` field ref and records them in `PendingSectors`. Normally, `ZNetScene.CreateObjectsSorted` populates `m_tempCurrentObjects2` with pending ZDOs. When `ValheimPerformanceOptimizations.Patches.ObjectManagement.ZNetSceneObjectManagementPatch.ZNetScene_CreateDestroyObjects_Prefix` returns `false` to replace `ZNetScene.CreateDestroyObjects`, VPO tracks pending nearby ZDOs in its own static `List<QueuedZDO> QueuedNearObjects` and never populates `m_tempCurrentObjects2`. Because `m_tempCurrentObjects2` stays empty, `PendingSectors` stays empty too, `StructureGuard.MayCheck` always returns `true`, and only Valheim's 30-second wait applies.

**What CrossModCompat changes.** CrossModCompat transpiles `StructureGuard.Collect()` to swap its `List<ZDO>` and `List<ZDO>.Enumerator` locals directly to VPO's `List<QueuedZDO>` (`QueuedNearObjects`) and `List<QueuedZDO>.Enumerator`. Each iteration then loads `QueuedZDO.ZDO` without boxing. During startup verification, if VPO's prefix is not attached to `ZNetScene.CreateDestroyObjects`, CrossModCompat leaves SteadyFrame's native collector untouched.

**A fix in SteadyFrame.** In `StructureGuard.Collect()`, check whether VPO's `ZNetSceneObjectManagementPatch` is active on `ZNetScene.CreateDestroyObjects`. When it is, read pending sectors from `QueuedNearObjects`.

## Related fixes on other pages

- **Blocked dungeon doors with QuickTeleport.** Covered under `QuickTeleport.DungeonDoors` in [QuickTeleport](QuickTeleport.md#blocked-dungeon-doors-with-steadyframe).
- **GPU grass floating over HearthBelow holes.** Covered under `Grass.ColliderGround` in [HearthBelow](HearthBelow.md#gpu-grass-floats-over-dug-holes-with-farlands-or-steadyframe).
