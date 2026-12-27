using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // MUC leaves a chest open when ownership shifts, vanilla Container.SetInUse
    // only clears m_inUse for the owner, and Container.Load bails out while m_inUse is true.
    // So non-owners just sit there staring at stale ghost items forever!!! >:(
    internal static class ChestSyncPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Chests",
            requires: ChestRegistry.Group
        );

        internal sealed class Members
        {
            internal required bool MultiUser { get; init; }
            internal required AccessTools.FieldRef<Container, bool> InUse { get; init; }

            // Null without Quick Stack
            internal required AccessTools.FieldRef<ConfigEntry<float>?>? StackRange { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<float>?>? RestockRange { get; init; }
        }

        internal static float StackRange => Group.Active(out Members? m) ? Range(m.StackRange) : 0f;
        internal static float RestockRange => Group.Active(out Members? m) ? Range(m.RestockRange) : 0f;

        private static float Range(AccessTools.FieldRef<ConfigEntry<float>?>? read) => read?.Invoke()?.Value ?? 0f;

        internal static void Install(Assembly? multiUser, Assembly? quick)
        {
            if (Group.Installed)
                return;

            if (multiUser != null)
                Guard.Build(multiUser, ExpectedBuilds.MultiUserChest);

            if (quick != null)
                Guard.Build(quick, ExpectedBuilds.QuickStack);

            Group.State = new Members
            {
                MultiUser = multiUser != null,
                InUse = AccessTools.FieldRefAccess<Container, bool>(
                    Guard.Field(typeof(Container), "m_inUse", typeof(bool), isStatic: false)
                ),
                StackRange =
                    quick == null
                        ? null
                        : RangeField(quick, "QuickStackStore.QSSConfig+QuickStackConfig", "QuickStackToNearbyRange"),
                RestockRange =
                    quick == null
                        ? null
                        : RangeField(quick, "QuickStackStore.QSSConfig+RestockConfig", "RestockFromNearbyRange"),
            };

            Group.Prefix(Guard.Method(typeof(Container), "SetInUse", typeof(void), typeof(bool)), Use, Priority.First);
            Group.Prefix(Guard.Method(typeof(Container), "Load", typeof(bool)), BeforeLoad, Priority.First);

            if (quick != null)
            {
                MethodInfo stack = AccessTools.DeclaredMethod(
                    Guard.Type(quick, "QuickStackStore.QuickStackModule"),
                    "DoQuickStack"
                );

                MethodInfo restock = AccessTools.DeclaredMethod(
                    Guard.Type(quick, "QuickStackStore.RestockModule"),
                    "DoRestock"
                );

                Group.Prefix(stack, BeginQuickStack);
                Group.Finalizer(stack, EndOperation);
                Group.Prefix(restock, BeginRestock);
                Group.Finalizer(restock, EndOperation);
            }
        }

        internal static void Verify() => Group.Confirm("chests are up to date when you open them or use Quick Stack.");

        private static AccessTools.FieldRef<ConfigEntry<float>?> RangeField(Assembly quick, string type, string name)
        {
            FieldInfo field = Guard.Field(Guard.Type(quick, type), name, typeof(ConfigEntry<float>), isStatic: true);
            return AccessTools.StaticFieldRefAccess<ConfigEntry<float>?>(field);
        }

        private static void Release(Container chest, string reason)
        {
            CompatEvents.Emit("local-use-release", chest, reason, CompatEvents.Warning);
            Group.State.InUse(chest) = false;
            ChestCraftPatch.InvalidateQuery();
        }

        private static void Use(Container __instance, bool __0)
        {
            if (__instance.IsInUse() == __0)
                return;

            // The game checks for new items once a second and stops when the chest is in use. Open one right after
            // somebody else closed it, and your first click saves the items from before they touched it.
            if (__0)
            {
                ChestRegistry.Refresh(__instance);
                return;
            }

            ZNetView? nview = ChestRegistry.View(__instance);
            if (nview != null && nview.IsValid() && !nview.IsOwner())
                Release(__instance, "closed-after-owner-loss");
        }

        private static void BeforeLoad(Container __instance)
        {
            ZNetView? nview = ChestRegistry.View(__instance);
            if (
                Group.Active(out Members? m)
                && m.MultiUser
                && __instance.IsInUse()
                && nview != null
                && nview.IsValid()
                && !nview.IsOwner()
            )
                Release(__instance, "MUC-non-owner-refresh");
        }

        internal sealed class Operation
        {
            internal CompatEvents.OperationHandle? Handle;
        }

        internal static void BeginQuickStack(Player __0, out Operation __state) =>
            StartOperation(false, __0, out __state);

        private static void BeginRestock(Player __0, out Operation __state) => StartOperation(true, __0, out __state);

        private static void StartOperation(bool restock, Player player, out Operation state)
        {
            string operation = restock ? "DoRestock" : "DoQuickStack";
            float range = restock ? RestockRange : StackRange;
            CompatEvents.OperationHandle? handle = CompatEvents.BeginOperation(operation, player, range);
            state = new Operation { Handle = handle };
            Vector3 position = player.transform.position;

            // Quick Stack reads container inventories straight off the component, so force a reload first
            List<Container>? refreshed = handle != null ? [] : null;
            List<(Container, float)>? outside = handle != null ? [] : null;
            foreach (Container chest in ChestRegistry.Containers)
            {
                if (ChestRegistry.LiveZdo(chest) is not { } live)
                    continue;

                float distance = Vector3.Distance(live.GetPosition(), position);
                if (distance <= range)
                {
                    ChestRegistry.Refresh(chest);
                    refreshed?.Add(chest);
                }
                else
                {
                    outside?.Add((chest, distance));
                }
            }

            if (handle != null && refreshed != null && outside != null)
                handle.TrackChests(refreshed, outside);
        }

        internal static Exception? EndOperation(Exception? __exception, Operation __state)
        {
            __state.Handle?.End(__exception);
            return __exception;
        }
    }
}
