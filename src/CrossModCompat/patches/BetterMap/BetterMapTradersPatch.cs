using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // BetterMap 1.1.0 calls SoftReference<GameObject>.Name in NamedPins.RevealTraders.
    // Valheim 1.0.32 renamed that property to lowercase .name, so Mono blows up on JIT the first time
    // ZoneSystem.GetLocationIcons runs (even with Reveal Traders off), aborting ZNet.RPC_PeerInfo on join.
    internal static class BetterMapTradersPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Map.Traders",
            "BetterMap's hook retained"
        );

        internal sealed class Members
        {
            internal required MethodInfo Target { get; init; }
            internal required MethodInfo BetterMapPostfix { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<bool>> RevealTraders { get; init; }
            internal required AccessTools.FieldRef<Dictionary<string, string>> Occupants { get; init; }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "BetterMap"))
                return;

            Guard.Build(assembly, ExpectedBuilds.BetterMap);
            Guard.Build(typeof(ZoneSystem).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type plugin = Guard.Type(assembly, "BetterMap.Plugin");
            Type namedPins = Guard.Type(assembly, "BetterMap.Scripts.Pins.NamedPins");
            Type namedPinPatches = Guard.Type(assembly, "BetterMap.Scripts.Pins.NamedPinPatches");

            Group.State = new Members
            {
                Target = Guard.Method(
                    typeof(ZoneSystem),
                    "GetLocationIcons",
                    typeof(void),
                    typeof(Dictionary<Vector3, string>)
                ),
                BetterMapPostfix = Guard.Method(
                    namedPinPatches,
                    "ZoneSystem_GetLocationIcons_Postfix",
                    typeof(void),
                    typeof(ZoneSystem),
                    typeof(Dictionary<Vector3, string>)
                ),
                RevealTraders = AccessTools.StaticFieldRefAccess<ConfigEntry<bool>>(
                    Guard.Field(plugin, "revealTraders", typeof(ConfigEntry<bool>), isStatic: true)
                ),
                Occupants = AccessTools.StaticFieldRefAccess<Dictionary<string, string>>(
                    Guard.Field(namedPins, "Occupants", typeof(Dictionary<string, string>), isStatic: true)
                ),
            };

            // Wait for Start in case StartupAccelerator deferred BetterMap's patches
            Group.Await();
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Group.Confirm(
                "replacing BetterMap's trader reveal so location icons don't crash.",
                () =>
                {
                    Members m = Group.State;
                    Group.Remove(m.Target, m.BetterMapPostfix, Mods.BetterMap, HarmonyPatchType.Postfix);
                    Group.Postfix(m.Target, RevealTraders);
                }
            );
        }

        private static void RevealTraders(ZoneSystem __instance, Dictionary<Vector3, string> icons)
        {
            if (!Group.Active(out Members? m) || !m.RevealTraders().Value)
                return;

            if (ZNet.instance == null || !ZNet.instance.IsServer() || __instance.m_locationInstances is null)
                return;

            Dictionary<string, string> occupants = m.Occupants();
            foreach (ZoneSystem.LocationInstance value in __instance.m_locationInstances.Values)
            {
                ZoneSystem.ZoneLocation? location = value.m_location;
                if (
                    location is not null
                    && location.m_prefabName is not null
                    && occupants.ContainsKey(location.m_prefabName)
                )
                {
                    icons[value.m_position] = location.m_prefab.name;
                }
            }
        }
    }
}
