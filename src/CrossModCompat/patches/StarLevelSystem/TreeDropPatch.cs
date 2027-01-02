using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // StarLevelSystem rips out the whole drop loop, and ImpactfulSkills' extra wood goes with it
    internal static class TreeDropPatch
    {
        internal static readonly PatchGroup<Action<TreeBase, HitData>> Group = new PatchGroup<
            Action<TreeBase, HitData>
        >("StarLevelSystem.Woodcutting", applied: "felling a tree gives you the extra drops from ImpactfulSkills.");

        private static readonly MethodInfo extra = AccessTools.DeclaredMethod(typeof(TreeDropPatch), nameof(Extra));
        private static MethodInfo? drops;

        internal static void Prepare(Assembly? stars, Assembly? impact)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(stars, "StarLevelSystem") || Group.Absent(impact, "ImpactfulSkills"))
                return;

            Guard.Build(stars, ExpectedBuilds.StarLevelSystem);
            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(typeof(TreeBase).Assembly, ExpectedBuilds.ValheimAllRoles);

            drops = Guard.Method(
                Guard.Type(stars, "StarLevelSystem.modules.Loot.LootPatches+DropItemsTreeBasePerformancePatch"),
                "TreebaseDropDestroyedItems",
                typeof(void),
                typeof(TreeBase)
            );

            Group.State = AccessTools.MethodDelegate<Action<TreeBase, HitData>>(
                Guard.Method(
                    Guard.Type(impact, "ImpactfulSkills.patches.Woodcutting"),
                    "IncreaseTreeDrops",
                    typeof(void),
                    typeof(TreeBase),
                    typeof(HitData)
                )
            );

            Group.Transpiler(
                Guard.Method(typeof(TreeBase), "RPC_Damage", typeof(void), typeof(long), typeof(HitData)),
                new HarmonyMethod(typeof(TreeDropPatch), nameof(Rewrite)) { priority = Priority.Last }
            );
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the tree drop loop changed",
                code =>
                {
                    int drop = Site(code, i => code[i].Calls(drops));

                    if (drop < 0 || code.Exists(step => step.Calls(Group.State.Method)))
                        return false;

                    code.InsertRange(
                        drop + 1,
                        [
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldarg_2),
                            new CodeInstruction(OpCodes.Call, extra),
                        ]
                    );

                    return true;
                }
            );

        private static void Extra(TreeBase tree, HitData hit)
        {
            if (Group.Active(out Action<TreeBase, HitData>? bonus))
                bonus(tree, hit);
        }
    }
}
