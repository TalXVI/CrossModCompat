using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // MUC has whoever owns the chest put your things in, and then tells you that they're in there. On a dedicated
    // server the game only saves the chest after something like that when there's a player, and there isn't one.
    // So the item is gone as soon as the chest loads again.
    //
    // Eating straight out of the chest has the owner take one out of the slot you clicked. If it holds something else
    // by then, or you're full by now, you never get it.
    internal static class LostItemPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("MultiUserChest.LostItems");

        internal sealed class Members
        {
            internal required Action<Inventory, bool, bool> Changed { get; init; }
            internal required AccessTools.FieldRef<object, ItemDrop.ItemData?> Eaten { get; init; }
            internal required Action<ItemDrop.ItemData, int> Drop { get; init; }
        }

        internal static void Prepare(Assembly? multiUser)
        {
            if (Group.Installed || Group.Absent(multiUser, "MultiUserChest"))
                return;

            Guard.Build(multiUser, ExpectedBuilds.MultiUserChest);
            Guard.Build(typeof(Inventory).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type handler = Guard.Type(multiUser, "MultiUserChest.InventoryHandler");
            Type response = Guard.Type(multiUser, "MultiUserChest.RequestConsumeResponse");

            Group.State = new Members
            {
                Changed = AccessTools.MethodDelegate<Action<Inventory, bool, bool>>(
                    Guard.Method(typeof(Inventory), "Changed", typeof(void), typeof(bool), typeof(bool))
                ),
                Eaten = AccessTools.FieldRefAccess<object, ItemDrop.ItemData?>(
                    Guard.Field(response, "item", typeof(ItemDrop.ItemData), isStatic: false)
                ),
                Drop = AccessTools.MethodDelegate<Action<ItemDrop.ItemData, int>>(
                    Guard.Method(handler, "DropItem", typeof(void), typeof(ItemDrop.ItemData), typeof(int))
                ),
            };

            Group.Postfix(
                Guard.Method(
                    Guard.Type(multiUser, "MultiUserChest.InventoryHelper"),
                    "AddItemToInventory",
                    typeof(bool),
                    typeof(Inventory),
                    typeof(ItemDrop.ItemData),
                    typeof(int),
                    typeof(Vector2i)
                ),
                Save
            );
            Group.Prefix(
                Guard.Method(handler, "RPC_RequestItemConsumeResponse", typeof(void), response),
                KeepWhatYouCantEat
            );
        }

        internal static void Verify() => Group.Confirm("nothing gets lost in a chest that somebody else has open.");

        private static void Save(Inventory __0, bool __result)
        {
            if (__result && !Player.m_localPlayerExists && Group.Active(out Members? m))
                m.Changed(__0, false, false);
        }

        private static void KeepWhatYouCantEat(object __0)
        {
            Player player = Player.m_localPlayer;
            if (!player || !Group.Active(out Members? m))
                return;

            ItemDrop.ItemData? item = m.Eaten(__0);
            if (item != null && !player.CanConsumeItem(item) && !player.GetInventory().AddItem(item))
                m.Drop(item, item.m_stack);
        }
    }
}
