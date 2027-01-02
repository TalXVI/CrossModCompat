using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class OdinShipCorePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "OdinShip.Core",
            clearState: Clear
        );

        private static bool observeNames;

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, ZNetView> NameView { get; init; }
            internal required Action<object> UpdateVisuals { get; init; }
            internal required AccessTools.FieldRef<Ship, ZNetView> ShipView { get; init; }
            internal required AccessTools.FieldRef<Turret, ZNetView> TurretView { get; init; }
            internal required MethodInfo TurretDestroyed { get; init; }
        }

        private static readonly List<NameState> names = [];

        private static ConditionalWeakTable<MonoBehaviour, NameState> nameStates =
            new ConditionalWeakTable<MonoBehaviour, NameState>();

        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static double nextNameTick;

        internal static void CheckBuild(Assembly assembly)
        {
            Guard.Build(assembly, ExpectedBuilds.OdinShip);
            Guard.Build(typeof(Ship).Assembly, ExpectedBuilds.ValheimAllRoles);
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "OdinShip"))
                return;

            CheckBuild(assembly);

            MethodInfo canoe = Guard.Method(
                Guard.Type(assembly, "OdinShip.ShipPatches"),
                "CustomFixedUpdate",
                typeof(void),
                typeof(Ship)
            );

            Type customization = Guard.Type(assembly, "OdinShip.ShipCustomization");
            FieldInfo view = Guard.Field(customization, "m_nview", typeof(ZNetView));

            if (!typeof(MonoBehaviour).IsAssignableFrom(customization))
                throw new NotSupportedException("OdinShip ship customization is no longer a MonoBehaviour.");

            MethodInfo draw = Guard.Method(customization, "UpdateVisuals", typeof(void));

            Group.State = new Members
            {
                NameView = AccessTools.FieldRefAccess<object, ZNetView>(view),
                UpdateVisuals = ModAccess.Call<Action<object>>(draw),
                ShipView = AccessTools.FieldRefAccess<Ship, ZNetView>("m_nview"),
                TurretView = AccessTools.FieldRefAccess<Turret, ZNetView>("m_nview"),
                TurretDestroyed = Guard.Method(typeof(Turret), "OnDestroyed", typeof(void)),
            };

            observeNames = !Guard.KnownServerBuild();
            // Patch OdinShip's handler directly so we don't mess with its Harmony priority
            Group.Prefix(canoe, Canoe);
            Group.Postfix(draw, Drawn);
            Group.Postfix(Guard.Method(typeof(Turret), "Awake", typeof(void)), TurretAwake, Priority.Last);
        }

        internal static void Verify() =>
            Group.Confirm("fixed canoe rowing sync, WarShip turret ammo refund, and changed ship names and looks.");

        private static void Clear()
        {
            names.Clear();
            nameStates = new ConditionalWeakTable<MonoBehaviour, NameState>();
            nextNameTick = 0;
        }

        private static bool Canoe(Ship __0)
        {
            if (!Group.Active(out Members? m))
                return true;

            ZNetView? view = m.ShipView(__0);
            return view != null && view.IsValid() && view.IsOwner();
        }

        private sealed class NameState
        {
            internal readonly WeakReference<MonoBehaviour> Component;
            internal (string, int, int, int, int) Look;
            internal bool Warned;

            internal NameState(WeakReference<MonoBehaviour> component) => Component = component;
        }

        // OdinShip also redraws on its own, and uses the old look if its RPC beat the ZDO update
        private static void Drawn(MonoBehaviour __instance)
        {
            if ((!Group.Enabled && !Group.Pending) || !observeNames)
                return;

            ZNetView nview = Group.State.NameView(__instance);
            if (nview == null || !nview.IsValid())
                return;

            if (!nameStates.TryGetValue(__instance, out NameState state))
            {
                state = new NameState(new WeakReference<MonoBehaviour>(__instance));
                nameStates.Add(__instance, state);
                names.Add(state);
            }

            state.Look = LookOf(nview.GetZDO());
        }

        internal static void Tick()
        {
            if (!Group.Active(out Members? m) || clock.Elapsed.TotalSeconds < nextNameTick)
                return;

            nextNameTick = clock.Elapsed.TotalSeconds + 0.25;

            for (int i = names.Count - 1; i >= 0; i--)
            {
                if (!TickName(m, names[i]))
                    names.RemoveAt(i);
            }
        }

        private static bool TickName(Members m, NameState state)
        {
            if (!state.Component.TryGetTarget(out MonoBehaviour? component) || component == null)
                return false;

            ZNetView nview = m.NameView(component);
            if (nview == null || !nview.IsValid())
                return true;

            // OnCustomizationChanged can get here before the ZDO has the new look
            if (LookOf(nview.GetZDO()) == state.Look)
                return true;

            try
            {
                m.UpdateVisuals(component);
                state.Warned = false;
            }
            catch (Exception error)
            {
                if (!state.Warned)
                {
                    state.Warned = true;
                    CompatibilityInstaller.Warning("OdinShip.Core: look refresh failed. " + error);
                }
            }

            return true;
        }

        private static (string, int, int, int, int) LookOf(ZDO zdo) =>
            (
                zdo.GetString("shipName"),
                zdo.GetInt("odinship_figurehead_index"),
                zdo.GetInt("odinship_sail_index"),
                zdo.GetInt("odinship_shield_index"),
                zdo.GetInt("odinship_hull_index")
            );

        internal static void TurretAwake(Turret __instance)
        {
            if (!Group.Enabled)
                return;

            if (__instance.name != "warshipturret" || __instance.GetComponent<WearNTear>() != null)
                return;

            Ship ship = __instance.GetComponentInParent<Ship>();
            if (ship == null || ship.name.Replace("(Clone)", "").Trim() != "WarShip")
                return;

            ZNetView parentView = ship.GetComponent<ZNetView>();
            Members m = Group.State;
            if (parentView == null || m.TurretView(__instance) != parentView)
                return;

            WearNTear parent = ship.GetComponent<WearNTear>();
            if (parent == null)
                return;

            Subscribe(parent, __instance, AccessTools.MethodDelegate<Action>(m.TurretDestroyed, __instance));
        }

        internal static void Subscribe(WearNTear parent, Turret turret, Action callback) =>
            parent.m_onDestroyed += () =>
            {
                if (turret != null && Group.Enabled)
                    callback();
            };
    }
}
