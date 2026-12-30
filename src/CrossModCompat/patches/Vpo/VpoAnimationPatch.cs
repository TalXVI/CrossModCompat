using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class VpoAnimationPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "VPO.Animation",
            "VPO and Zen.ModLib hooks retained"
        );

        private static readonly MethodInfo order = AccessTools.DeclaredMethod(typeof(VpoAnimationPatch), nameof(Order));

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo VpoPrefix { get; init; }
            internal required MethodInfo ZenPrefix { get; init; }
        }

        internal static void Prepare(Assembly? vpo, Assembly? zen)
        {
            if (
                Group.Installed
                || Group.Absent(vpo, "ValheimPerformanceOptimizations")
                || Group.Absent(zen, "Zen.ModLib")
                || Group.OnServer()
            )
                return;

            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(zen, ExpectedBuilds.ZenModLib);
            Guard.Build(typeof(ZSyncAnimation).Assembly, ExpectedBuilds.ValheimClient);

            Group.State = new Members
            {
                Target = Guard.Method(typeof(ZSyncAnimation), "SetBool", typeof(void), typeof(int), typeof(bool)),
                VpoPrefix = Guard.Method(
                    Guard.Type(vpo, "ValheimPerformanceOptimizations.Patches.AnimatorParameterCachePatch"),
                    "SetBoolPrefix",
                    typeof(bool),
                    typeof(ZSyncAnimation),
                    typeof(int),
                    typeof(bool)
                ),
                ZenPrefix = Guard.Method(
                    Guard.Type(zen, "Zen.FixVanilla.FixExploitAttackAnim"),
                    "ZSyncAnimation_SetBool",
                    typeof(void),
                    typeof(ZSyncAnimation),
                    typeof(int),
                    typeof(bool).MakeByRefType()
                ),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "animation changes reach the VPO cache in order.",
                () =>
                {
                    Members m = Group.State;
                    Guard.Sole(m.Target, m.VpoPrefix, Mods.Vpo, HarmonyPatchType.Prefix);
                    Guard.Sole(m.Target, m.ZenPrefix, Mods.ZenModLib, HarmonyPatchType.Prefix);
                    Group.Prefix(m.Target, new HarmonyMethod(order) { after = [Mods.ZenModLib], before = [Mods.Vpo] });

                    if (!Guard.RunsBefore(m.Target, m.ZenPrefix, m.VpoPrefix))
                    {
                        throw new NotSupportedException(
                            "Harmony did not place Zen's animation change before the VPO cache."
                        );
                    }
                }
            );

        // Completely empty dummy prefix because HarmonyX still has no API to add an
        // ordering edge between two third party mods without owning a patch yourself
        private static void Order() { }
    }
}
