# OdinShip

Covers OdinShip 0.8.8 with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Rowing a canoe applies force on non-owners

Fix group: `OdinShip.Core`. Runs on clients and the server.

**What you see.** When you row a canoe at half or full speed, every other player or server that has the boat loaded also pushes its own copy.

**What OdinShip does.** `OdinShip.ShipPatches.CustomFixedUpdate` postfixes `Ship.CustomFixedUpdate`. When the ship's name contains `DoubleRowingCanoe` or `RowingCanoe` and `HasPlayerOnboard()` is true, the postfix adds a `ForceMode.VelocityChange` force at `Ship.Speed.Half` and `Ship.Speed.Full`. At `Ship.Speed.Slow`, the force cancels out to zero. Valheim's `Ship.CustomFixedUpdate` returns early when `!m_nview.IsOwner()`, so only the boat's owner drives physics. OdinShip's postfix still runs on every peer and never checks `m_nview.IsOwner()`.

**What CrossModCompat changes.** A prefix on `OdinShip.ShipPatches.CustomFixedUpdate` skips the postfix unless the ship's `m_nview` is non-null, valid, and owned by the local peer (`IsOwner()`).

**A fix in OdinShip.** At the start of `ShipPatches.CustomFixedUpdate`, check `m_nview != null && m_nview.IsValid() && m_nview.IsOwner()` before applying force.

## Ship nameplates and looks stay stale for other players

Fix group: `OdinShip.Core`. Runs on clients (the `OdinShip.Core` group also loads on servers for canoe rowing and War Ship turret ammo).

**What you see.** Renaming a ship with a nameplate updates the nameplate only for the ship's owner. Changing a ship's figurehead or sail can also leave other players seeing the old look.

**What OdinShip does.** Two things go wrong in `OdinShip.ShipCustomization` and `OdinShip.ShipCustomizationPatch`:

- When you rename a ship, `ShipCustomization.RPC_SetShipName` writes the `shipName` ZDO key and then calls `m_nview.InvokeRPC("OnCustomizationChanged")` without a target peer. Valheim's single-argument `InvokeRPC` sends only to `m_zdo.GetOwner()`, so other players who already have the ship loaded never get notified.
- When you cycle a figurehead or sail, `ShipCustomizationPatch.CycleObject` and `CycleMaterial` write `odinship_figurehead_index` or `odinship_sail_index` to the ZDO. Both methods then immediately call `nview.InvokeRPC(ZNetView.Everybody, "OnCustomizationChanged")`. That routed RPC can reach other clients before the updated ZDO arrives. When that happens, `UpdateVisuals()` redraws with the old index and never runs again after the new ZDO replicates. `ShipCustomization` also defines `ShieldMaterials` and `HullMaterials` with `odinship_shield_index` and `odinship_hull_index`, though `BigCargoShip` and `WarShip` ship with 0 shield materials and 0 hull materials.

**What CrossModCompat changes.** On clients, a postfix on `ShipCustomization.UpdateVisuals` records the last drawn values of `shipName`, `odinship_figurehead_index`, `odinship_sail_index`, `odinship_shield_index`, and `odinship_hull_index` from the ship's ZDO. Every 0.25 seconds, CrossModCompat compares each tracked ship's ZDO against those saved values and calls `UpdateVisuals()` again when any value changes.

**A fix in OdinShip.** Change `RPC_SetShipName` to broadcast `m_nview.InvokeRPC(ZNetView.Everybody, "OnCustomizationChanged")`. To keep visuals in sync after replication catches up, either pass the new values in the RPC payload or poll the customization ZDO keys on a short timer or on ZDO updates.

## Destroying a War Ship loses its ballista ammo

Fix group: `OdinShip.Core`. Runs on clients and the server.

**What you see.** Destroying a War Ship deletes any ammo loaded in its built-in ballista instead of dropping the ammo like a normal ballista does.

**What OdinShip does.** `OdinShip.Turret_Awake_Patch` transpiles `Turret.Awake` so custom ship turrets (`warshipturret`, `skuldelevturret`, `caravelturret`, and `tauruswarshipturret`) resolve `m_nview` from their parent via `GetComponentInParent<ZNetView>()`. Valheim's `Turret.Awake` still calls `GetComponent<WearNTear>()` on the turret itself and binds `Turret.OnDestroyed` to `m_onDestroyed`. On `WarShip`, `warshipturret` has `m_returnAmmoOnDestroy = true` and shares the ship's `ZNetView`. The `WearNTear` component lives on the parent `WarShip` instead of the turret, so `GetComponent<WearNTear>()` returns null and `Turret.Awake` never subscribes `Turret.OnDestroyed`.

**What CrossModCompat changes.** A postfix on `Turret.Awake` looks for a `warshipturret` with no `WearNTear` of its own under a `WarShip` `Ship` whose `ZNetView` matches `Turret.m_nview`. When the parent ship has a `WearNTear`, CrossModCompat subscribes `Turret.OnDestroyed` to the ship's `WearNTear.m_onDestroyed`.

**A fix in OdinShip.** In `Turret_Awake_Patch` or a postfix on `Turret.Awake`, fall back to `GetComponentInParent<WearNTear>()` when a custom ship turret has no `WearNTear` of its own. Subscribe `OnDestroyed` to that parent `WearNTear`.

## Ship and ballista hotkeys fire in menus, and T opens emotes

Fix group: `OdinShip.Input`. Runs on clients.

**What you see.** Pressing `G`, `H`, `K`, or `T` while typing in a text box, looking at the map, or using the radial menu can still trigger ship customization or switch ballista mode. Pressing `T` while aiming at a ship's ballista also opens Valheim's emote menu.

**What OdinShip does.** Two postfixes handle these hotkeys: `OdinShip.ShipCustomizationPatch.Player_Update_Postfix` handles `G`, `H`, `J`, `L`, and `K`, and `OdinShip.TurretModePatch.Player_Update_Postfix` handles `T` on turrets accepted by `TurretModePatch.IsCustomTurret`. On `BigCargoShip` and `WarShip`, `J` and `L` do nothing because those ships have 0 shield materials and 0 hull materials. Both postfixes check `Player.m_localPlayer`, the hover target, and ZDO ownership. For UI state, they check only `Chat.instance.HasFocus()`, `Menu.IsVisible()`, `Console.IsVisible()`, and `InventoryGui.IsVisible()`. Neither handler calls `Player.TakeInput()`, which also blocks input during `TextInput` (signs and rename dialogs), `StoreGui`, `TextViewer`, `Minimap`, `GameCamera.InFreeFly()`, the barber UI, build search, death, cutscenes, and teleporting. Neither handler checks `Hud.InRadial()`. Because `T` is also Valheim's default `OpenEmote` key, `Player.HandleRadialInput` opens the emote radial menu on the same press that switches ballista mode.

**What CrossModCompat changes.** Prefixes on both `Player_Update_Postfix` handlers require `Player.TakeInput()` to be true and block the keys while a radial menu is open, including the press that closes the radial. Because `G` is also Valheim's `OpenRadial` key, a `G` press that opens the radial from outside still runs `ShipCustomizationPatch`. Routing both handlers through `Player.TakeInput()` means [TeleportEverything](TeleportEverything.md#hotkeys-still-fire-while-the-configuration-panel-is-open)'s config panel blocks OdinShip's hotkeys too. A separate prefix on `Player.HandleRadialInput` skips opening emotes when you press `KeyCode.T` while aiming at a turret that `TurretModePatch.IsCustomTurret` accepts and no radial is already open.

**A fix in OdinShip.** Replace the manual UI checks in both `Player_Update_Postfix` methods with `player.TakeInput()` and a radial-menu gate that also blocks the frame a radial closes. Account for `OpenRadial` if `G` stays bound. To fix the emote conflict, bind a different ballista toggle key or skip `Player.HandleRadialInput` only on `KeyCode.T` presses while hovering a custom ship turret with no radial open.

## Adding fish to a FishPress owned by another peer can lose the fish

Fix group: `OdinShip.FishPress`. Runs on clients and the server.

**What you see.** When another player or the server takes ownership of a FishPress while you feed fish into it, OdinShip removes a fish from your inventory even if the press never queues the fish.

**What OdinShip does.** `OdinShip.FishPress.OnAddFish` removes one fish from `user.GetInventory()` first and then calls `m_nview.InvokeRPC("RPC_AddFish", item.m_dropPrefab.name)`, which targets `m_zdo.GetOwner()`. `RPC_AddFish` calls `QueueItem` only if `m_nview.IsOwner() && IsFishAllowed(name)`. The RPC never checks processing state, queue capacity, distance, or wards. If ownership moved before the RPC arrived or the receiver cannot accept the fish, `RPC_AddFish` ignores the request after the fish is already gone.

**What CrossModCompat changes.** A postfix on `FishPress.OneTimeInitialization` registers four routed RPCs on the press: `CrossModCompat.OdinShip.FishCapability.v2`, `CrossModCompat.OdinShip.FishCapabilityResult.v2`, `CrossModCompat.OdinShip.PaidFish.v2`, and `CrossModCompat.OdinShip.FishResult.v2`. A prefix replaces `FishPress.OnAddFish`.

Before taking a fish, the client checks that the press is initialized, idle, and has room. It also checks that the player is alive, not loading, and within 8 m. The client then queries the ZDO owner with `FishCapability.v2`, capped at 64 pending records and a 5-second timeout. If the owner does not answer within 5 seconds, for example when the owner does not have CrossModCompat installed, the query times out. The fish stays in your inventory, and CrossModCompat shows `"The fish press did not answer. Your fish has been kept."`.

After the owner confirms ownership with `FishCapabilityResult.v2`, the client removes 1 fish and sends `PaidFish.v2`. The owner checks through `ZNetView.HandleRoutedRPC` that the RPC targeted the owner directly. The owner then checks that the sender owns the player, and that the player is alive, not loading, within 8 m, and permitted by wards. It also checks that the press is still idle with space. When all checks pass, the owner queues the fish, triggers `m_fishAddedEffect`, and replies with `FishResult.v2`. If the owner rejects the fish, the client returns the fish to the player's inventory and retries each frame until a slot is free. If a delivery times out without a reply after 5 seconds, CrossModCompat warns the player instead of auto-refunding so a delivered fish cannot be duplicated. Pending records live in memory and clear if the session ends.

**A fix in OdinShip.** In `RPC_AddFish`, check ownership, processing state, queue size, player range, and ward access, then send an accept or reject RPC back to the caller. On the client, reserve or remove the fish before sending and refund it only on a confirmed rejection so the fish cannot be moved or spent twice during the round trip.

## Decorative Ship Construction reshapes terrain and has non-solid supports

Fix group: `OdinShip.Construction`. Runs on clients and the server.

**What you see.** Placing the Decorative Ship Construction piece on ground that was already raised raises it again by the same amount. Placing that piece inside a [HearthBelow](HearthBelow.md) cave can lower the ground above you and remove the cave roof. You can also walk straight through its six wooden supports and can't target them with the hammer.

**What OdinShip does.** The `ShipConstruction` prefab registered through `PieceManager.BuildPiece` includes a `level` child that holds only a `Transform` and 4 child objects. Each child object carries a `TerrainModifier` component with `m_useTerrainCompiler = false`, `m_playerModifiction = false`, `m_level = true`, and `m_smooth = true`. In Valheim's `Heightmap.ApplyModifiers`, world-location `TerrainModifier` components run on the base heightmap before `TerrainComp.ApplyToHeightmap` reapplies saved player edits. That order doubles existing raises and cuts through cave roofs above. Under `ToHide`, `hull` has a `MeshCollider` and `GameObject` has an inactive `BoxCollider`. The six wooden supports (`wood_pole (1)` through `wood_pole (6)`) have `MeshFilter` components and no `Collider` components at all.

**What CrossModCompat changes.** During startup checks, CrossModCompat finds `ShipConstruction` in `PieceManager.BuildPiece.registeredPieces` and checks its prefab layout. That check confirms the `level` child with its 4 `TerrainModifier` child objects, the `hull` `MeshCollider`, the inactive `GameObject` `BoxCollider`, and the 6 colliderless `wood_pole` supports. CrossModCompat then destroys `level` and adds a `BoxCollider` fitted to each support's `sharedMesh.bounds`. Existing pieces pick up the updated prefab the next time their area loads.

**A fix in OdinShip.** Remove the `level` child and its 4 `TerrainModifier` child objects from the `ShipConstruction` prefab. Add `BoxCollider` components to `wood_pole (1)` through `wood_pole (6)`, and leave the inactive `GameObject` box collider disabled.
