using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // Every upgrade makes a workbench keep creatures off more ground, but the game only works that out while it's loaded.
    // For the rest ValheimCommunityPatch goes by the prefab, so you come home to wolves inside your base.
    internal static class UnloadedBasePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("VCP.UnloadedBases");

        private static readonly Dictionary<int, Station> stations = [];
        private static readonly Dictionary<int, Upgrade> upgrades = [];
        private static readonly List<ZDO> bases = [];
        private static readonly List<ZDO> extras = [];
        private static readonly HashSet<string> counted = [];
        private static ZNetScene? read;
        private static int prefabs;

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> Prefabs { get; init; }

            // AzuWorkbenchTweaks changes stations and upgrades as they load, never the prefabs
            internal AccessTools.FieldRef<ConfigEntry<int>>? Range { get; init; }
            internal AccessTools.FieldRef<ConfigEntry<int>>? SpawnRange { get; init; }
            internal AccessTools.FieldRef<ConfigEntry<int>>? UpgradeReach { get; init; }
        }

        private sealed class Station
        {
            internal required CraftingStation Prefab { get; init; }
            internal int Upgrades { get; set; }
        }

        private sealed class Upgrade
        {
            internal required string Station { get; init; }
            internal required string Name { get; init; }
            internal required float Reach { get; init; }
            internal required bool Stacks { get; init; }
        }

        internal static void Prepare(Assembly? vcp, Assembly? tweaks)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(vcp, "ValheimCommunityPatch"))
                return;

            Guard.Build(vcp, ExpectedBuilds.Vcp);
            Guard.Build(typeof(CraftingStation).Assembly, ExpectedBuilds.ValheimAllRoles);

            if (tweaks != null)
                Guard.Build(tweaks, ExpectedBuilds.WorkbenchTweaks);

            Group.State = new Members
            {
                Prefabs = AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>(
                    Guard.Field(
                        typeof(ZNetScene),
                        "m_namedPrefabs",
                        typeof(Dictionary<int, GameObject>),
                        isStatic: false
                    )
                ),
                Range = Setting(tweaks, "WorkbenchRange"),
                SpawnRange = Setting(tweaks, "WorkbenchEnemySpawnRange"),
                UpgradeReach = Setting(tweaks, "WorkbenchAttachmentRange"),
            };

            read = null;

            Group.Postfix(
                Guard.Method(
                    Guard.Type(vcp, "ValheimCommunityPatch.Patches.Correctness.SpawnInsideBasePatch"),
                    "IsUnderUnloadedBase",
                    typeof(bool),
                    typeof(Vector3)
                ),
                CountUpgrades
            );
        }

        internal static void Verify() =>
            Group.Confirm("workbench upgrades keep creatures out of bases that aren't loaded yet.");

        private static AccessTools.FieldRef<ConfigEntry<int>>? Setting(Assembly? tweaks, string name) =>
            tweaks == null
                ? null
                : AccessTools.StaticFieldRefAccess<ConfigEntry<int>>(
                    Guard.Field(
                        Guard.Type(tweaks, "AzuWorkbenchTweaks.AzuWorkbenchTweaksPlugin"),
                        name,
                        typeof(ConfigEntry<int>),
                        isStatic: true
                    )
                );

        private static void CountUpgrades(Vector3 point, ref bool __result)
        {
            if (__result || !Group.Active(out Members? m))
                return;

            ReadPrefabs(m);
            float farthest = 0f;
            foreach (Station station in stations.Values)
                farthest = Mathf.Max(farthest, Range(m, station, station.Upgrades));

            Find(bases, point, farthest);

            foreach (ZDO zdo in bases)
            {
                if (!stations.TryGetValue(zdo.GetPrefab(), out Station station))
                    continue;

                Vector3 position = zdo.GetPosition();
                float distance = Vector3.Distance(position, point);

                if (
                    distance <= Range(m, station, station.Upgrades)
                    && !ZNetScene.instance.HaveInstance(zdo)
                    && distance <= Range(m, station, UpgradesNear(m, station, position))
                )
                {
                    __result = true;
                    return;
                }
            }
        }

        // These two do the same as CraftingStation.GetExtensions and StationExtension.FindExtensions
        // AzuWorkbenchTweaks starts every station with its spawn range, then GetExtensions puts the build range over it.
        // Which one a loaded station has depends on whether you've used it, so take the larger one.
        private static float Range(Members m, Station station, int count) =>
            Mathf.Max(
                m.SpawnRange?.Invoke().Value ?? 0f,
                (m.Range?.Invoke().Value ?? station.Prefab.m_rangeBuild) + count * station.Prefab.m_extraRangePerLevel
            );

        private static int UpgradesNear(Members m, Station station, Vector3 position)
        {
            float farthest = 0f;
            foreach (Upgrade upgrade in upgrades.Values)
                farthest = Mathf.Max(farthest, Reach(m, upgrade));

            Find(extras, position, farthest);
            counted.Clear();
            int count = 0;

            foreach (ZDO zdo in extras)
            {
                if (
                    upgrades.TryGetValue(zdo.GetPrefab(), out Upgrade upgrade)
                    && upgrade.Station == station.Prefab.m_name
                    && Vector3.Distance(zdo.GetPosition(), position) < Reach(m, upgrade)
                    && (counted.Add(upgrade.Name) || upgrade.Stacks)
                )
                    count++;
            }

            return count;
        }

        private static float Reach(Members m, Upgrade upgrade) => m.UpgradeReach?.Invoke().Value ?? upgrade.Reach;

        private static void Find(List<ZDO> found, Vector3 point, float reach)
        {
            found.Clear();
            var corner = new Vector3(reach, 0f, reach);
            Vector2s first = ZoneSystem.GetZone(point - corner);
            Vector2s last = ZoneSystem.GetZone(point + corner);
            for (int y = first.y; y <= last.y; y++)
            for (int x = first.x; x <= last.x; x++)
                ZDOMan.instance.FindSectorObjects(new Vector2s(x, y), new SimulationDistance(0, 0), found);
        }

        private static void ReadPrefabs(Members m)
        {
            ZNetScene scene = ZNetScene.instance;
            Dictionary<int, GameObject> all = m.Prefabs(scene);

            if (read == scene && prefabs == all.Count)
                return;

            read = scene;
            prefabs = all.Count;
            stations.Clear();
            upgrades.Clear();

            foreach (KeyValuePair<int, GameObject> prefab in all)
            {
                if (prefab.Value == null)
                    continue;

                if (
                    prefab.Value.GetComponent(typeof(CraftingStation)) is CraftingStation station
                    && station.m_effectAreaCollider != null
                    && station.m_effectAreaCollider.GetComponent(typeof(EffectArea)) is EffectArea area
                    && (area.m_type & EffectArea.Type.PlayerBase) != 0
                )
                    stations[prefab.Key] = new Station { Prefab = station };

                if (
                    prefab.Value.GetComponent(typeof(StationExtension)) is StationExtension upgrade
                    && upgrade.m_craftingStation != null
                    && prefab.Value.GetComponent(typeof(Piece)) is Piece piece
                )
                    upgrades[prefab.Key] = new Upgrade
                    {
                        Station = upgrade.m_craftingStation.m_name,
                        Name = piece.m_name,
                        Reach = upgrade.m_maxStationDistance,
                        Stacks = upgrade.m_stack,
                    };
            }

            foreach (Station station in stations.Values)
                station.Upgrades = upgrades.Values.Count(upgrade => upgrade.Station == station.Prefab.m_name);
        }
    }
}
