using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class MagicRevampInventoryPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("MagicRevamp.Inventory");
        internal const string SpellAmmo = "$ammo_spells";
        internal const string ScrollPrefix = "$bmr_scroll_";

        internal sealed class Members
        {
            internal required MethodInfo Contains { get; init; }
            internal required MethodInfo Ammo { get; init; }
            internal required MethodInfo Remove { get; init; }
            internal required MethodInfo MagicRevampContains { get; init; }
            internal required MethodInfo MagicRevampAmmo { get; init; }
            internal required MethodInfo MagicRevampRemove { get; init; }
            internal required Func<Player, Inventory> SpellBook { get; init; }
        }

        internal static Inventory? EquippedBook(Player player) =>
            Group.Active(out Members? m) && player && player == Player.m_localPlayer ? m.SpellBook(player) : null;

        internal static void Prepare(Assembly? magic, Assembly? backpacks)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.Absent(backpacks, "Backpacks"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(backpacks, ExpectedBuilds.Backpacks);
            Guard.Build(typeof(Inventory).Assembly, ExpectedBuilds.ValheimClient);
            Type patch = Guard.Type(magic, "MagicRevamp.Patches.InventoryPatch");
            Type cycle = Guard.Type(magic, "MagicRevamp.Functions.CycleSpells");
            Type item = typeof(ItemDrop.ItemData);
            Type result = typeof(bool).MakeByRefType();

            MethodInfo magicRevampContains = Guard.Method(
                patch,
                "ContainsItem_Postfix",
                typeof(void),
                typeof(Inventory),
                item,
                result
            );

            MethodInfo magicRevampAmmo = Guard.Method(
                patch,
                "GetAmmoItem_Postfix",
                typeof(void),
                typeof(Inventory),
                item.MakeByRefType(),
                typeof(string),
                typeof(string)
            );

            MethodInfo magicRevampRemove = Guard.Method(
                patch,
                "RemoveItem_Postfix",
                typeof(void),
                typeof(Inventory),
                item,
                typeof(int),
                result
            );

            MethodInfo book = Guard.Method(cycle, "SpellBookContainer", typeof(Inventory), typeof(Player));

            Group.State = new Members
            {
                Contains = Guard.Method(typeof(Inventory), "ContainsItem", typeof(bool), item),
                Ammo = Guard.Method(typeof(Inventory), "GetAmmoItem", item, typeof(string), typeof(string)),
                Remove = Guard.Method(typeof(Inventory), "RemoveItem", typeof(bool), item, typeof(int)),
                MagicRevampContains = magicRevampContains,
                MagicRevampAmmo = magicRevampAmmo,
                MagicRevampRemove = magicRevampRemove,
                SpellBook = AccessTools.MethodDelegate<Func<Player, Inventory>>(book),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "spellbook queries and removals use the local player's inventory.",
                () =>
                {
                    Members m = Group.State;
                    Guard.Sole(m.Contains, m.MagicRevampContains, Mods.MagicRevamp, HarmonyPatchType.Postfix);
                    Guard.Sole(m.Ammo, m.MagicRevampAmmo, Mods.MagicRevamp, HarmonyPatchType.Postfix);
                    Guard.Sole(m.Remove, m.MagicRevampRemove, Mods.MagicRevamp, HarmonyPatchType.Postfix);
                    Group.Prefix(m.MagicRevampContains, ScopeContains);
                    Group.Prefix(m.MagicRevampAmmo, ScopeAmmo);
                    Group.Prefix(m.MagicRevampRemove, RemoveFromBook);
                }
            );

        private static bool PlayerInventory(Inventory inventory, out Player player)
        {
            player = Player.m_localPlayer;
            return player && ReferenceEquals(inventory, player.GetInventory());
        }

        internal static bool SpellWeapon(Player player) => player.GetCurrentWeapon()?.m_shared?.m_ammoType == SpellAmmo;

        private static bool SpellItem(ItemDrop.ItemData item) => item?.m_shared?.m_ammoType == SpellAmmo;

        private static bool ScopeContains(Inventory __0, ItemDrop.ItemData __1)
        {
            if (!Group.Enabled)
                return true;

            return PlayerInventory(__0, out Player player) && SpellItem(__1) && SpellWeapon(player);
        }

        private static bool ScopeAmmo(Inventory __0, string __2)
        {
            if (!Group.Enabled)
                return true;

            return __2 == SpellAmmo && PlayerInventory(__0, out Player player) && SpellWeapon(player);
        }

        private static bool RemoveFromBook(Inventory __0, ItemDrop.ItemData __1, int __2, ref bool __3)
        {
            if (!Group.Active(out Members? m))
                return true;

            if (!__3 && __2 > 0 && PlayerInventory(__0, out Player player) && SpellItem(__1) && SpellWeapon(player))
            {
                Inventory? book = m.SpellBook(player);
                if (book != null && book.GetAllItems().Contains(__1))
                    __3 = book.RemoveItem(__1, __2);
            }

            return false;
        }
    }
}
