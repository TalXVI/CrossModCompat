using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class MagicRevampAmmoDisplayPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "MagicRevamp.AmmoDisplay",
            "MyLittleUI behavior retained",
            requires: MagicRevampInventoryPatch.Group
        );

        private static readonly FieldInfo shared = Guard.Field(
            typeof(ItemDrop.ItemData),
            nameof(ItemDrop.ItemData.m_shared),
            typeof(ItemDrop.ItemData.SharedData)
        );

        private static readonly FieldInfo name = Guard.Field(
            typeof(ItemDrop.ItemData.SharedData),
            nameof(ItemDrop.ItemData.SharedData.m_name),
            typeof(string)
        );

        private static readonly MethodInfo count = Guard.Method(
            typeof(Inventory),
            nameof(Inventory.CountItems),
            typeof(int),
            typeof(string),
            typeof(int),
            typeof(bool)
        );

        private static readonly MethodInfo rewrite = AccessTools.DeclaredMethod(
            typeof(MagicRevampAmmoDisplayPatch),
            nameof(Rewrite)
        );

        private static readonly MethodInfo selectedCount = AccessTools.DeclaredMethod(
            typeof(MagicRevampAmmoDisplayPatch),
            nameof(SelectedCount)
        );

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo CurrentAmmo { get; init; }
        }

        internal static void Prepare(Assembly? magic, Assembly? backpacks, Assembly? myLittleUi)
        {
            if (Group.Installed)
                return;

            if (
                Group.Absent(magic, "MagicRevamp")
                || Group.Absent(backpacks, "Backpacks")
                || Group.Absent(myLittleUi, "MyLittleUI")
            )
                return;

            if (Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(backpacks, ExpectedBuilds.Backpacks);
            Guard.Build(myLittleUi, ExpectedBuilds.MyLittleUi);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type cell = Guard.Type(myLittleUi, "MyLittleUI.AmmoCountIcon+ElementExtraData");

            MethodInfo target = Guard.Method(
                cell,
                "UpdateState",
                typeof(void),
                Guard.Type(myLittleUi, "MyLittleUI.AmmoCountTemplates"),
                typeof(Player)
            );

            MethodInfo currentAmmo = Guard.Method(cell, "GetCurrentAmmo", typeof(ItemDrop.ItemData), typeof(Player));
            bool statics = target.IsStatic || currentAmmo.IsStatic || count.IsStatic;
            if (
                statics
                || !Locals(
                    target,
                    13,
                    (0, typeof(Inventory)),
                    (1, typeof(ItemDrop.ItemData)),
                    (2, typeof(int)),
                    (5, typeof(ItemDrop.ItemData)),
                    (7, typeof(int))
                )
            )
                throw new NotSupportedException("MyLittleUI ammo count target shape changed.");

            Group.State = new Members { Target = target, CurrentAmmo = currentAmmo };
            Group.Await();
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            MethodInfo target = Group.State.Target;

            Group.Confirm(
                "spell staff ammo display reads from the spellbook.",
                () =>
                {
                    Group.Transpiler(target, new HarmonyMethod(rewrite) { after = [AmmoCountPatch.Group.Owner] });
                }
            );
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            if (Group.Lost)
                return instructions;

            return Group.Transpile(original, instructions, "the selected ammo count no longer matches", Edit);
        }

        private static bool Edit(List<CodeInstruction> code)
        {
            MethodInfo ammo = Group.State.CurrentAmmo;

            int site = Site(
                code,
                i =>
                    Sequence(
                        code,
                        i - 12,
                        Is(OpCodes.Ldarg_0),
                        Is(OpCodes.Ldarg_2),
                        Calls(ammo),
                        IsStore(1),
                        IsLoad(1),
                        Is(OpCodes.Brfalse),
                        IsLoad(0),
                        IsLoad(1),
                        Loads(shared),
                        Loads(name),
                        Is(OpCodes.Ldc_I4_M1),
                        Is(OpCodes.Ldc_I4_1),
                        CountCall
                    )
            );

            int bait = Unique(
                code,
                i =>
                    Sequence(
                        code,
                        i - 6,
                        IsLoad(0),
                        IsLoad(5),
                        Loads(shared),
                        Loads(name),
                        Is(OpCodes.Ldc_I4_M1),
                        Is(OpCodes.Ldc_I4_1),
                        CountCall
                    )
            );

            if (site < 0 || bait <= site || code.Count(CountCall) != 2)
                return false;

            code[site].opcode = OpCodes.Call;
            code[site].operand = selectedCount;

            code.InsertRange(
                site,
                new[] { new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Ldloc_1) }
            );

            return true;
        }

        private static bool CountCall(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Callvirt && instruction.Calls(count);

        internal static int SelectedCount(
            Inventory inventory,
            string itemName,
            int quality,
            bool matchWorldLevel,
            Player player,
            ItemDrop.ItemData item
        )
        {
            if (
                Group.Enabled
                && item.m_shared.m_ammoType == MagicRevampInventoryPatch.SpellAmmo
                && ReferenceEquals(inventory, player.GetInventory())
            )
            {
                Inventory? book = MagicRevampInventoryPatch.EquippedBook(player);
                if (book != null && book.GetAllItems().Contains(item))
                    return book.CountItems(itemName, quality, matchWorldLevel);
            }

            return inventory.CountItems(itemName, quality, matchWorldLevel);
        }
    }
}
