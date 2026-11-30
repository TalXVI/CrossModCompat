using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class BetterMapSessionPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Map.Session");

        internal sealed class Members
        {
            internal required MethodInfo Logout { get; init; }
            internal required Action FlushNow { get; init; }
            internal required Action ForgetPins { get; init; }
            internal required Action ForgetVehicles { get; init; }
        }

        private static readonly List<Action> resets = [];

        private static readonly AccessTools.FieldRef<Game, bool> shuttingDown = AccessTools.FieldRefAccess<Game, bool>(
            "m_shuttingDown"
        );

        private static Player? pinPlayer;
        private static Player? vehiclePlayer;

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (BetterMapAccess.Prepare(assembly, Group, false) is not { } api)
                return;

            resets.Clear();
            MethodInfo flush = api.Method("Pins.PinRecord", "Flush", typeof(void));
            Action flushNow = AccessTools.MethodDelegate<Action>(flush);

            Action forgetPins = AccessTools.MethodDelegate<Action>(
                api.Method("Pins.PinRecord", "Forget", typeof(void))
            );

            Action forgetVehicles = AccessTools.MethodDelegate<Action>(
                api.Method("Vehicles.VehicleMemory", "Forget", typeof(void))
            );

            foreach (string type in new[] { "Vehicles.VehicleTracker", "Creatures.CreatureTracker" })
            {
                resets.Add(AccessTools.MethodDelegate<Action>(api.Method(type, "Clear", typeof(void))));
            }

            resets.Add(AccessTools.MethodDelegate<Action>(api.Method("Vehicles.VehicleRpc", "Reset", typeof(void))));
            resets.Add(forgetPins);
            resets.Add(forgetVehicles);
            Clear(api, "Vehicles.VehicleTracker", "_gone");
            Set(api, "Vehicles.VehicleTracker", "_named", false);
            Clear(api, "Creatures.CreatureTracker", "_leaving", "_characters");
            Set(api, "Creatures.CreatureTracker", "_nextRefresh", 0f);
            Clear(api, "Vehicles.VehicleIndex", "_records", "_pending", "_found", "_matched");
            Set(api, "Vehicles.VehicleIndex", "_kindIndex", 0);
            Set(api, "Vehicles.VehicleIndex", "_sectorIndex", 0);
            Set(api, "Vehicles.VehicleIndex", "_scanning", false);
            Set(api, "Vehicles.VehicleIndex", "_scannedAt", float.NegativeInfinity);
            Clear(api, "Pins.AutoPins", "_holds");
            // Leave _forgotten alone, "Forget Pinned Places" is supposed to run once per launch
            Set(api, "Pins.AutoPins", "_nextSweep", 0f);
            Set(api, "Pins.AutoPins", "_proxyHash", 0);

            foreach (string name in new[] { "_byPrefab", "_byLocation", "_byComponent", "_componentTypes" })
                SetNull(api, "Pins.AutoPins", name);

            SetNull(api, "Pins.PinNames", "_categories");
            SetNull(api, "Pins.PortalPins", "_prefabs");
            Set(api, "Pins.PortalPins", "_typeFound", false);
            Set(api, "Pins.PortalPins", "_type", Minimap.PinType.Icon4);
            SetNull(api, "Vehicles.VehicleKinds", "_all");
            SetNull(api, "Vehicles.VehicleKinds", "_byHash");
            Clear(api, "Pins.PinLegend", "_types", "_categories");
            SetProperty(api, "Pins.PinLegend", "CreatureType", Minimap.PinType.Icon3);
            SetProperty(api, "Pins.PinLegend", "VehicleType", Minimap.PinType.Icon0);

            foreach (string name in new[] { "_builtInto", "_panel", "_extras", "_area" })
                SetNull(api, "Pins.PinLegend", name);

            SetNull(api, "Pins.PinFilters", "_restoredOnto");
            Set(api, "Creatures.CreatureStars", "_gaveUp", false);
            resets.Add(AccessTools.MethodDelegate<Action>(api.Method("Map.DeathMarkers", "Invalidate", typeof(void))));
            Type zoomType = api.Type("Map.MapZoom+Zoom");

            AccessTools.FieldRef<object, bool> ready = AccessTools.FieldRefAccess<object, bool>(
                Guard.Field(zoomType, "Ready", typeof(bool), isStatic: false)
            );

            foreach (string name in new[] { "Large", "Small" })
            {
                AccessTools.FieldRef<object> zoom = AccessTools.StaticFieldRefAccess<object>(
                    api.Field("Map.MapZoom", name, zoomType)
                );

                resets.Add(() => ready(zoom()) = false);
            }

            Set(api, "Map.MapZoom", "_input", false);

            Group.State = new Members
            {
                Logout = api.Method("Vehicles.VehiclePatches", "Game_Logout_Postfix", typeof(void)),
                FlushNow = flushNow,
                ForgetPins = forgetPins,
                ForgetVehicles = forgetVehicles,
            };

            Group.Prefix(Group.State.Logout, LogoutRequest);
            Group.Prefix(api.Method("Pins.PinRecord", "Load", typeof(void)), BeforePinLoad);
            Group.Prefix(api.Method("Vehicles.VehicleMemory", "Load", typeof(void)), BeforeVehicleLoad);
            Group.Prefix(flush, CanFlush);
            Group.Prefix(
                Guard.Method(typeof(PlayerProfile), "SavePlayerData", typeof(void), typeof(Player)),
                BeforeSave
            );
            Group.Postfix(Guard.Method(typeof(Game), "Shutdown", typeof(void), typeof(bool)), AfterShutdown);

            ConstructorInfo constructor =
                AccessTools.Constructor(typeof(ZDOMan), [typeof(int)])
                ?? throw new MissingMethodException("ZDOMan", ".ctor");

            Group.Prefix(constructor, BeforeSession);
        }

        private static void Set<T>(BetterMapAccess api, string type, string name, T value)
        {
            AccessTools.FieldRef<T> field = AccessTools.StaticFieldRefAccess<T>(api.Field(type, name, typeof(T)));
            resets.Add(() => field() = value);
        }

        private static void SetProperty<T>(BetterMapAccess api, string type, string name, T value)
        {
            Action<T> set = AccessTools.MethodDelegate<Action<T>>(Guard.Setter(api.Type(type), name, typeof(T)));
            resets.Add(() => set(value));
        }

        private static void SetNull(BetterMapAccess api, string type, string name)
        {
            AccessTools.FieldRef<object?> field = AccessTools.StaticFieldRefAccess<object?>(
                api.StaticField(type, name)
            );

            resets.Add(() => field() = null);
        }

        private static void Clear(BetterMapAccess api, string type, params string[] names)
        {
            foreach (string name in names)
            {
                FieldInfo field = api.StaticField(type, name);
                AccessTools.FieldRef<object> cache = AccessTools.StaticFieldRefAccess<object>(field);

                Action<object> clear = ModAccess.Call<Action<object>>(
                    Guard.Method(field.FieldType, nameof(List<int>.Clear), typeof(void))
                );

                resets.Add(() => clear(cache()));
            }
        }

        internal static void Verify() =>
            Group.Confirm(
                "flushing BetterMap records on save and clearing session state on logout.",
                () =>
                {
                    MethodInfo target = Guard.Method(typeof(Game), "Logout", typeof(void), typeof(bool), typeof(bool));
                    BetterMapAccess.Require(Group, target, Group.State.Logout, HarmonyPatchType.Postfix);
                    BetterMapAccess.Rebuild(Group, target);
                }
            );

        private static bool LogoutRequest() => !Group.Enabled;

        private static void BeforePinLoad()
        {
            if (
                !Group.Active(out Members? m)
                || Player.m_localPlayer == null
                || ReferenceEquals(pinPlayer, Player.m_localPlayer)
            )
                return;

            m.ForgetPins();
            pinPlayer = Player.m_localPlayer;
        }

        private static void BeforeVehicleLoad()
        {
            if (
                !Group.Active(out Members? m)
                || Player.m_localPlayer == null
                || ReferenceEquals(vehiclePlayer, Player.m_localPlayer)
            )
                return;

            m.ForgetVehicles();
            vehiclePlayer = Player.m_localPlayer;
        }

        private static bool CanFlush() => !Group.Enabled || ReferenceEquals(pinPlayer, Player.m_localPlayer);

        private static void BeforeSave(Player player)
        {
            if (
                !Group.Active(out Members? m)
                || !ReferenceEquals(player, pinPlayer)
                || !ReferenceEquals(player, Player.m_localPlayer)
            )
            {
                return;
            }

            // Don't let this throw or we kill the character save
            try
            {
                m.FlushNow();
            }
            catch (Exception error)
            {
                CompatibilityInstaller.Error(
                    "Map.Session: discovery records not flushed before the character save. " + error.Message
                );
            }
        }

        private static void AfterShutdown(Game __instance)
        {
            if (Group.Enabled && shuttingDown(__instance))
                Reset();
        }

        internal static void BeforeSession()
        {
            if (Group.Enabled)
                Reset();
        }

        private static void Reset()
        {
            foreach (Action reset in resets)
                reset();

            BetterMapPersistencePatch.ResetSession();
            pinPlayer = vehiclePlayer = null;
        }
    }
}
