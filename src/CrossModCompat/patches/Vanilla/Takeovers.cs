using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal readonly struct ZdoUpdate(ushort revision, uint contents, long owner, Vector3 position)
    {
        internal ushort Revision { get; } = revision;
        internal uint Contents { get; } = contents;
        internal long Owner { get; } = owner;
        internal Vector3 Position { get; } = position;
    }

    internal enum Arrival
    {
        // Let vanilla handle it
        Taken,

        // Take the data but keep the owner we have, ours is newer
        Contents,

        // Nothing left for vanilla to do, skip it
        Done,
    }

    // Server side of TakeoverPatch. ReleaseNearbyZDOS drops your ownership as soon as you're out of range, even for the
    // boat your portal mod is about to move. Keep that one yours unless somebody used it in between.
    internal static class Takeovers
    {
        // Owners bump DataRevision on every move and ignore anything that isn't higher, so jump way past theirs
        internal const uint Ahead = 100_000;

        // How long we remember an owner change. No loading screen takes 5 minutes
        private const float Remembered = 300f;
        private static Dictionary<ZDOID, Loss> losses = [];
        private static Dictionary<ZDOID, Loss> older = [];
        private static float nextSwap;

        private static readonly AccessTools.FieldRef<ZDO, Vector3> turned = AccessTools.FieldRefAccess<ZDO, Vector3>(
            Guard.Field(typeof(ZDO), "m_rotation", typeof(Vector3), isStatic: false)
        );

        private static readonly Func<ZDOMan, long, ZDOMan.ZDOPeer?> getPeer = AccessTools.MethodDelegate<
            Func<ZDOMan, long, ZDOMan.ZDOPeer?>
        >(Guard.Method(typeof(ZDOMan), "GetPeer", typeof(ZDOMan.ZDOPeer), typeof(long)));

        private readonly struct Loss(long player, ushort revision, long heir, bool taken)
        {
            internal long Player { get; } = player;
            internal ushort Revision { get; } = revision;
            internal long Heir { get; } = heir;

            // They claimed it themselves. ReleaseNearbyZDOS also hands stuff to whoever's standing nearby
            internal bool Taken { get; } = taken;
            internal float Time { get; } = UnityEngine.Time.time;
        }

        internal static ZDOMan.ZDOPeer? Peer(long player) => getPeer(ZDOMan.instance, player);

        internal static void Forget()
        {
            losses.Clear();
            older.Clear();
            nextSwap = 0f;
        }

        internal static void Remember(ZDO zdo, long heir, bool taken)
        {
            long owner = zdo.GetOwner();

            // Nobody used it if it only went from unowned to the server or back, so keep the real last owner
            if (IsNobodys(owner) && IsNobodys(heir) && Recall(zdo) is Loss last)
                Store(zdo, new Loss(last.Player, last.Revision, heir, taken: false));
            else
                Store(zdo, new Loss(owner, zdo.OwnerRevision, heir, taken && !IsNobodys(heir)));
        }

        private static void Store(ZDO zdo, Loss loss)
        {
            if (loss.Time >= nextSwap)
            {
                nextSwap = loss.Time + Remembered;
                (losses, older) = (older, losses);
                losses.Clear();
            }

            losses[zdo.m_uid] = loss;
        }

        // If the owner isn't who we handed it to anymore, somebody used it since and this is stale
        private static Loss? Recall(ZDO zdo)
        {
            if (!losses.TryGetValue(zdo.m_uid, out Loss loss) && !older.TryGetValue(zdo.m_uid, out loss))
                return null;

            return loss.Heir == zdo.GetOwner() && Time.time < loss.Time + Remembered ? loss : null;
        }

        internal static Arrival Take(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body)
        {
            long player = peer.m_peer.m_uid;
            bool newer = Newer(zdo.OwnerRevision, update.Revision) < 0;
            bool landed = update.Owner == player && IsNowWith(peer, zdo, update.Position);
            Loss? last = Recall(zdo);

            if (landed)
                NoticeLanding(zdo, player, last);

            // They have the right position, but the rest of their data can be older than ours
            if (landed && newer && IsNobodys(zdo.GetOwner()))
            {
                KeepEdit(zdo, player, update, body);
                return Land(peer, zdo, update, body);
            }

            bool news = update.Contents > zdo.DataRevision;
            if (news && (newer || (update.Revision == zdo.OwnerRevision && WinsTie(peer, zdo, update, landed, last))))
                return TakeAll(peer, zdo, update, body, landed);

            KeepEdit(zdo, player, update, body);

            if (newer)
                return TakeOwner(peer, zdo, update);

            if (landed && !IsFreeFor(player, zdo, update, last))
                return StayBehind(peer, zdo, update);

            // KeepEdit can bump DataRevision past this update, but the owner's position is still newer
            bool overtaken = news && update.Contents <= zdo.DataRevision && update.Owner == player;

            if (landed || (overtaken && zdo.GetOwner() == player))
                return Land(peer, zdo, update, body);

            return TakeOldNews(peer, zdo, update, last);
        }

        // We gave it to them and it landed with them, so mark it taken or the last owner could claim it back
        private static void NoticeLanding(ZDO zdo, long player, in Loss? last)
        {
            if (zdo.GetOwner() == player && last is Loss loss)
                Store(zdo, new Loss(loss.Player, loss.Revision, player, taken: true));
        }

        // Same OwnerRevision on both sides, so whoever moved it last wins
        private static bool WinsTie(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, bool landed, in Loss? last)
        {
            long player = peer.m_peer.m_uid;
            long owner = zdo.GetOwner();

            if (owner == player || landed)
                return owner == player;

            if (!IsNobodys(owner))
                return !IsNobodys(update.Owner);

            return !IsFor(player, update, last) || IsNear(peer, zdo);
        }

        // Theirs, or the last owner handed it to another peer
        private static bool IsFor(long player, in ZdoUpdate update, in Loss? last) =>
            update.Owner == player || (last?.Player == player && !IsNobodys(update.Owner));

        // Both sides claimed it at once. If the server released it since, our OwnerRevision is one ahead
        private static bool IsTied(long player, ZDO zdo, in ZdoUpdate update, in Loss? last) =>
            update.Revision == zdo.OwnerRevision
            || (
                update.Owner == player
                && IsNobodys(zdo.GetOwner())
                && last is Loss loss
                && update.Revision == (ushort)(loss.Revision + 1)
            );

        private static Arrival TakeOldNews(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, in Loss? last)
        {
            long player = peer.m_peer.m_uid;
            if (IsNobodys(zdo.GetOwner()) && IsTied(player, zdo, update, last) && IsFor(player, update, last))
            {
                if (IsNear(peer, zdo))
                    return Give(peer, zdo, update);

                // Still on the loading screen, so it's only theirs once it lands with them.
                // If their client hears about the new owner now, it leaves it behind
                Overrule(zdo, update);
                return Arrival.Done;
            }

            if (update.Contents > zdo.DataRevision)
                return Arrival.Contents;

            // Clients ignore updates unless OwnerRevision or DataRevision went up
            if (
                update.Contents == zdo.DataRevision
                && update.Revision == zdo.OwnerRevision
                && update.Owner != zdo.GetOwner()
            )
            {
                zdo.DataRevision++;
                ZDOMan.instance.SetDirtySector(zdo);
            }

            return Arrival.Done;
        }

        // Vanilla is about to take the whole update, so sort out the chest contents first
        private static Arrival TakeAll(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body, bool landed)
        {
            if (HoldVersion.Has(zdo))
            {
                long player = peer.m_peer.m_uid;
                HoldCopy theirs = HoldVersion.Read(body);

                // Their chest contents are older than ours, so resend everything instead of taking the update
                if (HoldVersion.Compare(zdo, player, update.Contents, theirs) == HoldChange.Behind)
                    return landed ? Land(peer, zdo, update, body) : Give(peer, zdo, update);

                HoldVersion.Follow(zdo, player, update.Contents, theirs, body);
            }

            if (update.Owner != zdo.GetOwner())
                Remember(zdo, update.Owner, taken: true);

            return Arrival.Taken;
        }

        // Our data isn't older, so vanilla only takes the owner. It can't handle a wrapped OwnerRevision, so we do
        private static Arrival TakeOwner(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update)
        {
            if (update.Revision < zdo.OwnerRevision)
                return Give(peer, zdo, update);

            if (update.Owner != zdo.GetOwner())
                Remember(zdo, update.Owner, taken: true);

            return Arrival.Taken;
        }

        // Vanilla skips the data when our DataRevision is higher, and we skip it when another peer has the chest by
        // now. If they edited the same contents we have, the edit still counts
        private static void KeepEdit(ZDO zdo, long player, in ZdoUpdate update, ZPackage body)
        {
            if (!HoldVersion.Has(zdo))
                return;

            HoldCopy theirs = HoldVersion.Read(body);
            switch (HoldVersion.Compare(zdo, player, update.Contents, theirs))
            {
                case HoldChange.Same:
                    HoldVersion.Follow(zdo, player, update.Contents, theirs, body);
                    break;
                case HoldChange.Behind:
                    Overrule(zdo, update);
                    break;
                case HoldChange.Changed:
                    HoldVersion.Write(zdo, player, update.Contents, theirs);
                    Outrank(zdo, update);
                    ChestRegistry.Show(zdo, had: null);

                    // The owner keeps bumping DataRevision until they get this, so don't wait
                    ZDOMan.instance.ForceSendZDO(zdo.GetOwner(), zdo.m_uid);
                    break;
            }
        }

        // Bump DataRevision far enough that every client takes our data over its own
        private static void Outrank(ZDO zdo, in ZdoUpdate update)
        {
            zdo.DataRevision = Math.Max(update.Contents, zdo.DataRevision) + Ahead;
            ZDOMan.instance.SetDirtySector(zdo);
        }

        // Clients skip anything that isn't newer than their own data, so get ahead of this update
        private static void Overrule(ZDO zdo, in ZdoUpdate update)
        {
            if (update.Contents >= zdo.DataRevision)
                Outrank(zdo, update);
        }

        // Take the owner from the update, then send them our data
        private static Arrival Give(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update)
        {
            if (update.Owner != zdo.GetOwner())
                Remember(zdo, update.Owner, taken: true);

            zdo.SetOwnerInternal(update.Owner);
            zdo.OwnerRevision = update.Revision;
            Outrank(zdo, update);
            peer.ForceSendZDO(zdo.m_uid);
            return Arrival.Done;
        }

        // A dedicated server owning it counts as unowned, but a host is an actual player who can want the boat too
        private static bool IsNobodys(long owner) =>
            owner == 0L || (ZNet.instance.IsDedicated() && owner == ZNet.GetUID());

        private static bool IsNear(ZDOMan.ZDOPeer peer, ZDO zdo) =>
            ZNetScene.InActiveArea(zdo.GetPosition(), peer.m_peer.GetRefPos());

        // Only stuff that moved with them: our position is out of their range, theirs is right next to them
        private static bool IsNowWith(ZDOMan.ZDOPeer peer, ZDO zdo, Vector3 position) =>
            !IsNear(peer, zdo) && ZNetScene.InActiveArea(position, peer.m_peer.GetRefPos());

        private static Arrival Land(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body)
        {
            long player = peer.m_peer.m_uid;
            Vector3 rotation = HoldVersion.Read(body).Rotation;

            // OwnerRevision and DataRevision both have to go up, or other clients keep the old position and owner
            if (Newer(zdo.OwnerRevision, update.Revision) < 0)
                zdo.OwnerRevision = update.Revision;

            if (zdo.GetOwner() != player)
                Remember(zdo, player, taken: true);

            // Somebody at the old spot can have emptied the chest or hurt the animal while they were loading, and their
            // client doesn't know yet. So only take the position and rotation, and resend the rest
            zdo.OwnerRevision++;
            Outrank(zdo, update);
            zdo.SetOwnerInternal(player);
            zdo.InternalSetPosition(update.Position);
            turned(zdo) = rotation;
            peer.m_zdos[zdo.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(update.Contents, update.Revision, Time.time);
            peer.ForceSendZDO(zdo.m_uid);
            return Arrival.Done;
        }

        private static bool IsFreeFor(long player, ZDO zdo, in ZdoUpdate update, in Loss? last)
        {
            if (zdo.GetOwner() == player)
                return true;

            if (last is not Loss loss || zdo.GetInt(ZDOVars.s_inUse) == 1)
                return false;

            if (IsTied(player, zdo, update, last))
                return IsNobodys(zdo.GetOwner());

            return loss.Player == player && loss.Revision == update.Revision && !loss.Taken && !IsSteered(zdo);
        }

        // Servers that simulate the world make whoever's steering a boat its owner
        private static bool IsSteered(ZDO zdo)
        {
            long user = zdo.GetLong(ZDOVars.s_user, 0L);
            Player? driver = user != 0L ? Player.GetPlayer(user) : null;
            return driver != null && driver.GetOwner() == zdo.GetOwner();
        }

        // Their client shows it next to them but it never left. Destroy their copy, they'll get ours once they're near
        // it. Chests can have edits they haven't sent yet, so those have to stay
        private static Arrival StayBehind(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update)
        {
            if (HoldVersion.Has(zdo))
            {
                Outrank(zdo, update);
                peer.ForceSendZDO(zdo.m_uid);
                return Arrival.Done;
            }

            var dropped = new ZPackage();
            dropped.Write(1);
            dropped.Write(zdo.m_uid);
            ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_peer.m_uid, "DestroyZDO", dropped);
            peer.m_zdos.Remove(zdo.m_uid);
            return Arrival.Done;
        }

        // OwnerRevision is a ushort and wraps after 65535
        internal static int Newer(ushort revision, ushort than) => (short)(revision - than);
    }
}
