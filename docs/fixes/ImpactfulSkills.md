# ImpactfulSkills

Covers ImpactfulSkills 0.29.0 with Valheim 1.0.32. The ingredient quality entry also needs AzuCraftyBoxes 1.8.28 (Hexium) and adapts when AAA Crafting 2.1.12 (Hexium) is installed.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Voyager bonuses ignore who is steering and other players on the boat

Fix group: `ImpactfulSkills.Crew`. Runs on clients.

**What you see.** ImpactfulSkills treats other players on your boat as if they had Voyager 0. It also uses the boat owner's Voyager skill for sailing speed, wind angle, and paddling even when another player is steering.

**What ImpactfulSkills does.** `ImpactfulSkills.patches.Voyaging` hooks three boat paths on the client simulating the ship: `VoyagerSpeedPatch.Postfix` on `Ship.GetSailForce`, `VoyagerAnglePatch.Postfix` on `Ship.GetWindAngleFactor`, and `PaddlingIsFasterPatch.PaddleSpeedImprovement` transpiled into `Ship.CustomFixedUpdate`. All three read `Player.m_localPlayer`'s `VoyagingSkill` regardless of who is at the rudder. For the optional crew speed bonus (`EnableFriendsRowSpeedBonus`), `VoyagerSpeedPatch` calls `GetBonusSkillFactor(VoyagingSkill, ...)` on each other `Player` in `Ship.m_players`. Because Valheim never syncs other players' skill levels across clients, remote crew members always report `0`.

**What CrossModCompat changes.** CrossModCompat prefixes and postfixes `Ship.CustomFixedUpdate`. On each boat tick, if the local player is aboard, CrossModCompat writes the player's Voyager skill level and skill factor onto their character ZDO (`CrossModCompat_VoyagerLevel` and `CrossModCompat_VoyagerFactor`) and resolves the current helmsman from `m_shipControlls.GetUser()`. Transpilers on `VoyagerSpeedPatch.Postfix`, `VoyagerAnglePatch.Postfix`, and `PaddlingIsFasterPatch.PaddleSpeedImprovement` redirect those skill reads. Wind angle and paddling keep the normal local read when no helmsman is resolved or when the character is already the helmsman. Otherwise, they read the helmsman's Voyager level from the helmsman's ZDO and return `0` if that synced data isn't present. When a helmsman is resolved, `VoyagerSpeedPatch` swaps the local player and the helmsman so the helmsman supplies the main sailing speed bonus. Everyone else aboard, including the boat owner when still aboard, contributes as crew. Reads for `Player.m_localPlayer` stay local. Remote players read their synced factor passed through `SkillCaps.BonusFactor`, defaulting to `0` if missing.

**A fix in ImpactfulSkills.** Sync each player's Voyager skill level and factor on their character ZDO or through an RPC. Look up the active helmsman with `m_shipControlls.GetUser()`, use the helmsman for the primary sailing, wind-angle, and paddling bonuses, and read crew factors from the synced data.

## Ingredient quality misses nearby AzuCraftyBoxes chests

Fix group: `Quality`. Runs on clients. Needs AzuCraftyBoxes (and adapts for AAA Crafting).

**What you see.** When AzuCraftyBoxes pulls ingredients from nearby chests, ImpactfulSkills checks only your own inventory. As a result, both the crafting menu preview and the finished item can get the wrong quality bonus, and crafting can spend higher-quality ingredients than needed. With AAA Crafting installed, holding Valheim's multi-craft key can also multiply the preview even though AAA Crafting queues one craft at a time.

**What the mods do.** `ImpactfulSkills.IngredientQuality.SelectTier` iterates only `inventory.m_inventory` to pick the lowest quality tier that covers a requirement. Meanwhile, `AzuCraftyBoxes.Util.Functions.MiscFunctions.ProcessRequirements` pulls ingredients from nearby containers after the player's inventory without matching ImpactfulSkills' chosen tier. When AAA Crafting is installed, `FasterCrafting.Transpiler` turns off vanilla multi-craft selection, and `AAACraft.InventoryGui_UpdateRecipe_AAACraft.Postfix` queues crafts one by one through `queueNextCraft` and `m_craftButton.onClick`. Even so, `IngredientQuality.PanelCraftMultiplier` still checks `ZInput.GetButton("AltPlace")` and `"JoyLStick"` and returns `m_multiCraftAmount`.

**What CrossModCompat changes.** CrossModCompat builds a combined snapshot of the player's inventory and every nearby container that AzuCraftyBoxes can pull from, caching the snapshot per frame for UI previews. The snapshot honors `CanItemBePulled`, `Game.m_worldLevel`, and AzuCraftyBoxes' leave-one rule, while skipping drawers that don't expose a real `Inventory`. A `Priority.First` prefix on `InventoryGui.DoCrafting` runs before ImpactfulSkills and builds an `IngredientPlan` using ImpactfulSkills' lowest-covering-tier rule. That prefix skips `m_requireOnlyOneIngredient` recipes and recipes with no quality-capable ingredient (`m_maxQuality > 1`). It cancels the craft before output if requirements aren't covered or if repeated identical requirements need different tiers. During an active planned craft, both `IngredientQuality.SelectTier` overloads return the planned tier. Outside an active plan, the `ItemData` overload falls back to the combined snapshot for UI previews, while the `string` overload lets the original method run. When AAA Crafting is installed, a prefix on `IngredientQuality.PanelCraftMultiplier` returns `1`.

A `Priority.Last` prefix on `Inventory.AddItem(string, ...)` verifies container ownership (`ZNetView.IsOwner()`), reserves and removes the exact planned stacks, and disables ground drop during the call. A matching postfix rolls back the reservation if `AddItem` returns `null`. Otherwise, the postfix commits the reservation and saves the touched containers and the player's inventory. Finalizers on `Inventory.AddItem` and `InventoryGui.DoCrafting` roll back both container stacks and the player's pre-craft inventory if an exception occurs while the reservation is still in `ReservationState.Reserved`. Once the reservation commits before `Save`, those finalizers no longer roll back. A prefix on `MiscFunctions.ProcessRequirements` skips a second consumption when the reservation is already committed. For upgrader stations that consume materials without calling `AddItem`, that prefix reserves, commits, and saves the planned stacks instead.

When `ChestCraft` defers a craft while waiting for chest ownership, it records `QualityPatch.CraftQualities`, which stores the planned tier sequence or an empty sequence if requirements aren't covered. `ChestCraft` cancels the craft if that tier sequence or coverage state changes before ownership arrives. Changes to excess ingredient counts that don't alter the selected tiers or coverage don't cancel the craft.

**A fix in ImpactfulSkills or AzuCraftyBoxes.** Share one container-aware ingredient planner between `IngredientQuality.SelectTier` and container consumption so the preview, bonus calculation, and removed stacks always agree. When AAA Crafting disables vanilla multi-craft, return `1` from `PanelCraftMultiplier`.

## Related fixes on other pages

- **Planter plants keeping unrestricted biome and weather limits with OdinArchitect.** Covered under `Planting.PlanterGrowth` in [OdinArchitect](OdinArchitect.md#planter-plants-keep-unrestricted-biome-and-weather-limits-permanently).
- **Duplicate Forge of Potential upgrade chances with ReforgedPotential.** Covered under `Crafting.ForgeOdds` in [ReforgedPotential](ReforgedPotential.md#duplicate-upgrade-chances-shown-with-impactfulskills).
- **Cart weight clamped back up on paths with UsefulPaths.** Covered under `UsefulPaths.Cart` in [UsefulPaths](UsefulPaths.md#pulling-a-cart-onto-a-path-wipes-out-hauling-weight-reduction).
