# MagicRevamp

Covers MagicRevamp 1.5.1 with Valheim 1.0.32. The spellbook entries (taking scrolls, crafting scrolls, eitr cost, spell cycling, and My Little UI spell counts) also need Backpacks 1.3.10 (Hexium). The spell count entry also needs My Little UI 1.2.35.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Taking stacks deletes items or removes scrolls twice

Fix group: `MagicRevamp.Inventory`. Runs on clients. Needs Backpacks.

**What you see.** While you hold a spell staff with a spellbook equipped, taking half or more of a stack from your inventory or a chest can delete the rest of the stack. Taking scrolls directly out of your spellbook can subtract them twice.

**What MagicRevamp does.** `MagicRevamp.Patches.InventoryPatch` postfixes `Inventory.ContainsItem`, `Inventory.GetAmmoItem`, and `Inventory.RemoveItem(ItemData, int)` so Valheim can see and consume scrolls inside `CycleSpells.SpellBookContainer(localPlayer)`. None of the three postfixes check whether `__instance` is `Player.m_localPlayer.GetInventory()` or whether the query is for `$ammo_spells`. Worse, `RemoveItem_Postfix` runs after vanilla `RemoveItem` has either removed a full stack without changing `item.m_stack` or reduced `item.m_stack` for a partial removal. Next, `RemoveItem_Postfix` clamps `amount = Mathf.Min(item.m_stack, amount)`. If you take half or more of a stack, `amount == item.m_stack` is true. `RemoveItem_Postfix` then calls `__instance.RemoveItem(item)` and deletes the rest of the stack from any inventory, chest, or spellbook. If you take less than half of a stack directly out of the spellbook, `item` stays in `SpellBookContainer().m_inventory`, and the postfix subtracts `amount` from `item.m_stack` a second time.

**What CrossModCompat changes.** CrossModCompat prefixes all three postfixes on `MagicRevamp.Patches.InventoryPatch`. `ContainsItem_Postfix` and `GetAmmoItem_Postfix` run only when `__instance` is the local player's inventory, the weapon's `m_ammoType` is `$ammo_spells`, and the item or requested ammo type is `$ammo_spells`. CrossModCompat replaces `RemoveItem_Postfix` with a guarded fallback. That fallback calls `SpellBookContainer().RemoveItem(item, amount)` only when vanilla returned `false`, `amount > 0`, `__instance` is the local player's inventory, both the weapon and the item use `$ammo_spells`, and the spellbook contains `item`.

**A fix in MagicRevamp.** Guard all three `InventoryPatch` postfixes with `ReferenceEquals(__instance, localPlayer.GetInventory())` and an `$ammo_spells` check. In `RemoveItem_Postfix`, remove the extra `__instance.RemoveItem(item)` block, and remove items from `SpellBookContainer()` only when `__result` is `false`.

## Crafted scrolls lose item data or duplicate

Fix group: `MagicRevamp.Crafting`. Runs on clients. Needs Backpacks.

**What you see.** Crafting a scroll while you have a spellbook equipped strips the scroll's per-item data and can leave a second copy in your inventory. If adding an item to your inventory fails while a spellbook is equipped, MagicRevamp throws an error.

**What MagicRevamp does.** `MagicRevamp.Patches.InventoryPatch.AddItem_Postfix` postfixes the 10-parameter `Inventory.AddItem(string, ...)` overload. The postfix reads `__result.m_dropPrefab.name` before checking `__result == null`, so it throws a `NullReferenceException` whenever `AddItem` returns `null`. When Valheim adds a `$bmr_scroll_` item and `SpellBookContainer().HaveEmptySlot()` is true, the postfix calls `SpellBookContainer().AddItem(__result.m_dropPrefab, __result.m_stack)` to spawn a fresh item from the prefab. Spawning a fresh item drops per-item fields such as `m_customData`, `m_crafterID`, `m_crafterName`, quality, and variant. `AddItem_Postfix` also never checks whether `__instance` is the player's inventory. Because it removes only `__result`, it misses any amount that merged into an existing stack in the player's inventory.

**What CrossModCompat changes.** CrossModCompat suppresses `AddItem_Postfix`. A transpiler at the start of `Inventory.AddItem(string, ...)` snapshots the local player's inventory whenever a spellbook is equipped and the requested prefab name either starts with `"BMR_"` or contains `"Scroll"`. If `AddItem` succeeds for a `$bmr_scroll_` and the spellbook has an empty slot, a finalizer compares the inventory before and after the call and moves the exact added `ItemData` slices into the spellbook. If the inventory change is ambiguous, CrossModCompat logs an error and skips the transfer. A change is ambiguous if an existing stack disappeared or shrank, or if total credited items exceed the requested amount. A change is also ambiguous if a credited stack differs from the returned scroll in name, quality, or world level, or if the returned stack's count differs from its credit. Stacks merge only when all stored fields and `m_customData` match. Any items that don't fit stay in the player's inventory.

**A fix in MagicRevamp.** In `AddItem_Postfix`, check `__result == null` first and verify `ReferenceEquals(__instance, localPlayer.GetInventory())`. Then move the newly added `ItemData`, or split the exact added count from that stack, into `SpellBookContainer()` instead of creating a new item from `m_dropPrefab`.

## Spells use the staff's base eitr cost

Fix group: `MagicRevamp.Eitr`. Runs on clients. Needs Backpacks (requires `MagicRevamp.Inventory`).

**What you see.** Casting a spell uses the staff's base eitr cost instead of the selected spell's base eitr cost, so switching to a cheaper or more expensive scroll doesn't change the base cost.

**What MagicRevamp does.** `MagicRevamp.Patches.AttackPatch.EitrTranspiler` patches `Attack.GetAttackEitr(Character, ItemData)` by replacing the `ldfld Attack.m_attackEitr` instruction with a call to `AttackPatch.GetAttackEitr(Attack)`. In Valheim, `Attack.GetAttackEitr(Character, ItemData)` loads that field from `weapon.m_shared.m_attack`, which is the shared weapon template rather than an active `Attack` instance. The template's `m_character` field is always `null`, so `AttackPatch.GetAttackEitr` never sees a `Player` and returns the staff's own `m_attackEitr` unchanged.

**What CrossModCompat changes.** CrossModCompat transpiles `Attack.GetAttackEitr(Character, ItemData)` after MagicRevamp so the replacement call also receives the `character` and `weapon` arguments. When `character` is a `Player` and `weapon.m_shared.m_ammoType` contains `"ammo_spells"`, CrossModCompat calls `Attack.FindAmmo(player, weapon)` and returns `ammo.m_shared.m_attack.m_attackEitr`. Valheim's skill reduction right after that read stays untouched.

**A fix in MagicRevamp.** Pass the `character` and `weapon` parameters of `Attack.GetAttackEitr(Character, ItemData)` into `AttackPatch.GetAttackEitr`. Resolve the scroll with `Attack.FindAmmo(player, weapon)` instead of reading `m_character` off `weapon.m_shared.m_attack`.

## Spell cycling picks hotbar scrolls and disagrees with the preview

Fix group: `MagicRevamp.Cycle`. Runs on clients. Needs Backpacks.

**What you see.** Cycling through spells can pick a scroll on your hotbar, and the next spell shown in the preview can differ from the one you get when you switch.

**What MagicRevamp does.** When no spellbook is equipped, `MagicRevamp.Functions.CycleSpells.ItemAt(ItemData)` tries to exclude hotbar slots 0 through 7. It joins the eight comparisons with `&&` instead of `||` (`ItemAt(0) == item && ... && ItemAt(7) == item`), so the check always returns `false`. Meanwhile, `CycleSpells.GetSpellHudNames` walks `m_inventory` in list order, keeps hotbar slots, and accepts any item that is `ItemType.Ammo` or starts with `$bmr_scroll_` without checking `m_ammoType`. `EquipNextSpell` orders eligible scrolls by grid position (`y * width + x`) and requires `ItemType.Ammo`, a matching `m_ammoType`, and `$bmr_scroll_`. However, when no scroll is equipped or when cycling wraps past the last eligible slot, `EquipNextSpell` falls back to `Inventory.GetAmmoItem(currentWeapon.m_shared.m_ammoType, null)`. That fallback still picks by lowest grid order, but it skips the `$bmr_scroll_` check, skips hotbar exclusion, and accepts `ItemType.AmmoNonEquipable` and `ItemType.Consumable` in addition to `ItemType.Ammo`. Finally, `CycleSpell` switches on `CountSpellStacks()` and prints `$bmr_onlyhaveonespell` on `case 1` without checking whether that single scroll is already equipped.

**What CrossModCompat changes.** CrossModCompat transpiles `CycleSpells.CycleSpell` to redirect `CountSpellStacks` and `EquipNextSpell`, and prefixes `CycleSpells.GetSpellHudNames`. Both paths share one scroll list built from the equipped spellbook, or from the player's inventory when no spellbook is equipped (excluding hotbar slots `y == 0`, `x` 0 through 7). CrossModCompat filters that list to `ItemType.Ammo`, `$ammo_spells`, and `$bmr_scroll_`, deduplicates entries by `m_shared.m_name`, and sorts them by `y * width + x`. When only one matching scroll exists and that scroll isn't equipped, the count hook returns `2` so `CycleSpell` enters its equip branch instead of stopping on `case 1`.

**A fix in MagicRevamp.** Change `&&` to `||` in `CycleSpells.ItemAt(ItemData)`. Share one grid-sorted list filtered to `$ammo_spells` and `$bmr_scroll_` between `EquipNextSpell` and `GetSpellHudNames`, and let `CycleSpell` equip the one available scroll when it isn't already the equipped ammo.

## Cycling spells opens the radial menu

Fix group: `MagicRevamp.CycleKey`. Runs on clients.

**What you see.** Pressing the default next-spell key (`G`) with a spell staff ready cycles your spell and opens Valheim's radial menu at the same time.

**What MagicRevamp does.** `MagicRevamp.Plugin._cycleSpell` defaults to `KeyCode.G`, and `Plugin.Update` polls `_cycleSpell` with `Input.GetKeyDown`. Valheim's `Player.HandleRadialInput` checks `"OpenRadial"`, which is also bound to `G` by default, so both actions fire on the same keypress.

**What CrossModCompat changes.** CrossModCompat prefixes `Player.HandleRadialInput` to skip the method and keep the radial menu closed when the two bindings collide. The prefix skips `HandleRadialInput` when the radial menu is closed, `"OpenRadial"` was just pressed on the local player, `_cycleSpell` is held, `"OpenRadial"`'s current action path matches `ZInput.KeyCodeToPath(_cycleSpell.Value, false)`, and `CycleSpells.StavesEquipped()` is `true`. If you rebind either key so the bindings no longer match, both actions work independently.

**A fix in MagicRevamp.** Use a default `_cycleSpell` key that doesn't collide with `"OpenRadial"`, or guard `Player.HandleRadialInput` when `_cycleSpell` shares `"OpenRadial"`'s binding and `CycleSpells.StavesEquipped()` is `true`.

## Selected spell name disappears after rejoining a world

Fix group: `MagicRevamp.SpellName`. Runs on clients.

**What you see.** After leaving a world and joining again without restarting Valheim, the name of your selected spell stays blank until you switch to a different spell.

**What MagicRevamp does.** `MagicRevamp.Patches.HudPatch` keeps `_lastSpellEquipped`, `_lastNextSpell`, and `_lastPrevSpell` in static fields. `UpdateSpellHud` updates `_spellHudText.text` only when the current spell name differs from `_lastSpellEquipped`. When that name changes, `UpdateSpellHud` also starts `PulseText` and `ShowAndFadeHud`, which displays the text at full alpha, waits `_spellHudDuration`, and fades it out. `UpdateSpellHud` checks `_lastNextSpell` and `_lastPrevSpell` the same way before updating the next and previous spell labels and running `ShowAndFadeHud`. When a new `Hud` wakes up in the next session with blank text elements, those static fields still hold the names from the previous session, so the HUD skips writing them.

**What CrossModCompat changes.** CrossModCompat postfixes `Hud.Awake` to reset `_lastSpellEquipped`, `_lastNextSpell`, and `_lastPrevSpell` to `""`.

**A fix in MagicRevamp.** Clear `_lastSpellEquipped`, `_lastNextSpell`, and `_lastPrevSpell` in `HudPatch.Awake_Postfix`.

## Woodcutting and mining spells fail on targets another player owns

Fix group: `MagicRevamp.Spells`. Runs on clients.

**What you see.** When another player's game owns a tree or rock, woodcutting and mining spells hit it at the staff's own tool tier instead of the scroll's tool tier. Tougher trees and ore take no damage, and you gain no Wood Cutting or Pickaxes skill. On creatures owned by another player, those spells can also deal damage even though they aren't supposed to hurt creatures.

**What MagicRevamp does.** `TreeBasePatch`, `TreeLogPatch`, `DestructiblePatch`, and `MineRock5Patch` patch `RPC_Damage` (along with `MineRock5.DamageArea`), while `MineRockPatch` patches `MineRock.RPC_Hit`. Each patch requires `__instance.m_nview.IsOwner()` before setting `hit.m_toolTier` from the caster's equipped scroll and calling `RaiseSkill` for `WoodCutting` or `Pickaxes`. When a remote peer owns the target, the damage RPC runs on that peer's game instead of the caster's. Because the remote peer doesn't know the caster's equipped scroll, `hit.m_toolTier` stays at the staff's own `m_toolTier` from `Attack` and no skill is granted. `CharacterPatch` cancels woodcutting and mining hits on creatures inside `Character.RPC_Damage`, which also runs only on the creature's owner.

**What CrossModCompat changes.** CrossModCompat transpiles `Damage(HitData)` on `TreeBase`, `TreeLog`, `Destructible`, `MineRock`, and `MineRock5` around `ZNetView.InvokeRPC`. The hook runs when the local player hits a valid wood or rock target that isn't owned locally with `scroll_woodcutting` or `scroll_mining` and matching chop or pickaxe damage. Before Valheim sends the RPC, CrossModCompat sets `hit.m_toolTier` from the scroll and raises `WoodCutting` or `Pickaxes`. On `MineRock5`, CrossModCompat raises `Pickaxes` twice to match MagicRevamp's `RPC_Damage` and `DamageArea` behavior. A prefix on `Character.Damage(HitData)` drops local woodcutting and mining hits on creatures, whether locally or remotely owned, before Valheim sends `RPC_Damage`.

**A fix in MagicRevamp.** Set `hit.m_toolTier` and raise the skill on the caster's side, either in `Damage` or when creating the hit, before sending `RPC_Damage` or `RPC_Hit`. Block woodcutting and mining hits on creatures in `Character.Damage` instead of only inside `RPC_Damage`.

## Can't unsummon your own summons after another player takes ownership

Fix group: `MagicRevamp.Summons`. Runs on clients.

**What you see.** If you leave a summon behind and come back after another player's game has taken ownership of it, MagicRevamp stops letting you unsummon it and lets the other player unsummon it instead.

**What MagicRevamp does.** Both `MagicRevamp.Plugin.Update` (the unsummon key check in `<Update>b__26_0`) and `MagicRevamp.Patches.TameablePatch.Postfix` (the `Tameable.GetHoverText` prompt) check `m_nview.IsOwner()` to decide whether a `BMR_` summon is yours. Valheim's `ZDOMan.ReleaseNearbyZDOS` transfers ZDO ownership to another peer when a creature is inside that peer's active area and either has no owner or is outside its current owner's active area. Because ownership moves, `IsOwner()` doesn't stay with the player who summoned the creature.

**What CrossModCompat changes.** CrossModCompat prefixes `Tameable.Command(Humanoid, bool)`. When the local player first commands a newly spawned `BMR_` summon whose `ZDOID.UserID` matches `ZDOMan.GetSessionID()`, CrossModCompat records the player's `GetPlayerID()` on the summon's ZDO under `CrossModCompat_Caster` if that key isn't set yet. Transpilers on `MagicRevamp.Plugin.<Update>b__26_0` and `MagicRevamp.Patches.TameablePatch.Postfix` replace `ZNetView.IsOwner()` with a check against `CrossModCompat_Caster`. Whenever `CrossModCompat_Caster` is `0`, such as on summons created before this fix, by a player without CrossModCompat, or without a qualifying command, the check falls back to `IsOwner()`. These patches update only MagicRevamp's unsummon key and hover checks. `Tameable.RPC_UnSummon` itself doesn't get caster authorization.

**A fix in MagicRevamp.** Store the summoner's `GetPlayerID()` on the summon's ZDO when the summon spawns, and compare that ID against `Player.m_localPlayer.GetPlayerID()` in `Plugin.Update` and `TameablePatch.Postfix` instead of calling `m_nview.IsOwner()`.

## Vanilla crosshair color feedback is overwritten

Fix group: `MagicRevamp.Hud`. Runs on clients.

**What you see.** MagicRevamp locks the color of Valheim's crosshair even when Valheim is changing it.

**What MagicRevamp does.** `MagicRevamp.Patches.HudPatch.UpdateCrosshair_Postfix` runs after `Hud.UpdateCrosshair`. Whenever `player == Player.m_localPlayer` and `Hud.m_crosshair != null`, the postfix overwrites `Hud.m_crosshair.color` with `Plugin._spellCrosshairColor.Value` if `_enableSpellHud` is on, or with `Color.white` if `_enableSpellHud` is off. MagicRevamp already draws and tints its own `_spellCrosshair` image on `_SpellPanel`, so overwriting `Hud.m_crosshair.color` breaks Valheim's normal crosshair color feedback for no reason.

**What CrossModCompat changes.** CrossModCompat unpatches `HudPatch.UpdateCrosshair_Postfix` from `Hud.UpdateCrosshair`. Valheim controls `Hud.m_crosshair.color` normally, and MagicRevamp's `_SpellPanel` and `_spellCrosshair` overlay still render.

**A fix in MagicRevamp.** Remove `HudPatch.UpdateCrosshair_Postfix`, and apply `_spellCrosshairColor` only to `_spellCrosshair`.

## Return-home portal is marked for removal when teleport is refused

Fix group: `MagicRevamp.Portal`. Runs on clients.

**What you see.** Walking into a return-home portal while Valheim refuses the teleport, such as while you are already teleporting or on portal cooldown, still marks the portal for removal as if you had gone through it.

**What MagicRevamp does.** `MagicRevamp.Functions.TeleportMagic.OnTriggerEnter` calls `component.TeleportTo(customSpawnPoint, component.transform.rotation, true)`, discards the `bool` result, and sets `m_teleported = true`. When `Player.TeleportTo` returns `false` because `IsTeleporting()` is true or `m_teleportCooldown < 2f`, `OnTriggerExit` still sees `m_teleported == true` and calls `RemovePortal()`.

**What CrossModCompat changes.** CrossModCompat transpiles `TeleportMagic.OnTriggerEnter` to inspect `TeleportTo`'s return value and skip setting `m_teleported = true` when Valheim rejects a locally owned player's teleport. When `!player.IsOwner()`, `Player.TeleportTo` returns `false` after forwarding `RPC_TeleportTo` to the owner, so CrossModCompat leaves that case alone.

**A fix in MagicRevamp.** In `TeleportMagic.OnTriggerEnter`, set `m_teleported = true` only when `component.TeleportTo(...)` returns `true` or `!component.IsOwner()`.

## My Little UI misses spells stored in your spellbook

Fix group: `MagicRevamp.AmmoDisplay`. Runs on clients. Needs Backpacks and My Little UI (requires `MagicRevamp.Inventory`).

**What you see.** With a spell staff equipped, My Little UI counts the selected spell in your inventory and misses the scrolls stored in your spellbook.

**What MagicRevamp and My Little UI do.** `MyLittleUI.AmmoCountIcon+ElementExtraData.UpdateState` resolves the active ammo with `GetCurrentAmmo(player)`, which can find a scroll inside the spellbook through MagicRevamp's `GetAmmoItem` postfix. `UpdateState` then counts how many scrolls remain by calling `player.GetInventory().CountItems(currentAmmo.m_shared.m_name, -1, true)`. MagicRevamp doesn't patch `Inventory.CountItems`, so scrolls in the spellbook count as `0`.

**What CrossModCompat changes.** CrossModCompat transpiles `ElementExtraData.UpdateState` to redirect the selected-ammo `CountItems` call while leaving the bait `CountItems` call untouched. When the item's `m_ammoType` is `$ammo_spells`, the queried inventory is the local player's inventory, and the item is inside the equipped spellbook, CrossModCompat calls `CountItems` on the spellbook inventory instead.

**A fix in MagicRevamp or My Little UI.** Either have MagicRevamp count scrolls from `SpellBookContainer()` for `$ammo_spells` items when a spell staff is equipped, or have My Little UI count against the inventory that holds `currentAmmo`.
