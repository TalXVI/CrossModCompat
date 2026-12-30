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
        // The game takes it the way it always does
        Taken,

        // Only the contents, the server knows the owner better
        Contents,

        // Whatever counts of it is in already
        Done,
    }

    // What the server makes of an update about something it knows. It gives away what you own as soon as you're far
    // from it, even the boat your game is about to put down on the other side. That one stays yours unless somebody
    // used it.
    internal static class Takeovers
    {
        // A game counts every move until it hears back, and ignores contents with a lower number than its own
        internal const uint Ahead = 100_000;

        // From ZDO.ExtraDataFlags
        private const int HasRotation = 1 << 12;

        // The last change of owner of everything. Loading never takes 5 minutes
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

            // They wanted it themselves. The server also gives things to people who only stand nearby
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

            // From nobody to the server or back, nobody has used it in between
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

        // With another owner than the one who got it then, somebody else has used it since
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

            // Their game knows the place, but the rest of it can be older than what the server has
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

            // The server had something else in the hold and is further now, but they've moved it since
            bool overtaken = news && update.Contents <= zdo.DataRevision && update.Owner == player;

            if (landed || (overtaken && zdo.GetOwner() == player))
                return Land(peer, zdo, update, body);

            return TakeOldNews(peer, zdo, update, last);
        }

        // The server had given it to them, and now they've come out with it. Nobody gets it back after that
        private static void NoticeLanding(ZDO zdo, long player, in Loss? last)
        {
            if (zdo.GetOwner() == player && last is Loss loss)
                Store(zdo, new Loss(loss.Player, loss.Revision, player, taken: true));
        }

        // Both count the same owners, and this one has moved it last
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

        // Theirs, or somebody else's because they said so
        private static bool IsFor(long player, in ZdoUpdate update, in Loss? last) =>
            update.Owner == player || (last?.Player == player && !IsNobodys(update.Owner));

        // Both took it at the same moment. The server can have passed it on to nobody since, and that counts one more owner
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

                // They're on the loading screen. It's only theirs when it comes out with them. If their game heard of the new
                // owner now, it would leave it behind
                Overrule(zdo, update);
                return Arrival.Done;
            }

            if (update.Contents > zdo.DataRevision)
                return Arrival.Contents;

            // Their game only goes along with a higher number for the owner or the contents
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

        // The game is about to take all of this update
        private static Arrival TakeAll(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body, bool landed)
        {
            if (HoldVersion.Has(zdo))
            {
                long player = peer.m_peer.m_uid;
                HoldCopy theirs = HoldVersion.Read(body);

                // Their hold is older than the server's, so they get everything from the server instead
                if (HoldVersion.Compare(zdo, player, update.Contents, theirs) == HoldChange.Behind)
                    return landed ? Land(peer, zdo, update, body) : Give(peer, zdo, update);

                HoldVersion.Follow(zdo, player, update.Contents, theirs, body);
            }

            if (update.Owner != zdo.GetOwner())
                Remember(zdo, update.Owner, taken: true);

            return Arrival.Taken;
        }

        // The server is further with the rest, so the game only takes the owner. But not when the count has started over
        private static Arrival TakeOwner(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update)
        {
            if (update.Revision < zdo.OwnerRevision)
                return Give(peer, zdo, update);

            if (update.Owner != zdo.GetOwner())
                Remember(zdo, update.Owner, taken: true);

            return Arrival.Taken;
        }

        // The game skips what's in an update when the server is further with anything else, or when somebody else has it by
        // now. A change to the hold the server has still counts, whoever made it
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
                    OpenHoldPatch.Show(zdo, had: null);

                    // The owner counts on by themselves until they hear of this
                    ZDOMan.instance.ForceSendZDO(zdo.GetOwner(), zdo.m_uid);
                    break;
            }
        }

        // From here on everybody takes the server's contents, whatever they have themselves
        private static void Outrank(ZDO zdo, in ZdoUpdate update)
        {
            zdo.DataRevision = Math.Max(update.Contents, zdo.DataRevision) + Ahead;
            ZDOMan.instance.SetDirtySector(zdo);
        }

        // Or their game would never hear that it's different
        private static void Overrule(ZDO zdo, in ZdoUpdate update)
        {
            if (update.Contents >= zdo.DataRevision)
                Outrank(zdo, update);
        }

        // It's theirs now, with everything the server has of it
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

        // On a hosted world the server is somebody playing, and they can want the boat too
        private static bool IsNobodys(long owner) =>
            owner == 0L || (ZNet.instance.IsDedicated() && owner == ZNet.GetUID());

        private static bool IsNear(ZDOMan.ZDOPeer peer, ZDO zdo) =>
            ZNetScene.InActiveArea(zdo.GetPosition(), peer.m_peer.GetRefPos());

        // Only what the server gave away because they left, and what's with them now
        private static bool IsNowWith(ZDOMan.ZDOPeer peer, ZDO zdo, Vector3 position) =>
            !IsNear(peer, zdo) && ZNetScene.InActiveArea(position, peer.m_peer.GetRefPos());

        private static Arrival Land(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body)
        {
            long player = peer.m_peer.m_uid;

            // Both numbers have to pass the server's, or the other players keep the old place and owner
            if (Newer(zdo.OwnerRevision, update.Revision) < 0)
                zdo.OwnerRevision = update.Revision;

            if (zdo.GetOwner() != player)
                Remember(zdo, player, taken: true);

            // Somebody at the old place can have emptied the hold or hurt the animal while they were loading, and their game
            // doesn't know. So only take the place, and tell them the rest
            zdo.OwnerRevision++;
            Outrank(zdo, update);
            zdo.SetOwnerInternal(player);
            zdo.InternalSetPosition(update.Position);
            turned(zdo) = Rotation(body);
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

        // Servers that simulate the world give a boat to whoever steers it
        private static bool IsSteered(ZDO zdo)
        {
            long user = zdo.GetLong(ZDOVars.s_user, 0L);
            Player? driver = user != 0L ? Player.GetPlayer(user) : null;
            return driver != null && driver.GetOwner() == zdo.GetOwner();
        }

        private static Vector3 Rotation(ZPackage body)
        {
            int start = body.GetPos();
            int flags = body.ReadUShort();
            body.ReadInt();
            Vector3 rotation = (flags & HasRotation) != 0 ? body.ReadVector3() : Vector3.zero;
            body.SetPos(start);
            return rotation;
        }

        // Their game shows it next to them, but it never left. Have them drop it, and they get the server's when they're
        // near it. The hold can have something in it that they haven't sent yet, so that one has to stay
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

        // The number starts over after 65535
        internal static int Newer(ushort revision, ushort than) => (short)(revision - than);
    }
}
