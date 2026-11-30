using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace CrossModCompat
{
    // What the crafting panel is about to make, read once so Quality and ChestCraft agree on it
    internal sealed class CraftRequest
    {
        private static readonly AccessTools.FieldRef<InventoryGui, Recipe?> craftRecipe = AccessTools.FieldRefAccess<
            InventoryGui,
            Recipe?
        >(Guard.Field(typeof(InventoryGui), "m_craftRecipe", typeof(Recipe), isStatic: false));

        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData?> upgradeItem =
            AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData?>(
                Guard.Field(typeof(InventoryGui), "m_craftUpgradeItem", typeof(ItemDrop.ItemData), isStatic: false)
            );

        private static readonly AccessTools.FieldRef<InventoryGui, bool> multiCrafting = AccessTools.FieldRefAccess<
            InventoryGui,
            bool
        >(Guard.Field(typeof(InventoryGui), "m_multiCrafting", typeof(bool), isStatic: false));

        // Force the static ctor during install so renamed craft fields fail the group instead of the first craft
        internal static void Resolve() => RuntimeHelpers.RunClassConstructor(typeof(CraftRequest).TypeHandle);

        internal readonly Recipe Recipe;
        internal readonly ItemDrop.ItemData? Upgrade;
        internal readonly int Multiplier;
        internal readonly CraftingStation? Station;

        private CraftRequest(Recipe recipe, InventoryGui gui, Player player)
        {
            Recipe = recipe;
            Upgrade = upgradeItem(gui);
            Multiplier = MultiplierOf(gui);
            Station = player.GetCurrentCraftingStation();
        }

        internal static CraftRequest? From(InventoryGui gui, Player player)
        {
            Recipe? recipe = craftRecipe(gui);
            return recipe != null ? new CraftRequest(recipe, gui, player) : null;
        }

        internal static bool Free(Player player) =>
            player.NoCostCheat() || ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoCraftCost);

        private static int MultiplierOf(InventoryGui gui) => multiCrafting(gui) ? gui.m_multiCraftAmount : 1;

        internal int Quality => Upgrade == null ? 1 : Upgrade.m_quality + 1;

        internal int Amount(Piece.Requirement requirement) => checked(requirement.GetAmount(Quality) * Multiplier);

        // Upgrades at the forge only use the upgrader resources and vice versa
        internal List<Piece.Requirement> Requirements()
        {
            bool upgrader = Station != null && Station.m_upgrader;
            return Recipe
                .m_resources.Where(r =>
                    r != null
                    && r.m_resItem != null
                    && r.m_resItem.m_itemData?.m_shared != null
                    && r.m_upgraderResource == upgrader
                )
                .ToList();
        }

        // ReferenceEquals on purpose, Unity's == says a destroyed recipe is null
        internal bool Matches(InventoryGui gui, Player player) =>
            ReferenceEquals(craftRecipe(gui), Recipe)
            && ReferenceEquals(upgradeItem(gui), Upgrade)
            && MultiplierOf(gui) == Multiplier
            && player.GetCurrentCraftingStation() == Station;
    }
}
