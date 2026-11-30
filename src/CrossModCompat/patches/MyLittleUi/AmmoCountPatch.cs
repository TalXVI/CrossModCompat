using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class AmmoCountPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "MyLittleUI.AmmoCount",
            "My Little UI behavior retained"
        );

        private static readonly MethodInfo setCount = AccessTools.DeclaredMethod(
            typeof(AmmoCountPatch),
            nameof(SetCount)
        );

        internal sealed class Members
        {
            internal required MethodInfo SetText { get; init; }
            internal required MethodInfo Number { get; init; }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "MyLittleUI"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.MyLittleUi);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Guard.Build(typeof(TMP_Text).Assembly, ExpectedBuilds.UnityTextMeshPro);

            MethodInfo target = Guard.Method(
                Guard.Type(assembly, "MyLittleUI.AmmoCountIcon+ElementExtraData"),
                "UpdateState",
                typeof(void),
                Guard.Type(assembly, "MyLittleUI.AmmoCountTemplates"),
                typeof(Player)
            );

            Group.State = new Members
            {
                SetText = Guard.Method(typeof(TMP_Text), nameof(TMP_Text.SetText), typeof(void), typeof(string)),
                Number = Guard.Method(typeof(int), nameof(int.ToString), typeof(string)),
            };

            Group.Transpiler(target, Rewrite);
        }

        internal static void Verify()
        {
            Group.Confirm("ammo counts redraw only when the displayed number changes.");
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        )
        {
            return Group.Transpile(
                __originalMethod,
                instructions,
                "the ammo label write no longer matches",
                code => Edit(__originalMethod, code)
            );
        }

        private static bool Edit(MethodBase method, List<CodeInstruction> code)
        {
            MethodInfo setText = Group.State.SetText;
            MethodInfo number = Group.State.Number;
            int[] writes = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(setText)).ToArray();

            if (method.DeclaringType is not { } cell)
                return false;

            FieldInfo? ammo = AccessTools.Field(cell, "m_ammo");
            FieldInfo? bait = AccessTools.Field(cell, "baitAmountText");
            // m_ammo.SetText(count.ToString()), then baitAmountText.SetText(...)
            bool match;
            if (ammo == null || bait == null || writes.Length != 2)
            {
                match = false;
            }
            else
            {
                bool countWrite =
                    code.Count(instruction => instruction.Calls(number)) == 2
                    && Sequence(
                        code,
                        writes[0] - 3,
                        Loads(ammo),
                        CountAddress,
                        Plain(Calls(number)),
                        Plain(Calls(setText))
                    );

                match = countWrite && Sequence(code, writes[1] - 1, Loads(bait), Calls(setText));
            }

            if (!match)
                return false;

            int index = writes[0];
            code[index - 2].opcode = OpCodes.Ldloc_S;
            code[index - 1].operand = setCount;
            code.RemoveAt(index);
            return true;
        }

        // Must be Ldloca_S because we flip it straight to Ldloc_S above
        private static bool CountAddress(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldloca_S
            && instruction.operand is LocalBuilder local
            && local.LocalType == typeof(int);

        // TMP already dirties itself on style/enable/template changes,
        // no point re-parsing the exact same number every frame
        private static void SetCount(TMP_Text label, int count)
        {
            if (!Shows(label.text, count))
            {
                label.SetText(count.ToString());
            }
        }

        private static bool Shows(string? text, int count)
        {
            if (text == null || count < 0)
                return false;

            int i = text.Length;
            do
            {
                if (--i < 0 || text[i] != (char)('0' + count % 10))
                    return false;

                count /= 10;
            } while (count != 0);

            return i == 0;
        }
    }
}
