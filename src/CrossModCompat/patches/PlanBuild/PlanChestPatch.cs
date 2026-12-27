using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // PlanBuild takes the materials for a plan out of the chests AzuCraftyBoxes finds, but never saves them. The game
    // only does that by itself for a chest that's yours, so any other chest gets everything back and the plan was free.
    internal static class PlanChestPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("PlanBuild.Chests");

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, object> Chest { get; init; }
            internal required Action<object?> Save { get; init; }
        }

        internal static void Prepare(Assembly? plans, Assembly? crafty)
        {
            if (Group.Installed || Group.OnServer())
                return;

            if (Group.Absent(plans, "PlanBuild") || Group.Absent(crafty, "AzuCraftyBoxes"))
                return;

            Guard.Build(plans, ExpectedBuilds.PlanBuild);
            Guard.Build(crafty, ExpectedBuilds.CraftyBoxes);
            Type container = Guard.Type(crafty, "AzuCraftyBoxes.IContainers.IContainer");
            Type inventory = Guard.Type(plans, "PlanBuild.ModCompat.PatcherAzuCraftyBoxes+AzuCraftyBoxesInventory");

            Group.State = new Members
            {
                Chest = AccessTools.FieldRefAccess<object, object>(
                    Guard.Field(inventory, "container", container, isStatic: false)
                ),
                Save = ModAccess.Call<Action<object?>>(Guard.Method(container, "Save", typeof(void))),
            };

            Group.Postfix(Guard.Method(inventory, "RemoveItem", typeof(void), typeof(string), typeof(int)), Save);
        }

        internal static void Verify() => Group.Confirm("plans use up materials from chests that aren't yours.");

        private static void Save(object __instance)
        {
            if (Group.Active(out Members? m))
                m.Save(m.Chest(__instance));
        }
    }
}
