using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CrossModCompat
{
    // ShipConstruction has 4 persistent world-location TerrainModifiers (which run before saved terrain edits,
    // double-raising hills and punching holes through HearthBelow cave roofs), an empty hull MeshCollider,
    // and zero colliders on its supports so you can't even hammer it down.
    // Fix the whole prefab once up front on every peer.
    // this mod has a paid version btw!!!! :)))))))
    internal static class OdinShipConstructionPatch
    {
        private const string Prefab = "ShipConstruction";

        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "OdinShip.Construction",
            "OdinShip prefab retained"
        );

        private const int Supports = 6;

        internal sealed class Members
        {
            internal required IList Registered { get; init; }
            internal required AccessTools.FieldRef<object, GameObject> Prefab { get; init; }
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed || Group.Absent(assembly, "OdinShip"))
                return;

            OdinShipCorePatch.CheckBuild(assembly);
            // Read BuildPiece instead of PiecePrefabManager.
            // Touching PiecePrefabManager's static ctor early triggers PieceManager's Harmony hooks.
            Type piece = Guard.Type(assembly, "PieceManager.BuildPiece");

            FieldInfo list = Guard.Field(
                piece,
                "registeredPieces",
                typeof(List<>).MakeGenericType(piece),
                isStatic: true
            );

            FieldInfo prefabField = Guard.Field(piece, "Prefab", typeof(GameObject), isStatic: false);

            Group.State = new Members
            {
                Registered = AccessTools.StaticFieldRefAccess<IList>(list)(),
                Prefab = AccessTools.FieldRefAccess<object, GameObject>(prefabField),
            };

            Group.Await();

            if (TryRepair())
                Group.Confirm(Applied);
        }

        private const string Applied =
            "decorative ship construction no longer reshapes terrain, and its hull supports collision.";

        // OdinShip's Awake (or StartupAccelerator) might register the prefab after our Awake
        internal static void Verify() =>
            Group.Confirm(
                Applied,
                () =>
                {
                    if (!TryRepair())
                        Group.Fail("ShipConstruction prefab was not registered");
                }
            );

        private static bool TryRepair()
        {
            Members m = Group.State;

            GameObject[] matches = m
                .Registered.Cast<object>()
                .Select(p => m.Prefab(p))
                .Where(p => p != null && p.name == Prefab)
                .ToArray();

            if (matches.Length == 0)
                return false;

            if (matches.Length != 1)
                throw new InvalidOperationException($"Expected one {Prefab} prefab, found {matches.Length}.");

            Repair(matches[0]);
            return true;
        }

        // Check the whole prefab layout first so we don't half-mutate an unknown version
        private static void Repair(GameObject prefab)
        {
            Transform root = prefab.transform;

            if (prefab.GetComponent<Piece>() == null || prefab.GetComponent<ZNetView>() == null)
                throw new InvalidOperationException($"{Prefab} lacks its Piece or ZNetView.");

            Transform level = Child(root, "level");
            CheckTerrain(prefab, level);
            Transform hidden = Child(root, "ToHide");
            Transform hull = Child(hidden, "hull");
            (MeshFilter hullFilter, MeshCollider hullCollider) = CheckHull(hull);
            CheckVolume(hidden);
            List<MeshFilter> supports = CheckSupports(hidden);

            if (prefab.GetComponentsInChildren<Collider>(true).Length != 2)
                throw new InvalidOperationException($"{Prefab} collider set differs from the audited prefab.");

            // Keep that giant inactive box dead or it turns the entire thing into a solid brick
            Object.DestroyImmediate(level.gameObject, true);
            hullCollider.sharedMesh = hullFilter.sharedMesh;

            foreach (MeshFilter filter in supports)
            {
                Bounds bounds = filter.sharedMesh.bounds;
                BoxCollider box = filter.gameObject.AddComponent<BoxCollider>();
                box.center = bounds.center;
                box.size = bounds.size;
            }
        }

        private static void CheckTerrain(GameObject prefab, Transform level)
        {
            TerrainModifier[] modifiers = prefab.GetComponentsInChildren<TerrainModifier>(true);

            bool badModifiers =
                level.childCount != 4
                || modifiers.Length != 4
                || Array.Exists(modifiers, m => m.transform.parent != level)
                || level.GetComponents<Component>().Length != 1;

            bool badModifier = Array.Exists(
                modifiers,
                m =>
                    m.GetComponents<Component>().Length != 2
                    || m.m_useTerrainCompiler
                    || m.m_playerModifiction
                    || !m.m_level
                    || !m.m_smooth
            );

            if (badModifiers || badModifier)
                throw new InvalidOperationException($"{Prefab} terrain modifiers differ from the audited prefab.");
        }

        private static (MeshFilter Filter, MeshCollider Collider) CheckHull(Transform hull)
        {
            MeshCollider collider = hull.GetComponent<MeshCollider>();
            MeshFilter filter = hull.GetComponent<MeshFilter>();

            if (collider == null || collider.sharedMesh != null || collider.isTrigger || collider.convex)
                throw new InvalidOperationException($"{Prefab} hull collider differs from the audited prefab.");

            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
                throw new InvalidOperationException($"{Prefab} hull mesh differs from the audited prefab.");

            return (filter, collider);
        }

        private static void CheckVolume(Transform hidden)
        {
            Transform volume = Child(hidden, "GameObject");
            if (volume.gameObject.activeSelf || volume.GetComponent<BoxCollider>() == null)
                throw new InvalidOperationException($"{Prefab} inactive volume differs from the audited prefab.");
        }

        private static List<MeshFilter> CheckSupports(Transform hidden)
        {
            var supports = new List<MeshFilter>();
            for (int i = 1; i <= Supports; i++)
            {
                MeshFilter filter = Child(hidden, $"wood_pole ({i})").GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || filter.GetComponent<Collider>() != null)
                    throw new InvalidOperationException($"{Prefab} support {i} differs from the audited prefab.");

                supports.Add(filter);
            }

            return supports;
        }

        private static Transform Child(Transform parent, string name)
        {
            Transform[] found = Enumerable
                .Range(0, parent.childCount)
                .Select(parent.GetChild)
                .Where(c => c.name == name)
                .ToArray();

            if (found.Length != 1)
            {
                throw new InvalidOperationException(
                    $"{Prefab} expected one child '{name}' under '{parent.name}', found {found.Length}."
                );
            }

            return found[0];
        }
    }
}
