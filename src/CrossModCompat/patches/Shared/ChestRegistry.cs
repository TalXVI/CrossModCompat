using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;

namespace CrossModCompat
{
    // Tracks loaded chests for ChestSync and ChestCraft. ZNetScene wipes m_zdo before destroying
    // the view, so key lifetime off ZNetView and stash the ZDOID in Awake.
    internal static class ChestRegistry
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "Chests.Registry",
            clearState: () =>
            {
                ClearTracking();
                ChestHandoff.Clear();
            }
        );

        private static readonly Dictionary<ZNetView, Container> views = new Dictionary<ZNetView, Container>(
            ReferenceComparer<ZNetView>.Instance
        );

        private static readonly Dictionary<Container, ZDOID> ids = new Dictionary<Container, ZDOID>(
            ReferenceComparer<Container>.Instance
        );

        private static readonly Dictionary<ZDOID, Container> containers = [];
        private static readonly Dictionary<Inventory, Container> inventories = [];
        private static readonly Dictionary<ZDOID, (uint Revision, string Hash)> hashes = [];

        internal static void Install(Assembly? crafty)
        {
            if (Group.Installed)
                return;

            Guard.Build(typeof(Container).Assembly, ExpectedBuilds.ValheimAllRoles);
            ContainerAccess.Resolve();
            ChestHandoff.Prepare(crafty);
            Group.Postfix(Guard.Method(typeof(Container), "Awake", typeof(void)), Track, Priority.Last);
            Group.Prefix(Guard.Method(typeof(ZNetView), "OnDestroy", typeof(void)), Forget);
            Group.Postfix(Guard.Method(typeof(ZNet), "Shutdown", typeof(void), typeof(bool)), Reset);
        }

        internal static void Verify() =>
            Group.Confirm("loaded chests are tracked and this peer answers crafting handoff requests.");

        internal static ZNetView? View(Container? chest)
        {
            ZNetView? owner = chest == null ? null : ContainerAccess.View(chest);
            return owner == null ? null : owner;
        }

        internal static bool Owned(Container chest)
        {
            ZNetView? owner = View(chest);
            return owner != null && owner.IsOwner();
        }

        // Returns null as soon as ZNetScene resets the view, even before Unity destroys the GO
        internal static ZDO? LiveZdo(Container? chest)
        {
            ZNetView? live = View(chest);
            return live != null ? live.GetZDO() : null;
        }

        internal static ZDOID? IdOf(Container? chest) =>
            !ReferenceEquals(chest, null) && ids.TryGetValue(chest, out ZDOID id) ? id : LiveZdo(chest)?.m_uid;

        internal static uint LoadedRevision(Container chest) => ContainerAccess.LastRevision(chest);

        internal static void SetLoadedRevision(Container chest, uint revision) =>
            ContainerAccess.LastRevision(chest) = revision;

        internal static Container? Find(ZDOID id) =>
            containers.TryGetValue(id, out Container chest) && LiveZdo(chest) != null ? chest : null;

        internal static Container? Find(Inventory inventory) =>
            inventories.TryGetValue(inventory, out Container chest) && LiveZdo(chest) != null ? chest : null;

        internal static Container[] Containers => containers.Values.Where(chest => LiveZdo(chest) != null).ToArray();
        internal static int Count => containers.Count;

        internal static void Refresh(Container chest)
        {
            ZNetView? nview = View(chest);
            if (nview != null && nview.IsValid())
                ContainerAccess.Load(chest);
        }

        // Hash of s_items bytes so craft handoff can verify the requester got the exact inventory the owner approved
        internal static string PayloadHash(ZDO zdo)
        {
            if (
                hashes.TryGetValue(zdo.m_uid, out (uint Revision, string Hash) cached)
                && cached.Revision == zdo.DataRevision
            )
                return cached.Hash;

            byte[]? payload = zdo.GetByteArray(ZDOVars.s_items);
            string hash = "";
            if (payload != null)
            {
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();
            }

            if (hashes.Count > 4096)
                hashes.Clear();

            hashes[zdo.m_uid] = (zdo.DataRevision, hash);
            return hash;
        }

        internal static void Track(Container __instance)
        {
            ZNetView? nview = View(__instance);
            if (nview == null || !nview.IsValid() || __instance.GetInventory() == null || views.ContainsKey(nview))
                return;

            ZDOID id = nview.GetZDO().m_uid;
            views[nview] = __instance;
            ids[__instance] = id;
            containers[id] = __instance;
            inventories[__instance.GetInventory()] = __instance;
            ChestHandoff.Register(__instance, nview);
        }

        internal static void Forget(ZNetView __instance)
        {
            if (!views.TryGetValue(__instance, out Container chest))
                return;

            ZDOID id = ids[chest];
            views.Remove(__instance);
            ids.Remove(chest);
            inventories.Remove(chest.GetInventory());
            hashes.Remove(id);

            if (containers.TryGetValue(id, out Container current) && ReferenceEquals(current, chest))
                containers.Remove(id);
        }

        private static void ClearTracking()
        {
            views.Clear();
            ids.Clear();
            containers.Clear();
            inventories.Clear();
            hashes.Clear();
        }

        internal static void Reset()
        {
            ClearTracking();
            ChestCraftPatch.Reset();
        }
    }
}
