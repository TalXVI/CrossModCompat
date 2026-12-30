# MultiUserChest

Covers MultiUserChest 0.6.2 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Open chest keeps showing items another player already took

Fix group: `Chests`. Runs on clients and the server. Requires `Chests.Registry`.

**What you see.** If another player or the server takes ownership of a chest while you have it open, the window can keep showing items that someone already took out.

**What MultiUserChest does.** `MultiUserChest.Patches.InventoryGuiPatch` transpiles `InventoryGui.UpdateContainer` so a chest stays open even when the local player is not the owner. It also postfixes `InventoryGui.Update` to call `m_currentContainer.CheckForChanges()` every frame so the open chest reloads from ZDO updates. If your client previously owned that chest, Valheim set `Container.m_inUse` to true locally. Once another peer takes ownership, vanilla `Container.SetInUse(false)` checks `m_nview.IsOwner()` and returns without clearing `m_inUse`. Because vanilla `Container.Load()` returns false immediately while `m_inUse` is true, `CheckForChanges()` can never reload the updated chest contents.

**What CrossModCompat changes.** `Chests` adds `Priority.First` prefixes to `Container.SetInUse` and `Container.Load`. When `SetInUse(false)` runs on a container that the local peer no longer owns, CrossModCompat clears `m_inUse` to false and invalidates AzuCraftyBoxes' query cache if AzuCraftyBoxes is active. When `SetInUse(true)` runs on a container that was not already in use, CrossModCompat refreshes the container right away through `Chests.Registry`. With MultiUserChest installed, the prefix on `Container.Load` also clears a stuck `m_inUse` flag whenever `Load` runs on a non-owned container, so `CheckForChanges()` picks up the owner's latest contents.

`Chests` also covers the Quick Stack refresh side in [Quick Stack - Store - Sort - Trash - Restock](QuickStack-Store-Sort-Trash-Restock.md#quick-stack-and-restock-read-outdated-chest-contents). For live chest refreshes when ZDO data arrives and click guards after ownership changes, see [Stale chest and boat hold updates](Valheim.md#stale-chest-and-boat-hold-updates-overwrite-newer-contents) and [Moving items after losing access to an open chest](Valheim.md#moving-items-after-losing-access-to-an-open-chest-deletes-them) in Valheim.

**A fix in MultiUserChest.** When closing a non-owned container, or right before calling `CheckForChanges()` in `InventoryGuiPatch.InventoryGuiUpdatePatch`, clear `m_inUse` directly instead of relying on vanilla `Container.SetInUse(false)`, which skips non-owners.

## Items put into a server-owned chest disappear on reload

Fix group: `MultiUserChest.LostItems`. Runs on clients and the server.

**What you see.** When you place an item into a specific slot of a chest owned by a dedicated server, the chest shows the item, but the item is gone the next time the chest loads.

**What MultiUserChest does.** When the chest owner handles a slot add or swap in `ContainerRPCHandler`, MultiUserChest calls `MultiUserChest.InventoryHelper.AddItemToInventory`. That helper calls Valheim's 5-argument `Inventory.AddItem(ItemData, int, int, int, bool)`. Unlike Valheim's other `AddItem` overloads, that overload guards its `Changed()` call with `if (Player.m_localPlayerExists)`. On a dedicated server, `Player.m_localPlayerExists` is false, so `Inventory.m_onChanged` does not fire and `Container.OnContainerChanged` does not call `Container.Save()` after `AddItem`. During a swap, removing the old item calls `Inventory.RemoveItem`, which fires `Changed()` and saves the removal, while the follow-up `AddItem` does not. Unless a later inventory change triggers a save on the chest, the server never writes the added item to the ZDO and the item disappears on reload.

**What CrossModCompat changes.** A postfix on `MultiUserChest.InventoryHelper.AddItemToInventory` checks for `__result && !Player.m_localPlayerExists`. When that condition holds, CrossModCompat calls `Inventory.Changed(false, false)` directly on the target inventory so `Container.OnContainerChanged` saves the chest right away on a dedicated server.

**A fix in MultiUserChest.** In `InventoryHelper.AddItemToInventory`, when `target.AddItem(...)` returns true and `!Player.m_localPlayerExists`, call `target.Changed()`. Alternatively, call `Container.Save()` on the owning container after handling the RPC.

## Consuming an item out of a shared chest can delete it

Fix group: `MultiUserChest.LostItems`. Runs on clients and the server.

**What you see.** You can eat or drink straight out of a chest owned by another player or the server. Sometimes another player swaps an unconsumable item into that slot, or you can no longer consume the item when the owner replies. In either case, the owner removes the item from the chest and the item disappears.

**What MultiUserChest does.** When a non-owner right-clicks an item in a chest, `InventoryGuiPatch.InventoryGuiOnRightClickItemPatch` checks `BlockConsume` and `localPlayer.CanConsumeItem(item, false)`. It then sets `BlockConsume = true` and sends `MUC_RequestItemConsume` with the slot coordinates. On the owner, `ContainerRPCHandler.RequestItemConsume` removes one item from `(itemPosX, itemPosY)` and returns that item in `RequestConsumeResponse`. On the requester, `InventoryHandler.RPC_RequestItemConsumeResponse` clears `BlockConsume` and checks `localPlayer.CanConsumeItem(response.item, false)` again. If the slot now holds an unconsumable item, or if the player can no longer consume the returned item when the response arrives, `CanConsumeItem` returns false. Nothing else runs, so the item removed from the chest is lost.

**What CrossModCompat changes.** A prefix on `MultiUserChest.InventoryHandler.RPC_RequestItemConsumeResponse(RequestConsumeResponse)` reads `response.item` for `Player.m_localPlayer`. If `item != null` and `!player.CanConsumeItem(item)`, CrossModCompat adds the item to `player.GetInventory()` with `AddItem(item)`. If there is no room in the inventory, CrossModCompat throws the item forward in front of the player via `InventoryHandler.DropItem(item, item.m_stack)`.

**A fix in MultiUserChest.** In `InventoryHandler.RPC_RequestItemConsumeResponse`, when `response.item != null` and `localPlayer.CanConsumeItem(response.item, false)` is false, add an `else` branch. Add `response.item` to `localPlayer.GetInventory()`, or call `DropItem` if the inventory is full.
