using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // Every change to the ground goes to whoever owns the zone. If they've just left, the game drops it,
    // so you swing your hoe and nothing happens. Have the server pass it on to somebody who's still there.
    internal static class GroundDeliveryPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Terrain.Delivery");

        private static readonly int change = "RPC_ApplyOperation".GetStableHashCode();

        internal sealed class Members
        {
            internal required Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData> Send { get; init; }
            internal required Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData> Handle { get; init; }
            internal required AccessTools.FieldRef<TerrainComp, ZNetView> View { get; init; }
        }

        internal static void Prepare()
        {
            if (Group.Installed)
                return;

            Guard.Build(typeof(ZRoutedRpc).Assembly, ExpectedBuilds.ValheimAllRoles);
            MethodInfo send = Routing("RouteRPC");
            MethodInfo handle = Routing("HandleRoutedRPC");

            Group.State = new Members
            {
                Send = AccessTools.MethodDelegate<Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData>>(send),
                Handle = AccessTools.MethodDelegate<Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData>>(handle),
                View = AccessTools.FieldRefAccess<TerrainComp, ZNetView>(
                    Guard.Field(typeof(TerrainComp), "m_nview", typeof(ZNetView))
                ),
            };

            Group.Prefix(send, PassOn);
            Group.Prefix(handle, SendAway);
            Group.Prefix(
                Guard.Method(typeof(TerrainComp), "RPC_ApplyOperation", typeof(void), typeof(long), typeof(ZPackage)),
                TakeZone,
                Priority.First
            );
        }

        internal static void Verify() =>
            Group.Confirm("digging and leveling still works right after another player leaves.");

        private static MethodInfo Routing(string name) =>
            Guard.Method(typeof(ZRoutedRpc), name, typeof(void), typeof(ZRoutedRpc.RoutedRPCData));

        // For another player
        private static void PassOn(ZRoutedRpc __instance, ZRoutedRpc.RoutedRPCData rpcData)
        {
            if (rpcData.m_methodHash != change || !Group.Active(out Members? m) || !ZNet.instance.IsServer())
                return;

            // Zones without an owner send theirs to everybody, and then the server has already looked at it
            bool isForAll = rpcData.m_targetPeerID == 0;
            rpcData.m_targetPeerID = FindOwner(rpcData);

            if (rpcData.m_targetPeerID == ZDOMan.GetSessionID() && !isForAll)
                m.Handle(__instance, rpcData);
        }

        // For the server itself
        private static void SendAway(ZRoutedRpc __instance, ZRoutedRpc.RoutedRPCData data)
        {
            if (data.m_methodHash != change || !Group.Active(out Members? m) || !ZNet.instance.IsServer())
                return;

            long target = data.m_targetPeerID;
            long owner = FindOwner(data);

            if (target == 0 || owner == ZDOMan.GetSessionID())
                return;

            // Put it back after, or the game sends it once more
            data.m_targetPeerID = owner;
            m.Send(__instance, data);
            data.m_targetPeerID = target;
        }

        private static long FindOwner(ZRoutedRpc.RoutedRPCData data)
        {
            ZDO? zone = ZDOMan.instance.GetZDO(data.m_targetZDO);
            if (zone == null)
                return data.m_targetPeerID;

            if (!IsThere(zone, zone.GetOwner()))
                zone.SetOwner(IsThere(zone, ZDOMan.GetSessionID()) ? ZDOMan.GetSessionID() : data.m_senderPeerID);

            return zone.GetOwner();
        }

        private static bool IsThere(ZDO zone, long owner)
        {
            if (owner == ZDOMan.GetSessionID())
                return ZNetScene.instance.FindInstance(zone) != null;

            ZNetPeer? peer = ZNet.instance.GetPeer(owner);
            return peer != null && peer.IsReady() && ZNetScene.InActiveArea(zone.GetPosition(), peer.GetRefPos());
        }

        // The server only sends you these when the zone is yours, but this can get here before you hear that it is
        private static void TakeZone(TerrainComp __instance)
        {
            if (Group.Active(out Members? m) && !ZNet.instance.IsServer())
                m.View(__instance).ClaimOwnership();
        }
    }
}
