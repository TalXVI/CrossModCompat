using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // The game shows an open box from the items it loaded before you opened it, and it doesn't look again until you
    // close it. Whatever changed right before that, or while you had it open, gets lost with your next click.
    // And when somebody else gets the box while it's open, only the window goes away. Ctrl-click still puts
    // your things into it, and they're gone. MultiUserChest asks the owner to put them in, so leave it that.
    //
    // It's the same for a closed box, only that the game looks once a second there. Mods build and stack out of those.
    internal static class OpenHoldPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("Chests.Window");

        private static readonly AccessTools.FieldRef<InventoryGui, Container> opened = Field<Container>(
            "m_currentContainer"
        );

        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> dragged = Field<Inventory>(
            "m_dragInventory"
        );

        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> split = Field<Inventory>(
            "m_splitInventory"
        );

        private static readonly AccessTools.FieldRef<Container, bool> inUse = AccessTools.FieldRefAccess<
            Container,
            bool
        >(Guard.Field(typeof(Container), "m_inUse", typeof(bool), isStatic: false));

        private static readonly int ignored = "MUC_Ignore".GetStableHashCode();
        private static bool isShared;

        private static readonly Action<InventoryGui, ItemDrop.ItemData?, Inventory?, int> drag =
            AccessTools.MethodDelegate<Action<InventoryGui, ItemDrop.ItemData?, Inventory?, int>>(
                Guard.Method(
                    typeof(InventoryGui),
                    "SetupDragItem",
                    typeof(void),
                    typeof(ItemDrop.ItemData),
                    typeof(Inventory),
                    typeof(int)
                )
            );

        private static readonly Action<InventoryGui> cancelSplit = Call("OnSplitCancel");

        private static readonly Action<InventoryGui, bool> setDropping = AccessTools.MethodDelegate<
            Action<InventoryGui, bool>
        >(Guard.Setter(typeof(InventoryGui), "IsSplitDropping", typeof(bool)));

        internal static void Prepare(Assembly? multiUser)
        {
            if (Group.Installed || Group.OnServer())
                return;

            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimAllRoles);
            isShared = multiUser != null;
            Group.Prefix(
                Guard.Method(typeof(Container), "SetInUse", typeof(void), typeof(bool)),
                LookAgain,
                Priority.First
            );

            if (!isShared)
                Group.Prefix(Guard.Method(typeof(Container), "Load", typeof(bool)), Release);

            Group.Prefix(Guard.Method(typeof(InventoryGui), "OnTakeAll", typeof(void)), Reach);
            Group.Prefix(Guard.Method(typeof(InventoryGui), "OnStackAll", typeof(void)), Reach);
            Group.Prefix(
                Guard.Method(
                    typeof(InventoryGui),
                    "OnSelectedItem",
                    typeof(void),
                    typeof(InventoryGrid),
                    typeof(ItemDrop.ItemData),
                    typeof(Vector2i),
                    typeof(InventoryGrid.Modifier)
                ),
                Click
            );
        }

        internal static void Verify() => Group.Confirm("open chests show what's really in them.");

        private static AccessTools.FieldRef<InventoryGui, T> Field<T>(string name) =>
            AccessTools.FieldRefAccess<InventoryGui, T>(
                Guard.Field(typeof(InventoryGui), name, typeof(T), isStatic: false)
            );

        private static Action<InventoryGui> Call(string name) =>
            AccessTools.MethodDelegate<Action<InventoryGui>>(Guard.Method(typeof(InventoryGui), name, typeof(void)));

        // The game checks once a second, but not any more when it's in use
        private static void LookAgain(Container __instance, bool __0)
        {
            if (Group.Enabled && __0 && !inUse(__instance) && IsYours(__instance))
                ContainerAccess.Load(__instance);
        }

        private static void Release(Container __instance)
        {
            if (Group.Enabled && inUse(__instance) && !IsYours(__instance))
                inUse(__instance) = false;
        }

        private static bool Click(InventoryGui __instance, InventoryGrid __0, InventoryGrid.Modifier __3)
        {
            Container open = opened(__instance);
            return !open
                || (
                    __3 != InventoryGrid.Modifier.Move
                    && __0.GetInventory() != open.GetInventory()
                    && dragged(__instance) != open.GetInventory()
                )
                || Reach(__instance);
        }

        private static bool Reach(InventoryGui __instance)
        {
            Container open = opened(__instance);
            if (!Group.Enabled || !open || !ChestRegistry.View(open))
                return true;

            if (!IsYours(open))
                return IsShared(open);

            // It opens a moment before the game marks it
            if (!inUse(open))
                ContainerAccess.Load(open);

            return true;
        }

        private static bool IsYours(Container chest)
        {
            ZNetView? view = ChestRegistry.View(chest);
            return view != null && view.IsValid() && view.IsOwner();
        }

        // Without an owner there's nobody to ask
        private static bool IsShared(Container chest) =>
            isShared && ChestRegistry.LiveZdo(chest) is { } zdo && zdo.HasOwner() && !zdo.GetBool(ignored);

        // The server has something else in it than what was here
        internal static void Show(ZDO zdo, byte[]? had)
        {
            if (HoldVersion.IsSame(had, HoldVersion.Hold(zdo)))
                return;

            Container? chest = ChestRegistry.Find(zdo.m_uid);
            if (chest == null)
                return;

            bool used = inUse(chest);
            uint revision = ContainerAccess.LastRevision(chest);
            inUse(chest) = false;
            ContainerAccess.Load(chest);
            inUse(chest) = used;

            // The game still has to see that something changed. That's when it closes the lid and removes empty crates
            if (!used)
                ContainerAccess.LastRevision(chest) = revision;

            InventoryGui window = InventoryGui.instance;
            if (!window || opened(window) != chest)
                return;

            // What you were dragging isn't in there any more, even if it looks the same
            Inventory loaded = chest.GetInventory();
            if (split(window) == loaded)
                cancelSplit(window);

            if (dragged(window) != loaded)
                return;

            drag(window, null, null, 1);
            setDropping(window, false);
        }
    }
}
