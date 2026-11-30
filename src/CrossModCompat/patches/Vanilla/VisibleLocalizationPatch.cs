using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // ReLocalizeVisible calls GetComponentsInChildren<T>(true) and then IMMEDIATELY skips every inactive label
    // WHAT WAS THE POINT OF PASSING TRUE???
    // Flip it to false....
    // We still have to leave the activeInHierarchy check alone
    // because Unity STILL returns components on an inactive root anyway.
    // Fuck you Unity.
    internal static class VisibleLocalizationPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("UI.VisibleLocalization");

        private static readonly MethodInfo gameObjectGetter = Guard.Getter(
            typeof(Component),
            nameof(Component.gameObject),
            typeof(GameObject)
        );

        private static readonly MethodInfo activeInHierarchyGetter = Guard.Getter(
            typeof(GameObject),
            nameof(GameObject.activeInHierarchy),
            typeof(bool)
        );

        private static readonly MethodInfo childSearch = AccessTools.Method(
            typeof(GameObject),
            nameof(GameObject.GetComponentsInChildren),
            [typeof(bool)]
        );

        private static readonly MethodInfo textSearch = childSearch.MakeGenericMethod(typeof(Text));
        private static readonly MethodInfo tmpSearch = childSearch.MakeGenericMethod(typeof(TMP_Text));

        internal static void Prepare()
        {
            if (Group.Installed)
                return;

            if (Group.OnServer())
                return;

            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Guard.Build(typeof(Localization).Assembly, ExpectedBuilds.GuiUtilsClient);
            Group.Transpiler(
                Guard.Method(
                    typeof(Localization),
                    nameof(Localization.ReLocalizeVisible),
                    typeof(void),
                    typeof(Transform)
                ),
                Rewrite
            );
        }

        internal static void Verify()
        {
            Group.Confirm("skipping inactive UI labels during localization.");
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) =>
            Group.Transpile(
                original,
                instructions,
                "ReLocalizeVisible no longer has both audited visible text searches",
                code =>
                {
                    bool filtersRemain = code.Count(i => i.Calls(activeInHierarchyGetter)) == 2;
                    return filtersRemain && ExcludeInactive(code, textSearch) && ExcludeInactive(code, tmpSearch);
                }
            );

        // Flip dumb GetComponentsInChildren<T>(true) -> (false) in place
        private static bool ExcludeInactive(List<CodeInstruction> code, MethodInfo search)
        {
            int callSite = Unique(code, i => code[i].Calls(search));
            if (
                !Sequence(
                    code,
                    callSite - 3,
                    Is(OpCodes.Ldarg_1),
                    Calls(gameObjectGetter),
                    Is(OpCodes.Ldc_I4_1),
                    Calls(search)
                )
            )
                return false;

            code[callSite - 1].opcode = OpCodes.Ldc_I4_0;
            return true;
        }
    }
}
