# PlanBuild

Covers PlanBuild 0.20.0 with AzuCraftyBoxes 1.8.28 (Hexium) and Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Adding materials to a plan from another player's chest gives them for free

Fix group: `PlanBuild.Chests`. Runs on clients. Needs AzuCraftyBoxes.

**What you see.** When you add materials to a plan, PlanBuild can pull them from nearby chests that AzuCraftyBoxes finds. If another player or the server owns the chest, the materials show up in the chest again and you get them for free.

**What PlanBuild does.** `PlanBuild.ModCompat.PatcherAzuCraftyBoxes` postfixes `PlanPiece.GetInventories` to wrap each nearby AzuCraftyBoxes `IContainer` in `PatcherAzuCraftyBoxes.AzuCraftyBoxesInventory`. When `PlanPiece` consumes materials, `AzuCraftyBoxesInventory.RemoveItem(string resourceName, int amount)` calls `container.RemoveItem(resourceName, amount)` and never calls `container.Save()`. On AzuCraftyBoxes' side, `VanillaContainer.RemoveItem` calls only `inventory.RemoveItem(...)`, which triggers `Inventory.Changed()` and `Container.OnContainerChanged()`. Because `Container.OnContainerChanged()` calls `Container.Save()` only when `IsOwner()` is true, Valheim never saves changes to a chest owned by another player or the server. Your local `Container` copy stays reduced until the chest's ZDO changes or the container reloads, while the ZDO and other players never lose the items.

**What CrossModCompat changes.** A postfix on `PlanBuild.ModCompat.PatcherAzuCraftyBoxes.AzuCraftyBoxesInventory.RemoveItem` reads the wrapper's `container` field (`AzuCraftyBoxes.IContainers.IContainer`) and calls `IContainer.Save()` after `RemoveItem` finishes. That call saves the updated chest inventory to its ZDO. AzuCraftyBoxes' own crafting handoff is covered in [AzuCraftyBoxes](AzuCraftyBoxes.md#crafting-from-shared-chests-overwrites-other-players-items).

**A fix in PlanBuild.** In `PatcherAzuCraftyBoxes.AzuCraftyBoxesInventory.RemoveItem`, call `container.Save()` right after `container.RemoveItem(resourceName, amount)`.
