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
        internal static readonly PatchGroup Group = new PatchGroup("Chests.Registry", clearState: ClearTracking);

        private static readonly Dictionary<ZNetView, Container> views = new Dictionary<ZNetView, Container>(
            ReferenceComparer<ZNetView>.Instance
        );

        private static readonly Dictionary<Container, ZDOID> ids = new Dictionary<Container, ZDOID>(
            ReferenceComparer<Container>.Instance
        );

        private static readonly Dictionary<ZDOID, Container> containers = [];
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

        internal static ZNetView? View(Container? chest) => chest == null ? null : ContainerAccess.View(chest);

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

        internal static Container[] Containers => containers.Values.Where(chest => LiveZdo(chest) != null).ToArray();

        internal static void Refresh(Container chest)
        {
            ZNetView? nview = View(chest);
            if (nview != null && nview.IsValid())
                ContainerAccess.Load(chest);
        }

        // The server has something else in it than what was here.
        // Closed boxes too, mods build and stack out of those and the game only looks once a second
        internal static void Show(ZDO zdo, byte[]? had)
        {
            if (HoldVersion.IsSame(had, HoldVersion.Hold(zdo)))
                return;

            Container? chest = Find(zdo.m_uid);
            if (chest == null)
                return;

            bool used = ContainerAccess.InUse(chest);
            uint revision = LoadedRevision(chest);
            ContainerAccess.InUse(chest) = false;
            ContainerAccess.Load(chest);
            ContainerAccess.InUse(chest) = used;

            // The game still has to see that something changed. That's when it closes the lid and removes empty crates
            if (!used)
                SetLoadedRevision(chest, revision);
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
            ChestHandoff.Register(__instance, nview);
        }

        internal static void Forget(ZNetView __instance)
        {
            if (!views.TryGetValue(__instance, out Container chest))
                return;

            ZDOID id = ids[chest];
            views.Remove(__instance);
            ids.Remove(chest);
            hashes.Remove(id);

            if (containers.TryGetValue(id, out Container current) && ReferenceEquals(current, chest))
                containers.Remove(id);
        }

        private static void ClearTracking()
        {
            views.Clear();
            ids.Clear();
            containers.Clear();
            hashes.Clear();
        }

        internal static void Reset()
        {
            ClearTracking();
            ChestCraftPatch.Reset();
        }
    }
}
