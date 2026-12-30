# ReforgedPotential

Covers ReforgedPotential 2.0.13 with Valheim 1.0.32. The Forge of Potential chances entry also needs ImpactfulSkills 0.30.0.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Upgrades ignore cancelled crafts and missing items or ingredients

Fix group: `Crafting.ReforgedPotential`. Runs on clients.

**What you see.** Upgrading an item at the Forge of Potential removes the item and runs the upgrade even if another mod cancelled the craft or is still waiting for chest ownership. Dropping your idol while the upgrade bar is running gives you a free attempt. Dropping the item instead lets you keep the dropped item and still receive the upgrade result.

**What ReforgedPotential does.** `ReforgedPotential.ReforgedPotential+InventoryGuiPatch.DoCraftingPrefix` replaces vanilla `InventoryGui.DoCrafting` for upgrader stations (`m_upgrader == true`) inside a Harmony prefix that returns `false`. `DoCraftingPrefix` doesn't check Harmony's `__runOriginal`, so it still removes `m_craftUpgradeItem` and runs the upgrade even when an earlier prefix cancelled `DoCrafting`. Its copy of `DoCrafting` also omits `player.HaveRequirements(...)` and computes `ContainsItem(m_craftUpgradeItem)` without checking the result. The only guard it checks before removing the item and rolling the outcome is `m_craftUpgradeItem != null || inventory.CanAddItem(...)`. Whenever `m_craftUpgradeItem` is non-null, that expression short-circuits to true and bypasses `CanAddItem` on the upgrade path too.

**What CrossModCompat changes.** CrossModCompat removes `DoCraftingPrefix` from `InventoryGui.DoCrafting` and installs a `Priority.Last` wrapper prefix instead. If `__runOriginal` is already `false`, the wrapper returns `false` immediately. Otherwise, the wrapper checks that `m_craftUpgradeItem` is still in the player's inventory and, when no-cost mode is off, that `player.HaveRequirements` still passes. If either check fails, the wrapper returns `true` so vanilla `DoCrafting` cancels cleanly. If both checks pass, the wrapper calls `DoCraftingPrefix`.

**A fix in ReforgedPotential.** Run `DoCraftingPrefix` at `Priority.Last`, accept `bool __runOriginal`, and return `false` immediately when `!__runOriginal`. Before removing `m_craftUpgradeItem`, check both `ContainsItem(m_craftUpgradeItem)` and `player.HaveRequirements`, matching vanilla `InventoryGui.DoCrafting`.

## Duplicate upgrade chances shown with ImpactfulSkills

Fix group: `Crafting.ForgeOdds`. Runs on clients. Needs ImpactfulSkills.

**What you see.** At the Forge of Potential, both ReforgedPotential and ImpactfulSkills print their own upgrade chances in the description, leaving two conflicting sets of odds. The description can also show a downgrade chance even when the item can't lose a level.

**What the two mods do.** During `InventoryGui.DoCrafting`, when ImpactfulSkills' `ForgingRefinement.RefinementEnabled` is true (both `EnableForging` and `EnableRefinementBonus` are on), `ForgingRefinement+RefinementChancePatch.Prefix` runs before ReforgedPotential. That prefix temporarily overwrites `ReforgedPotential.UpgradeChance` and `BreakChance` through `ImpactfulSkills.compatibility.ReforgedPotential.OverrideChances`, and its finalizer restores them afterward. When ReforgedPotential's `UseCustomChances` field (`Use Custom Chances`) is on, `DoCraftingPrefix` reads `UpgradeHelper.GetUpgradeChance` and `GetBreakChance` instead of those two config entries. Even then, ImpactfulSkills' break-refund bonus still modifies the idol's `m_breakReturnIngreientsAmount` when `RefinementEnabled` is true.

During `InventoryGui.UpdateRecipe`, however, both `ReforgedPotential+InventoryGuiPatch.UpdateRecipePostfix` and `ForgingRefinement+RefinementChanceDisplayPatch.Postfix` prepend their own chance lines to `m_recipeDecription.text` whenever `EnableForging` is on. With `EnableRefinementBonus` off, `ForgingRefinement.TryGetChances` reads ReforgedPotential's configured chances instead of Forging odds. ReforgedPotential prints its un-overridden config odds even when ImpactfulSkills is already showing odds. ImpactfulSkills still prints its odds line when `UseCustomChances` overrides those odds, and it always includes a downgrade percentage. That downgrade percentage appears even when the `ConsumeIdolsOnlyOnFailure` field (`Consume Idols Only On Failure`) is on or `item.m_quality == 1`, though neither case can lose a level in `DoCraftingPrefix`.

**What CrossModCompat changes.** CrossModCompat transpiles both `UpdateRecipe` postfixes. In ReforgedPotential's postfix, CrossModCompat omits ReforgedPotential's `Upgrade Chance` and `Break Chance` header when ImpactfulSkills' `EnableForging` is on, `UseCustomChances` is off, and `ForgingRefinement.FindUpgraderResource` finds an idol on the recipe. CrossModCompat checks `EnableForging` rather than `RefinementEnabled` because ImpactfulSkills' display postfix still prints the odds line whenever `EnableForging` is on. That edit also drops any leftover blank separator line when all refund notes are off, while keeping ReforgedPotential's no-level-loss and idol-refund notes. In ImpactfulSkills' postfix, when `UseCustomChances` is on, CrossModCompat strips ImpactfulSkills' odds line while keeping its material-refund line. When `UseCustomChances` is off and either `ConsumeIdolsOnlyOnFailure` is on or `item.m_quality == 1`, CrossModCompat formats the line with only `Upgrade Chance` and `Break Chance` and no downgrade chance.

**A fix in ReforgedPotential or ImpactfulSkills.** In ImpactfulSkills' `RefinementChanceDisplayPatch.Postfix`, check ReforgedPotential's `UseCustomChances`, `ConsumeIdolsOnlyOnFailure`, and `item.m_quality == 1`. In ReforgedPotential's `UpdateRecipePostfix`, skip the chance header when ImpactfulSkills is displaying odds.
