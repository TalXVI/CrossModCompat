using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // The game doesn't look at a box again while it's open. Whatever changed right before that or since gets lost with
    // your next click. And when somebody else gets the box, only the window goes away. Ctrl-click still puts your
    // things into it, and they're gone
    internal static class OpenHoldPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("Chests.Window");

        private static readonly AccessTools.FieldRef<InventoryGui, Container> opened = Field<Container>(
            "m_currentContainer"
        );

        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> dragged = Field<Inventory>(
            "m_dragInventory"
        );

        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> draggedItem =
            Field<ItemDrop.ItemData>("m_dragItem");

        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> split = Field<Inventory>(
            "m_splitInventory"
        );

        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> splitItem =
            Field<ItemDrop.ItemData>("m_splitItem");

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

        private static readonly Action<InventoryGui> cancelSplit = AccessTools.MethodDelegate<Action<InventoryGui>>(
            Guard.Method(typeof(InventoryGui), "OnSplitCancel", typeof(void))
        );

        // Own handle instead of ContainerAccess, so a renamed one fails this group on install
        private static readonly AccessTools.FieldRef<Container, bool> inUse = AccessTools.FieldRefAccess<
            Container,
            bool
        >(Guard.Field(typeof(Container), "m_inUse", typeof(bool), isStatic: false));

        private static readonly int ignored = "MUC_Ignore".GetStableHashCode();
        private static bool isShared;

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

            MethodInfo load = Guard.Method(typeof(Container), "Load", typeof(bool));

            if (!isShared)
                Group.Prefix(load, Release);

            Group.Postfix(load, LetGo);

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

        // The game checks once a second, but not any more when it's in use
        private static void LookAgain(Container __instance, bool __0)
        {
            if (Group.Enabled && __0 && !inUse(__instance) && ChestRegistry.Owned(__instance))
                ContainerAccess.Load(__instance);
        }

        private static void Release(Container __instance)
        {
            if (Group.Enabled && inUse(__instance) && !ChestRegistry.Owned(__instance))
                inUse(__instance) = false;
        }

        // Loading makes every item new, so what's on your cursor isn't in there any more, even if it looks the same.
        // The game checks that when you let go, other mods' slots don't. MultiUserChest has picked the new one up by now
        private static void LetGo(Container __instance)
        {
            InventoryGui window = InventoryGui.instance;
            if (!Group.Enabled || !window)
                return;

            Inventory loaded = __instance.GetInventory();
            if (split(window) == loaded && !loaded.ContainsItem(splitItem(window)))
                cancelSplit(window);

            if (dragged(window) == loaded && !loaded.ContainsItem(draggedItem(window)))
                drag(window, null, null, 1);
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

            if (!ChestRegistry.Owned(open))
                return IsShared(open);

            // It opens a moment before the game marks it
            if (!inUse(open))
                ContainerAccess.Load(open);

            return true;
        }

        // MultiUserChest asks the owner to put them in. Without an owner there's nobody to ask
        private static bool IsShared(Container chest) =>
            isShared && ChestRegistry.LiveZdo(chest) is { } zdo && zdo.HasOwner() && !zdo.GetBool(ignored);

        // The server has something else in it than what was here.
        // Closed boxes too, mods build and stack out of those and the game only looks once a second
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
        }
    }
}
