# Quick Stack - Store - Sort - Trash - Restock

Covers Quick Stack - Store - Sort - Trash - Restock 1.4.16 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Quick stack and restock read outdated chest contents

Fix group: `Chests`. Runs on clients and the server. Requires `Chests.Registry`.

**What you see.** If another player or an ownership change recently modified a nearby chest, your game can still hold an old copy of that chest when you quick stack or restock. As a result, quick stack and restock skip items or move them against outdated chest contents.

**What Quick Stack - Store - Sort - Trash - Restock does.** `QuickStackStore.QuickStackModule.DoQuickStack` finds nearby containers within `QuickStackStore.QSSConfig.QuickStackConfig.QuickStackToNearbyRange` and passes them to `QuickStackIntoMultipleContainers`. `QuickStackStore.RestockModule.DoRestock` finds nearby containers within `QuickStackStore.QSSConfig.RestockConfig.RestockFromNearbyRange` and passes them to `RestockFromMultipleContainers`. Both methods read `container.m_inventory` straight off each `Container` component without calling `Container.Load()` first. Vanilla Valheim polls `Container.CheckForChanges()` only once a second, and it skips loading if a chest still has `m_inUse` set after losing ownership. Because of that, `container.m_inventory` can lag behind the ZDO's current `ZDOVars.s_items`.

**What CrossModCompat changes.** `Chests` adds prefixes and finalizers to `QuickStackStore.QuickStackModule.DoQuickStack` and `QuickStackStore.RestockModule.DoRestock`. Before either operation runs, CrossModCompat scans every loaded container tracked by `Chests.Registry` within range of the player and calls `Container.Load()` on each valid container. Quick stack uses `QuickStackToNearbyRange`, and restock uses `RestockFromNearbyRange`. Vanilla `Container.Load()` skips containers that are already at `m_lastRevision` or still marked `m_inUse`, so those calls reload every non-in-use chest whose ZDO revision moved ahead of `m_inventory`.

`Chests` clears stuck non-owner `m_inUse` flags during `SetInUse(false)`. On `Container.Load()`, `Chests` clears those flags when MultiUserChest is installed (see [MultiUserChest](MultiUserChest.md#open-chest-keeps-showing-items-another-player-already-took)), and `Chests.Window` clears them on clients when MultiUserChest is not installed. `Network.Takeovers` also reloads loaded chests as soon as ZDO updates arrive (see [Valheim](Valheim.md#stale-chest-and-boat-hold-updates-overwrite-newer-contents)).

**A fix in Quick Stack - Store - Sort - Trash - Restock.** Before `QuickStackIntoMultipleContainers` or `RestockFromMultipleContainers` reads `container.m_inventory`, iterate over each nearby container returned by `ContainerFinder.FindContainersInRange`. Clear any stale non-owner `m_inUse` flag first, then call `container.Load()`.
