# AAA Crafting

Covers AAA Crafting 2.1.13 (Hexium) with Valheim 1.0.32.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Forge of Potential ignores AAA Crafting's crafting speed

Fix group: `Crafting.ForgeOfPotential`. Runs on clients. Controlled by `[Crafting]` `Forge of Potential speed` in `BepInEx/config/CrossModCompat.cfg` (default `true`, server-controlled by default through ConditionalConfigSync, takes effect immediately).

**What you see.** Even with AAA Crafting's `Override Crafting Speed` turned on, the Forge of Potential still uses its own upgrade time instead of `Crafting Speed`.

**What AAA Crafting does.** `AzuAntiArthriticCrafting.Patches.FasterCrafting.Prefix` hooks `InventoryGui.UpdateRecipe` and sets `__instance.m_craftDuration` to `AzuAntiArthriticCraftingPlugin.CraftingDuration.Value` when `OverrideCraftingDuration` is on. In Valheim's `InventoryGui.UpdateRecipe`, normal stations read `m_multiCraftDuration` when `m_multiCrafting` is true and read `m_craftDuration` otherwise. Upgrader stations (`m_upgrader == true`, the Forge of Potential) instead compute `m_upgraderDuration` plus target quality times `m_upgraderDurationPerLevel` and never read `m_craftDuration`.

**What CrossModCompat changes.** CrossModCompat transpiles `InventoryGui.UpdateRecipe` to replace the addition of `m_upgraderDuration` and target quality times `m_upgraderDurationPerLevel` with a helper. When CrossModCompat's `Forge of Potential speed` is `true` and AAA Crafting's `Override Crafting Speed` is on, the helper returns `CraftingDuration.Value` instead of the upgrader sum. Valheim's crafting-skill duration reduction right after that line still applies to the returned time.

**A fix in AAA Crafting.** When `OverrideCraftingDuration` is on, replace the computed upgrader duration in `InventoryGui.UpdateRecipe` with `CraftingDuration.Value`. Alternatively, set `m_upgraderDuration` to `CraftingDuration.Value` and `m_upgraderDurationPerLevel` to `0f` so level scaling stops adding time, and restore both fields when the override is off.

## Upgrade tab accumulates hidden recipe rows and slows down

Fix group: `UI.AAARecipeRows`. Runs on clients.

**What you see.** After playing for a while, opening or refreshing the Upgrade tab slows down because thousands of old hidden recipe rows pile up in the menu.

**What AAA Crafting does.** `AzuAntiArthriticCrafting.Patches.PaginatorPatches+InventoryGuiUpdateRecipeListPatch.Postfix` handles the Craft and Upgrade tabs separately. On the Upgrade tab, the postfix puts the current page's `InterfaceElement` objects into a `HashSet<GameObject>` and loops over every child of `m_recipeListRoot`. For any child not on the current page, it calls `gameObject.SetActive(false)` without destroying that child. Every Upgrade tab refresh creates new rows and leaves the old inactive rows attached to `m_recipeListRoot`.

**What CrossModCompat changes.** CrossModCompat transpiles that Upgrade-tab loop in `InventoryGuiUpdateRecipeListPatch.Postfix` so `gameObject.SetActive(false)` calls a helper that disables the row and then calls `UnityEngine.Object.Destroy(row)`. Selected-recipe tracking, pagination, filters, and favorites keep working the same way.

**A fix in AAA Crafting.** In `InventoryGuiUpdateRecipeListPatch.Postfix`, destroy discarded Upgrade-tab row GameObjects instead of calling `SetActive(false)` alone, or pool and reuse the existing rows.

## Related fixes on other pages

- **Single-craft ingredient quality preview with ImpactfulSkills and AzuCraftyBoxes.** Covered under `Quality` in [ImpactfulSkills](ImpactfulSkills.md#ingredient-quality-misses-nearby-azucraftyboxes-chests).
