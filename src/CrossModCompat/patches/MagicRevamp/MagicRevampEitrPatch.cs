using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class MagicRevampEitrPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "MagicRevamp.Eitr",
            requires: MagicRevampInventoryPatch.Group
        );

        private static readonly FieldInfo shared = Guard.Field(
            typeof(ItemDrop.ItemData),
            nameof(ItemDrop.ItemData.m_shared),
            typeof(ItemDrop.ItemData.SharedData)
        );

        private static readonly FieldInfo attack = Guard.Field(
            typeof(ItemDrop.ItemData.SharedData),
            nameof(ItemDrop.ItemData.SharedData.m_attack),
            typeof(Attack)
        );

        private static readonly MethodInfo rewrite = AccessTools.DeclaredMethod(
            typeof(MagicRevampEitrPatch),
            nameof(Rewrite)
        );

        private static readonly MethodInfo resolve = AccessTools.DeclaredMethod(
            typeof(MagicRevampEitrPatch),
            nameof(ResolveCost)
        );

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo MagicRevampTranspiler { get; init; }
            internal required MethodInfo MagicRevampHelper { get; init; }
            internal required Func<Humanoid, ItemDrop.ItemData, ItemDrop.ItemData?> FindAmmo { get; init; }
            internal required Func<Attack, float> MagicRevampCost { get; init; }
        }

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Attack).Assembly, ExpectedBuilds.ValheimClient);
            Type attackPatch = Guard.Type(magic, "MagicRevamp.Patches.AttackPatch");

            MethodInfo target = Guard.Method(
                typeof(Attack),
                "GetAttackEitr",
                typeof(float),
                typeof(Character),
                typeof(ItemDrop.ItemData)
            );

            MethodInfo magicRevampTranspiler = Guard.Method(
                attackPatch,
                "EitrTranspiler",
                typeof(IEnumerable<CodeInstruction>),
                typeof(IEnumerable<CodeInstruction>)
            );

            MethodInfo magicRevampHelper = Guard.Method(attackPatch, "GetAttackEitr", typeof(float), typeof(Attack));

            MethodInfo find = Guard.Method(
                typeof(Attack),
                "FindAmmo",
                typeof(ItemDrop.ItemData),
                typeof(Humanoid),
                typeof(ItemDrop.ItemData)
            );

            bool wrongStaticness =
                !magicRevampTranspiler.IsStatic || !magicRevampHelper.IsStatic || !find.IsStatic || target.IsStatic;

            if (wrongStaticness || !Locals(target, 2, (0, typeof(float)), (1, typeof(float))))
            {
                throw new NotSupportedException("MagicRevamp eitr hook or target signature changed.");
            }

            Group.State = new Members
            {
                Target = target,
                MagicRevampTranspiler = magicRevampTranspiler,
                MagicRevampHelper = magicRevampHelper,
                FindAmmo = AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData, ItemDrop.ItemData?>>(find),
                MagicRevampCost = AccessTools.MethodDelegate<Func<Attack, float>>(magicRevampHelper),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "spell eitr cost uses the selected spell.",
                () =>
                {
                    Members m = Group.State;
                    Guard.Sole(m.Target, m.MagicRevampTranspiler, Mods.MagicRevamp, HarmonyPatchType.Transpiler);
                    Group.Transpiler(m.Target, new HarmonyMethod(rewrite) { after = [Mods.MagicRevamp] });
                }
            );

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            if (Group.Lost)
                return instructions;

            return Group.Transpile(
                original,
                instructions,
                "the MagicRevamp eitr rewrite no longer matches",
                EditRewrite
            );
        }

        private static bool EditRewrite(List<CodeInstruction> code)
        {
            Members m = Group.State;
            int site = Site(code, i => code[i].opcode == OpCodes.Call && code[i].Calls(m.MagicRevampHelper));

            bool matched =
                site >= 0
                && Sequence(
                    code,
                    site - 3,
                    Is(OpCodes.Ldarg_2),
                    Loads(shared),
                    Loads(attack),
                    Calls(m.MagicRevampHelper),
                    IsStore(0)
                );

            if (!matched)
                return false;

            code[site].operand = resolve;

            code.InsertRange(
                site,
                new[] { new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_2) }
            );

            return true;
        }

        private static float ResolveCost(Attack sharedAttack, Character character, ItemDrop.ItemData weapon)
        {
            Members m = Group.State;

            if (!Group.Enabled)
                return m.MagicRevampCost(sharedAttack);

            // Keep MagicRevamp's substring check here (its inventory side checks exact equality?)
            if (character is Player player && weapon.m_shared.m_ammoType.Contains("ammo_spells"))
            {
                ItemDrop.ItemData? ammo = m.FindAmmo(player, weapon);
                if (ammo != null)
                    return ammo.m_shared.m_attack.m_attackEitr;
            }

            return sharedAttack.m_attackEitr;
        }
    }
}
