using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CrossModCompat
{
    internal enum HoldChange
    {
        Same,

        // Their game changed the hold the server has now
        Changed,

        // Their game still has an older hold
        Behind,
    }

    // What an update has of a hold
    internal readonly struct HoldCopy(byte[]? hold, long version, int versionAt, Vector3 rotation)
    {
        internal byte[]? Hold { get; } = hold;
        internal long Version { get; } = version;

        // Where the number is in the update, if it has one
        internal int VersionAt { get; } = versionAt;
        internal Vector3 Rotation { get; } = rotation;
    }

    // Iron Gate skipped container versioning and acks, so multiplayer chests are just last packet wins loot roulette.
    // The server counts every edit, bins stale ones, and tracks who wrote last since the game never tells them.
    // You're welcome, and fuck you, Iron Gate.
    internal static class HoldVersion
    {
        private static readonly int Key = "itemsVersion".GetStableHashCode();

        // From ZDO.ExtraDataFlags
        private const int HasConnections = 1 << 0;
        private const int HasFloats = 1 << 1;
        private const int HasPlaces = 1 << 2;
        private const int HasTurns = 1 << 3;
        private const int HasInts = 1 << 4;
        private const int HasLongs = 1 << 5;
        private const int HasStrings = 1 << 6;
        private const int HasByteArrays = 1 << 7;
        private const int HasRotation = 1 << 12;

        // Everything whose hold has changed, for as long as the server runs
        private static readonly Dictionary<ZDOID, Holders> holders = [];

        private sealed class Holders
        {
            // Who made the last change
            internal long Author { get; set; }

            // Their games have what the server has, but under this number
            internal Dictionary<long, long> Players { get; } = [];

            // What was on its way to that player when they changed it
            internal List<Sent> Sent { get; } = [];
        }

        private readonly struct Sent(long version, byte[]? hold, uint dataRevision)
        {
            internal long Version { get; } = version;
            internal byte[]? Hold { get; } = hold;
            internal uint DataRevision { get; } = dataRevision;
        }

        internal static void Forget() => holders.Clear();

        // The server's own game changes holds too
        internal static void NoticeOwnChange(ZDO zdo)
        {
            holders.Remove(zdo.m_uid);
            CountUp(zdo);
        }

        // A new box says that it's empty by not saying anything
        internal static bool Has(ZDO zdo) =>
            Hold(zdo) != null || Version(zdo) != 0L || zdo.GetBool(ZDOVars.s_addedDefaultItems);

        internal static HoldChange Compare(ZDO zdo, long player, uint dataRevision, in HoldCopy theirs)
        {
            if (IsSame(theirs.Hold, Hold(zdo)))
                return HoldChange.Same;

            if (theirs.Hold == null)
                return HoldChange.Behind;

            return theirs.Version == Version(zdo) || IsTheirOwn(zdo, player, dataRevision, theirs)
                ? HoldChange.Changed
                : HoldChange.Behind;
        }

        private static bool IsTheirOwn(ZDO zdo, long player, uint dataRevision, in HoldCopy theirs)
        {
            if (
                !holders.TryGetValue(zdo.m_uid, out Holders known)
                || !known.Players.TryGetValue(player, out long number)
            )
                return false;

            // With another number they've heard something from the server since
            if (theirs.Version != number && known.Author != player)
                return false;

            // What the server had sent them put an older hold back into their game.
            // Until that arrives they can only have put things back themselves
            foreach (Sent sent in known.Sent)
            {
                if (
                    theirs.Version == sent.Version
                    && dataRevision >= sent.DataRevision
                    && IsSame(theirs.Hold, sent.Hold)
                )
                    return false;
            }

            return true;
        }

        // The game is about to take this update as it is, and its hold isn't behind
        internal static void Follow(ZDO zdo, long player, uint dataRevision, in HoldCopy theirs, ZPackage body)
        {
            if (theirs.Hold == null)
                return;

            if (!IsSame(theirs.Hold, Hold(zdo)))
                Write(zdo, player, dataRevision, theirs);
            // Their game has what the server has
            else if (theirs.Version != Version(zdo))
                Known(zdo).Players[player] = theirs.Version;

            if (theirs.VersionAt < 0)
                return;

            // Valheim's ZDO.Deserialize is about to blindly stomp our server version right back down to whatever
            // the fuck stale garbage their shit client sent!
            // Overwrite their stale version with ours inside the fucking ZPackage buffer
            // before Iron Gate's deserializer gets its filthy cursed hands on it!
            int at = body.GetPos();
            body.SetPos(theirs.VersionAt);
            body.Write(Version(zdo));
            body.SetPos(at);
        }

        internal static void Write(ZDO zdo, long player, uint dataRevision, in HoldCopy theirs)
        {
            Holders known = Known(zdo);
            if (known.Author != player)
                known.Sent.Clear();

            // What has arrived there isn't in their game any more, because they've changed it
            known.Sent.RemoveAll(sent => sent.DataRevision <= dataRevision);

            // The server's own numbers are higher, so what it had is on its way to them
            if (dataRevision < zdo.DataRevision)
                known.Sent.Add(new Sent(Version(zdo), Hold(zdo), FirstOnItsWay(zdo, player, dataRevision)));

            known.Players.Clear();
            known.Players[player] = theirs.Version;
            known.Author = player;
            CountUp(zdo);
            ZDOExtraData.Set(zdo.m_uid, ZDOVars.s_items, theirs.Hold);
            ZDOMan.instance.SetDirtySector(zdo);
        }

        // The server can have counted on since it sent them something, and no player gets that far by themselves
        private static uint FirstOnItsWay(ZDO zdo, long player, uint dataRevision)
        {
            uint first = Math.Min(zdo.DataRevision, dataRevision + (Takeovers.Ahead / 2));
            ZDOMan.ZDOPeer? peer = Takeovers.Peer(player);
            if (peer == null || !peer.m_zdos.TryGetValue(zdo.m_uid, out ZDOMan.ZDOPeer.PeerZDOInfo sent))
                return first;

            return sent.m_dataRevision > dataRevision ? Math.Min(first, sent.m_dataRevision) : first;
        }

        private static Holders Known(ZDO zdo)
        {
            if (!holders.TryGetValue(zdo.m_uid, out Holders known))
                holders[zdo.m_uid] = known = new Holders();

            return known;
        }

        private static void CountUp(ZDO zdo) => ZDOExtraData.Set(zdo.m_uid, Key, Version(zdo) + 1L);

        internal static bool IsSame(byte[]? one, byte[]? other) =>
            ReferenceEquals(one, other) || (one != null && other != null && one.SequenceEqual(other));

        internal static byte[]? Hold(ZDO zdo) => zdo.GetByteArray(ZDOVars.s_items);

        internal static long Version(ZDO zdo) => zdo.GetLong(Key);

        // Iron Gate's ZDO.Deserialize destructively mutates live ZDOExtraData tables with zero read-only way to peek
        // at an incoming ZPackage, so we have to reimplement ZDO.Deserialize's entire binary wire parser field by
        // field just to check s_items and our version key before deciding whether to drop a stale packet.
        // The body starts where the package is now, and it's still there afterwards.
        internal static HoldCopy Read(ZPackage body)
        {
            int start = body.GetPos();
            int flags = body.ReadUShort();
            body.ReadInt();

            // In the order of ZDO.Deserialize
            Vector3 rotation = (flags & HasRotation) != 0 ? body.ReadVector3() : Vector3.zero;

            if ((flags & HasConnections) != 0)
            {
                body.ReadByte();
                body.ReadZDOID();
            }

            Skip(body, flags, HasFloats, static package => package.ReadSingle());
            Skip(body, flags, HasPlaces, static package => package.ReadVector3());
            Skip(body, flags, HasTurns, static package => package.ReadQuaternion());
            Skip(body, flags, HasInts, static package => package.ReadInt());

            long version = 0L;
            int versionAt = -1;
            for (int left = Count(body, flags, HasLongs); left > 0; left--)
            {
                int key = body.ReadInt();
                int at = body.GetPos();
                long value = body.ReadLong();

                if (key == Key)
                    (version, versionAt) = (value, at);
            }

            Skip(body, flags, HasStrings, static package => package.ReadString());

            byte[]? hold = null;
            for (int left = Count(body, flags, HasByteArrays); left > 0; left--)
            {
                int key = body.ReadInt();
                byte[] value = body.ReadByteArray();

                if (key == ZDOVars.s_items)
                    hold = value;
            }

            body.SetPos(start);
            return new HoldCopy(hold, version, versionAt, rotation);
        }

        private static void Skip<T>(ZPackage body, int flags, int kind, Func<ZPackage, T> read)
        {
            for (int left = Count(body, flags, kind); left > 0; left--)
            {
                body.ReadInt();
                read(body);
            }
        }

        private static int Count(ZPackage body, int flags, int kind) => (flags & kind) != 0 ? body.ReadNumItems() : 0;
    }
}
