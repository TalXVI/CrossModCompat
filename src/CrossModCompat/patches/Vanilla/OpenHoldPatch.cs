using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // Container.Load bails while m_inUse is set, so whatever changed right before you opened a chest or since gets
    // wiped by your next click. And when another peer takes the chest only the window closes, so ctrl-click still dumps
    // your items into it and they're gone.
    internal static class OpenHoldPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "Chests.Window",
            applied: "open chests show what's really in them."
        );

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

        private static readonly Action<InventoryGui, bool> splitDropping = AccessTools.MethodDelegate<
            Action<InventoryGui, bool>
        >(Guard.Setter(typeof(InventoryGui), "IsSplitDropping", typeof(bool)));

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

        private static AccessTools.FieldRef<InventoryGui, T> Field<T>(string name) =>
            AccessTools.FieldRefAccess<InventoryGui, T>(
                Guard.Field(typeof(InventoryGui), name, typeof(T), isStatic: false)
            );

        // CheckForChanges only runs once a second, and Load bails once the chest is in use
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

        // Load recreates every item, so the one on your cursor isn't in the chest anymore even if it looks the same.
        // Vanilla checks that when you drop it, other mods' slots don't. MUC already picked up the new one by now
        private static void LetGo(Container __instance)
        {
            InventoryGui window = InventoryGui.instance;
            if (!Group.Enabled || !window)
                return;

            Inventory loaded = __instance.GetInventory();
            if (split(window) == loaded && !loaded.ContainsItem(splitItem(window)))
                cancelSplit(window);

            if (dragged(window) == loaded && !loaded.ContainsItem(draggedItem(window)))
            {
                drag(window, null, null, 1);
                splitDropping(window, false);
            }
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

            // The window opens slightly before SetInUse runs
            if (!inUse(open))
                ContainerAccess.Load(open);

            return true;
        }

        // MUC asks the owner to add the items, so without an owner there's nobody to ask
        private static bool IsShared(Container chest) =>
            isShared && ChestRegistry.LiveZdo(chest) is { } zdo && zdo.HasOwner() && !zdo.GetBool(ignored);
    }
}
