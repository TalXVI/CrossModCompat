using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // Terrain edits go to the zone owner by RPC. If that peer just left, vanilla drops it and your hoe does nothing.
    // Have the server send it to a peer that's still there.
    internal static class GroundDeliveryPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Terrain.Delivery",
            applied: "digging and leveling still work right after another player leaves."
        );

        private static readonly int change = "RPC_ApplyOperation".GetStableHashCode();

        internal sealed class Members
        {
            internal required Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData> Send { get; init; }
            internal required Action<ZRoutedRpc, ZRoutedRpc.RoutedRPCData> Handle { get; init; }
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
            };

            Group.Prefix(send, PassOn);
            Group.Prefix(handle, SendAway);
        }

        private static MethodInfo Routing(string name) =>
            Guard.Method(typeof(ZRoutedRpc), name, typeof(void), typeof(ZRoutedRpc.RoutedRPCData));

        // Edits on their way to another peer
        private static void PassOn(ZRoutedRpc __instance, ZRoutedRpc.RoutedRPCData rpcData)
        {
            if (rpcData.m_methodHash != change || !Group.Active(out Members? m) || !ZNet.instance.IsServer())
                return;

            // Zones without an owner broadcast, and the server already handled that one itself
            bool isForAll = rpcData.m_targetPeerID == 0;
            rpcData.m_targetPeerID = FindOwner(rpcData);

            if (rpcData.m_targetPeerID == ZDOMan.GetSessionID() && !isForAll)
                m.Handle(__instance, rpcData);
        }

        // Edits that arrived here
        private static void SendAway(ZRoutedRpc __instance, ZRoutedRpc.RoutedRPCData data)
        {
            if (data.m_methodHash != change || !Group.Active(out Members? m))
                return;

            if (!ZNet.instance.IsServer())
            {
                TakeZone(data);
                return;
            }

            long target = data.m_targetPeerID;
            long owner = FindOwner(data);

            if (target == 0 || owner == ZDOMan.GetSessionID())
                return;

            // Put the target back or vanilla routes it a second time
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

        // The server only sends us these for zones we own, but the edit can beat the ownership update here.
        // Leave broadcasts alone, the server still has to pick an owner for those
        private static void TakeZone(ZRoutedRpc.RoutedRPCData data)
        {
            long me = ZDOMan.GetSessionID();
            ZDO? zone = ZDOMan.instance.GetZDO(data.m_targetZDO);

            if (data.m_targetPeerID == me && zone != null && IsThere(zone, me))
                zone.SetOwner(me);
        }
    }
}
