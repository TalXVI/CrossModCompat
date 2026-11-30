using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;
using Object = UnityEngine.Object;

namespace CrossModCompat
{
    internal static class RecipeRowsPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("UI.AAARecipeRows", "AAA behavior retained");

        private static readonly MethodInfo contains = Guard.Method(
            typeof(HashSet<GameObject>),
            nameof(HashSet<GameObject>.Contains),
            typeof(bool),
            typeof(GameObject)
        );

        private static readonly MethodInfo setActive = Guard.Method(
            typeof(GameObject),
            nameof(GameObject.SetActive),
            typeof(void),
            typeof(bool)
        );

        private static readonly MethodInfo discard = AccessTools.DeclaredMethod(
            typeof(RecipeRowsPatch),
            nameof(Discard)
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "AzuAntiArthriticCrafting"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.AaaCrafting);
            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);

            MethodInfo target = Guard.Method(
                Guard.Type(
                    assembly,
                    "AzuAntiArthriticCrafting.Patches.PaginatorPatches+InventoryGuiUpdateRecipeListPatch"
                ),
                "Postfix",
                typeof(void),
                typeof(InventoryGui),
                typeof(List<Recipe>).MakeByRefType()
            );

            Group.Transpiler(target, Rewrite);
        }

        internal static void Verify()
        {
            Group.Confirm("cleaning up discarded AAA Crafting upgrade recipe rows.");
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        )
        {
            return Group.Transpile(
                __originalMethod,
                instructions,
                "the discarded-row branch no longer matches",
                code => Edit(__originalMethod, code)
            );
        }

        private static bool Edit(MethodBase method, List<CodeInstruction> code)
        {
            // Only the upgrade tab's HashSet<GameObject> branch drops live rows without destroying them.
            // Meanwhile the craft tab uses HashSet<Transform> and tracks everything properly.
            // Why were these two tabs written differently??
            int site = Site(
                code,
                i =>
                    Sequence(
                        code,
                        i,
                        IsLoad(10),
                        IsLoad(35),
                        Calls(contains),
                        BranchTrue,
                        IsLoad(35),
                        Is(OpCodes.Ldc_I4_0),
                        Calls(setActive),
                        IsLoad(34)
                    )
                    && BranchesTo(code, i + 3, i + 7)
                    && code.Skip(i).Take(7).All(Plain)
            );

            bool matched =
                site >= 0
                && Locals(method, 47, (10, typeof(HashSet<GameObject>)), (34, typeof(int)), (35, typeof(GameObject)));

            if (!matched)
                return false;

            code[site + 6].opcode = OpCodes.Call;
            code[site + 6].operand = discard;
            return true;
        }

        private static bool BranchTrue(CodeInstruction code) =>
            code.opcode == OpCodes.Brtrue || code.opcode == OpCodes.Brtrue_S;

        private static void Discard(GameObject row, bool active)
        {
            row.SetActive(active);

            if (Group.Enabled)
                Object.Destroy(row);
        }
    }
}
