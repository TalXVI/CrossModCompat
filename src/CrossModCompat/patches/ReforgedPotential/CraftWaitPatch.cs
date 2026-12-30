using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // ReforgedPotential does the ENTIRE forge upgrade in a DoCrafting prefix and doesn't even check __runOriginal
    // So even when ChestCraft cancels the craft to wait for chest ownership, it STILL EATS YOUR ITEM. Great job.
    // Rip its prefix out and wrap it so it actually respects cancellation like a normal mod.
    internal static class CraftWaitPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Crafting.ReforgedPotential");

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo ReforgedCraft { get; init; }
            internal required Func<InventoryGui, Player, bool> Craft { get; init; }
        }

        internal static void Prepare(Assembly? reforged)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(reforged, "ReforgedPotential"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(reforged, ExpectedBuilds.ReforgedPotential);
            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);
            CraftRequest.Resolve();
            Type gui = Guard.Type(reforged, "ReforgedPotential.ReforgedPotential+InventoryGuiPatch");
            MethodInfo target = Guard.Method(typeof(InventoryGui), "DoCrafting", typeof(void), typeof(Player));

            MethodInfo reforgedCraft = Guard.Method(
                gui,
                "DoCraftingPrefix",
                typeof(bool),
                typeof(InventoryGui),
                typeof(Player)
            );

            Group.State = new Members
            {
                Target = target,
                ReforgedCraft = reforgedCraft,
                Craft = AccessTools.MethodDelegate<Func<InventoryGui, Player, bool>>(reforgedCraft),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "Forge of Potential upgrades wait for a deferred craft.",
                () =>
                {
                    Members m = Group.State;
                    Group.Remove(m.Target, m.ReforgedCraft, Mods.ReforgedPotential, HarmonyPatchType.Prefix);
                    // Run last so every other prefix gets first shot at cancelling
                    Group.Prefix(m.Target, Craft, Priority.Last);
                }
            );

        private static bool Craft(InventoryGui __instance, Player __0, bool __runOriginal)
        {
            if (!__runOriginal)
                return false;

            // Its copy of DoCrafting lost the ingredient check, so drop your idol mid-upgrade and the upgrade is free.
            // Drop the gear instead and you get a second, upgraded one.
            // Let the real DoCrafting turn those down.
            return Missing(__instance, __0) || Group.State.Craft(__instance, __0);
        }

        private static bool Missing(InventoryGui gui, Player player)
        {
            if (CraftRequest.From(gui, player) is not { } craft)
                return false;

            if (craft.Upgrade != null && !player.GetInventory().ContainsItem(craft.Upgrade))
                return true;

            return !CraftRequest.Free(player)
                && !player.HaveRequirements(craft.Recipe, false, craft.Quality, craft.Multiplier);
        }
    }
}
