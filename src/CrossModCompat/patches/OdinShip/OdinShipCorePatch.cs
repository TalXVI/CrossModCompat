using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class OdinShipCorePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "OdinShip.Core",
            clearState: Clear
        );

        private static bool observeNames;

        private static readonly MethodInfo step = AccessTools.DeclaredMethod(typeof(OdinShipCorePatch), nameof(Step));

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<object, ZNetView> NameView { get; init; }
            internal required Action<object> UpdateNameplates { get; init; }
            internal required AccessTools.FieldRef<Ship, ZNetView> ShipView { get; init; }
            internal required AccessTools.FieldRef<Turret, ZNetView> TurretView { get; init; }
            internal required MethodInfo TurretDestroyed { get; init; }
            internal required MethodInfo FixedDeltaTime { get; init; }
        }

        private static readonly List<NameState> names = [];

        private static ConditionalWeakTable<MonoBehaviour, NameState> nameStates =
            new ConditionalWeakTable<MonoBehaviour, NameState>();

        private static readonly List<WeakReference<Turret>> pendingTurrets = [];
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static double nextNameTick;

        private static readonly ConditionalWeakTable<Turret, Refund> refunds =
            new ConditionalWeakTable<Turret, Refund>();

        private static Frame? frame;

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
            AccessTools.FieldRef<Ship, ZNetView> shipView = AccessTools.FieldRefAccess<Ship, ZNetView>("m_nview");
            AccessTools.FieldRef<Turret, ZNetView> turretView = AccessTools.FieldRefAccess<Turret, ZNetView>("m_nview");

            MethodInfo canoe = Guard.Method(
                Guard.Type(assembly, "OdinShip.ShipPatches"),
                "CustomFixedUpdate",
                typeof(void),
                typeof(Ship)
            );

            Type customization = Guard.Type(assembly, "OdinShip.ShipCustomization");
            FieldInfo view = AccessTools.Field(customization, "m_nview");
            if (view == null || view.FieldType != typeof(ZNetView))
                throw new MissingFieldException(customization.FullName, "m_nview");

            if (!typeof(MonoBehaviour).IsAssignableFrom(customization))
                throw new NotSupportedException("OdinShip ship customization is no longer a MonoBehaviour.");

            Group.State = new Members
            {
                NameView = AccessTools.FieldRefAccess<object, ZNetView>(view),
                UpdateNameplates = ModAccess.Call<Action<object>>(
                    Guard.Method(customization, "UpdateNameplates", typeof(void))
                ),
                ShipView = shipView,
                TurretView = turretView,
                TurretDestroyed = Guard.Method(typeof(Turret), "OnDestroyed", typeof(void)),
                FixedDeltaTime = Guard.Getter(typeof(Time), nameof(Time.fixedDeltaTime), typeof(float)),
            };

            observeNames = !Guard.KnownServerBuild();
            MethodInfo fixedUpdate = Guard.Method(typeof(Ship), "CustomFixedUpdate", typeof(void), typeof(float));
            Group.Prefix(fixedUpdate, Begin, Priority.First);
            Group.Finalizer(fixedUpdate, End);
            // Patch OdinShip's handler directly so we don't mess with its Harmony priority
            Group.Transpiler(canoe, RewriteCanoe);
            Group.Prefix(canoe, Canoe);
            Group.Postfix(Guard.Method(customization, "Setup", typeof(void)), ObserveName);
            Group.Postfix(Guard.Method(typeof(Turret), "Awake", typeof(void)), TurretAwake, Priority.Last);
        }

        internal static void Verify()
        {
            if (!Group.Confirm("fixed canoe rowing sync, WarShip turret ammo refund, and ship nameplates."))
                return;

            foreach (WeakReference<Turret> reference in pendingTurrets)
            {
                if (reference.TryGetTarget(out Turret? turret) && turret != null)
                    TurretAwake(turret);
            }

            pendingTurrets.Clear();
        }

        private static void Clear()
        {
            frame = null;
            names.Clear();
            nameStates = new ConditionalWeakTable<MonoBehaviour, NameState>();
            pendingTurrets.Clear();
            nextNameTick = 0;
        }

        private sealed class Frame
        {
            internal readonly Ship Ship;
            internal readonly float Step;

            internal Frame(Ship ship, float step)
            {
                Ship = ship;
                Step = step;
            }
        }

        private static void Begin(Ship __instance, float __0, out Frame? __state)
        {
            __state = frame;
            frame = new Frame(__instance, __0);
        }

        private static Exception? End(Exception? __exception, Frame? __state)
        {
            frame = __state;
            return __exception;
        }

        private static bool Canoe(Ship __0)
        {
            if (!Group.Active(out Members? m) || frame == null || !ReferenceEquals(frame.Ship, __0))
                return true;

            ZNetView? view = m.ShipView(__0);
            return view != null && view.IsValid() && view.IsOwner();
        }

        // Use Ship.CustomFixedUpdate's dt when inside it, fall back to Time.fixedDeltaTime otherwise
        private static float Step() => frame?.Step ?? Time.fixedDeltaTime;

        internal static IEnumerable<CodeInstruction> RewriteCanoe(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        ) =>
            Group.Transpile(
                original,
                instructions,
                "the canoe force no longer reads Time.fixedDeltaTime once",
                code =>
                {
                    MethodInfo fixedDeltaTime = Group.State.FixedDeltaTime;
                    int site = Unique(code, i => code[i].Calls(fixedDeltaTime));
                    if (site < 0)
                        return false;

                    code[site].opcode = OpCodes.Call;
                    code[site].operand = step;
                    return true;
                }
            );

        private sealed class NameState
        {
            internal readonly WeakReference<MonoBehaviour> Component;
            internal string Name;
            internal bool Warned;

            internal NameState(WeakReference<MonoBehaviour> component, string name)
            {
                Component = component;
                Name = name;
            }
        }

        private static void ObserveName(MonoBehaviour __instance)
        {
            if ((!Group.Enabled && !Group.Pending) || !observeNames)
                return;

            Members m = Group.State;
            ZNetView nview = m.NameView(__instance);
            if (nview == null || !nview.IsValid() || nameStates.TryGetValue(__instance, out _))
                return;

            var state = new NameState(
                new WeakReference<MonoBehaviour>(__instance),
                nview.GetZDO().GetString("shipName")
            );

            nameStates.Add(__instance, state);
            names.Add(state);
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

            string name = nview.GetZDO().GetString("shipName");
            if (name == state.Name)
                return true;

            try
            {
                m.UpdateNameplates(component);
                state.Name = name;
                state.Warned = false;
            }
            catch (Exception error)
            {
                if (!state.Warned)
                {
                    state.Warned = true;
                    CompatibilityInstaller.Warning("OdinShip.Core: nameplate refresh failed. " + error);
                }
            }

            return true;
        }

        internal static void TurretAwake(Turret __instance)
        {
            if (!Group.Enabled)
            {
                if (Group.Pending)
                    pendingTurrets.Add(new WeakReference<Turret>(__instance));

                return;
            }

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

        internal static void Subscribe(WearNTear parent, Turret turret, Action callback)
        {
            if (refunds.TryGetValue(turret, out _))
                return;

            if (parent.m_onDestroyed?.GetInvocationList().Contains(callback) == true)
                return;

            var refund = new Refund(turret, callback);
            refunds.Add(turret, refund);
            parent.m_onDestroyed += refund.Destroyed;
        }

        private sealed class Refund
        {
            private readonly Turret turret;
            private readonly Action callback;
            private bool destroyed;

            internal Refund(Turret turret, Action callback)
            {
                this.turret = turret;
                this.callback = callback;
            }

            internal void Destroyed()
            {
                if (destroyed)
                    return;

                destroyed = true;

                if (turret == null || !Group.Active(out Members? m))
                    return;

                ZNetView nview = m.TurretView(turret);
                if (nview != null && nview.IsValid() && nview.IsOwner() && turret.m_returnAmmoOnDestroy)
                    callback();
            }
        }
    }
}
