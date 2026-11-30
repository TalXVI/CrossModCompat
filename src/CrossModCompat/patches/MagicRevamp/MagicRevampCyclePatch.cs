using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using static CrossModCompat.ILMatch;
using ItemData = ItemDrop.ItemData;

namespace CrossModCompat
{
    internal static class MagicRevampCyclePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("MagicRevamp.Cycle");

        internal sealed class Members
        {
            internal required MethodInfo CountSpellStacksMethod { get; init; }
            internal required MethodInfo EquipNextSpellMethod { get; init; }
            internal required Func<int> CountSpellStacks { get; init; }
            internal required Func<ItemData> EquipNextSpell { get; init; }
            internal required Func<Player, Inventory> SpellBook { get; init; }
        }

        private static readonly MethodInfo cycleCountMethod = Hook(nameof(CycleCount));
        private static readonly MethodInfo cycleNextMethod = Hook(nameof(CycleNext));

        internal static void Prepare(Assembly? magic, Assembly? backpacks)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp"))
                return;

            if (Group.OnServer() || Group.Absent(backpacks, "Backpacks"))
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(backpacks, ExpectedBuilds.Backpacks);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type type = Guard.Type(magic, "MagicRevamp.Functions.CycleSpells");
            MethodInfo cycleMethod = Guard.Method(type, "CycleSpell", typeof(void));

            MethodInfo namesMethod = Guard.Method(
                type,
                "GetSpellHudNames",
                typeof(ValueTuple<int, string, int, string, int, string>),
                typeof(Player)
            );

            MethodInfo countSpellStacks = Guard.Method(type, "CountSpellStacks", typeof(int));
            MethodInfo equipNextSpell = Guard.Method(type, "EquipNextSpell", typeof(ItemData));

            Group.State = new Members
            {
                CountSpellStacksMethod = countSpellStacks,
                EquipNextSpellMethod = equipNextSpell,
                CountSpellStacks = AccessTools.MethodDelegate<Func<int>>(countSpellStacks),
                EquipNextSpell = AccessTools.MethodDelegate<Func<ItemData>>(equipNextSpell),
                SpellBook = AccessTools.MethodDelegate<Func<Player, Inventory>>(
                    Guard.Method(type, "SpellBookContainer", typeof(Inventory), typeof(Player))
                ),
            };

            Group.Transpiler(cycleMethod, RewriteCycle);
            Group.Prefix(namesMethod, Names);
        }

        internal static void Verify() => Group.Confirm("spell cycling skips hotbar scrolls and matches preview order.");

        private static MethodInfo Hook(string name) => AccessTools.DeclaredMethod(typeof(MagicRevampCyclePatch), name);

        private static IEnumerable<CodeInstruction> RewriteCycle(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) => Group.Transpile(original, instructions, "MagicRevamp cycle call sites changed", EditCycle);

        private static bool EditCycle(List<CodeInstruction> code)
        {
            Members m = Group.State;
            int countSite = Unique(code, index => code[index].Calls(m.CountSpellStacksMethod));
            int nextSite = Unique(code, index => code[index].Calls(m.EquipNextSpellMethod));
            if (countSite < 0 || nextSite < 0)
                return false;

            code[countSite].operand = cycleCountMethod;
            code[nextSite].operand = cycleNextMethod;
            return true;
        }

        private static int CycleCount()
        {
            Members m = Group.State;

            if (!Group.Enabled)
                return m.CountSpellStacks();

            Player player = Player.m_localPlayer;
            if (player.GetCurrentWeapon().m_shared.m_ammoType != MagicRevampInventoryPatch.SpellAmmo)
                return m.CountSpellStacks();

            Selection selection = Select(player, m);
            ItemData? current = selection.Current(player.GetAmmoItem());
            // Cursed hack, but MagicRevamp only runs its equip logic in the default switch case (count >= 2)
            // Fake 2 when our single spell isn't equipped yet. If it works, it isn't stupid.
            return selection.Items.Count == 1 && current?.m_shared.m_name != selection.Items[0].m_shared.m_name
                ? 2
                : selection.Items.Count;
        }

        private static ItemData CycleNext()
        {
            Members m = Group.State;

            if (!Group.Enabled)
                return m.EquipNextSpell();

            Player player = Player.m_localPlayer;
            if (player.GetCurrentWeapon().m_shared.m_ammoType != MagicRevampInventoryPatch.SpellAmmo)
                return m.EquipNextSpell();

            Selection selection = Select(player, m);
            return selection.Next(selection.Current(player.GetAmmoItem()));
        }

        private static bool Names(Player __0, ref (int, string, int, string, int, string) __result)
        {
            if (
                !Group.Active(out Members? m)
                || __0.GetCurrentWeapon().m_shared.m_ammoType != MagicRevampInventoryPatch.SpellAmmo
            )
                return true;

            Selection selection = Select(__0, m);
            ItemData? current = selection.Current(__0.GetAmmoItem());
            ItemData? next = selection.Items.Count == 0 ? null : selection.Next(current);
            ItemData? previous = selection.Items.Count == 0 ? null : selection.Previous(current);
            __result = (
                current?.m_stack ?? 0,
                current?.m_shared.m_name ?? "",
                next?.m_stack ?? 0,
                next?.m_shared.m_name ?? "",
                previous?.m_stack ?? 0,
                previous?.m_shared.m_name ?? ""
            );
            return false;
        }

        private static Selection Select(Player player, Members m)
        {
            Inventory? book = m.SpellBook(player);
            Inventory playerInventory = player.GetInventory();
            Inventory source = book ?? playerInventory;
            var names = new HashSet<string>();
            var items = new List<ItemData>();
            foreach (ItemData item in source.GetAllItems())
            {
                bool hotbarRow = book == null && item.m_gridPos.y == 0 && item.m_gridPos.x >= 0 && item.m_gridPos.x < 8;
                if (!IsSpell(item) || hotbarRow || !names.Add(item.m_shared.m_name))
                    continue;

                items.Add(item);
            }

            items.Sort((a, b) => Position(source, a).CompareTo(Position(source, b)));
            return new Selection(source, playerInventory, items);
        }

        private static int Position(Inventory source, ItemData item) =>
            item.m_gridPos.y * source.GetWidth() + item.m_gridPos.x;

        private static bool IsSpell(ItemData item) =>
            item.m_shared.m_itemType == ItemData.ItemType.Ammo
            && item.m_shared.m_ammoType == MagicRevampInventoryPatch.SpellAmmo
            && item.m_shared.m_name.StartsWith(MagicRevampInventoryPatch.ScrollPrefix);

        private sealed class Selection
        {
            private readonly Inventory source;
            private readonly Inventory playerInventory;
            internal readonly List<ItemData> Items;

            internal Selection(Inventory source, Inventory playerInventory, List<ItemData> items)
            {
                this.source = source;
                this.playerInventory = playerInventory;
                Items = items;
            }

            internal ItemData? Current(ItemData? current) =>
                current != null
                && IsSpell(current)
                && (source.GetAllItems().Contains(current) || playerInventory.GetAllItems().Contains(current))
                    ? current
                    : null;

            internal ItemData Next(ItemData? current)
            {
                int position =
                    current != null && source.GetAllItems().Contains(current) ? Position(source, current) : -1;

                return Items.Find(item => Position(source, item) > position) ?? Items[0];
            }

            internal ItemData Previous(ItemData? current)
            {
                int position =
                    current != null && source.GetAllItems().Contains(current) ? Position(source, current) : -1;

                return Items.LastOrDefault(item => Position(source, item) < position) ?? Items[Items.Count - 1];
            }
        }
    }
}
