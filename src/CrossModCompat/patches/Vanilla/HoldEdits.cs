using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // What you did with boxes and holds. The server doesn't tell you that it heard of it, and what it sends you in the
    // meantime still has the old contents, or only the first of two things you did
    internal static class HoldEdits
    {
        private const int Most = 32;

        // Every answer is here by then
        private const float Patience = 60f;

        private static readonly Dictionary<ZDOID, Edits> edits = [];
        private static float nextSweep;

        private static readonly AccessTools.FieldRef<ZDOMan, List<ZDOMan.ZDOPeer>> peers = AccessTools.FieldRefAccess<
            ZDOMan,
            List<ZDOMan.ZDOPeer>
        >(Guard.Field(typeof(ZDOMan), "m_peers", typeof(List<ZDOMan.ZDOPeer>), isStatic: false));

        // Not the one in ContainerAccess, that would drag the chest members in too
        private static readonly Action<ZDO> increaseRevision = AccessTools.MethodDelegate<Action<ZDO>>(
            Guard.Method(typeof(ZDO), "IncreaseDataRevision", typeof(void))
        );

        private sealed class Edits(byte[]? start, long version)
        {
            // What the server had when you started
            internal byte[]? Start { get; set; } = start;
            internal long Version { get; set; } = version;

            // What you've sent since then, and the last one could still be waiting
            internal List<byte[]> Since { get; } = [];
            internal byte[] Latest => Since[Since.Count - 1];
            internal uint Revision { get; set; }
            internal float Time { get; set; }
        }

        internal static void Forget()
        {
            edits.Clear();
            nextSweep = 0f;
        }

        internal static void Note(ZDO zdo, byte[] contents)
        {
            if (Time.time >= nextSweep)
                Sweep();

            Edits? known = Find(zdo);
            if (known == null)
                edits[zdo.m_uid] = known = new Edits(HoldVersion.Hold(zdo), HoldVersion.Version(zdo));
            else if (!IsSent(zdo, known))
                known.Since.RemoveAt(known.Since.Count - 1);
            else if (known.Since.Count == Most)
                known.Since.RemoveAt(0);

            known.Since.Add(contents);
            known.Revision = zdo.DataRevision + 1;
            known.Time = Time.time;
        }

        // After a break you start from what you did last. You never heard which number the server gave it, so keep it
        private static void Sweep()
        {
            nextSweep = Time.time + Patience;

            foreach ((ZDOID id, Edits known) in edits.Select(entry => (entry.Key, entry.Value)).ToArray())
            {
                if (ZDOMan.instance.GetZDO(id) is not { } zdo || Find(zdo) == null)
                {
                    edits.Remove(id);
                }
                else if (Time.time >= known.Time + Patience)
                {
                    known.Start = known.Latest;
                    known.Since.RemoveRange(0, known.Since.Count - 1);
                }
            }
        }

        private static bool IsSent(ZDO zdo, Edits known) =>
            peers(ZDOMan.instance)
                .Exists(server =>
                    server.m_zdos.TryGetValue(zdo.m_uid, out ZDOMan.ZDOPeer.PeerZDOInfo sent)
                    && sent.m_dataRevision >= known.Revision
                );

        private static Edits? Find(ZDO zdo) =>
            edits.TryGetValue(zdo.m_uid, out Edits known)
            && known.Version == HoldVersion.Version(zdo)
            && HoldVersion.IsSame(known.Latest, HoldVersion.Hold(zdo))
                ? known
                : null;

        // Your contents, when the ones that are coming in are only from before you were done
        internal static byte[]? Newer(ZDO zdo, ZPackage body)
        {
            if (Find(zdo) is not Edits known)
                return null;

            HoldCopy theirs = HoldVersion.Read(body);
            byte[]? hold = theirs.Hold;
            bool isStart = theirs.Version == known.Version && HoldVersion.IsSame(hold, known.Start);
            int heard = known.Since.FindLastIndex(edit => HoldVersion.IsSame(edit, hold));
            int last = known.Since.Count - 1;

            if (isStart && (heard < 0 || last > 0))
                return known.Latest;

            if (heard < 0 || heard == last || theirs.Version < known.Version)
            {
                edits.Remove(zdo.m_uid);
                return null;
            }

            known.Since.RemoveRange(0, heard + 1);
            known.Start = hold;
            known.Version = theirs.Version;
            return known.Latest;
        }

        // The game only sends what has a higher number than what it just got
        internal static void SendAgain(ZDO zdo, byte[] contents)
        {
            ZDOExtraData.Set(zdo.m_uid, ZDOVars.s_items, contents);
            increaseRevision(zdo);
            edits[zdo.m_uid].Revision = zdo.DataRevision;
        }

        // Somebody else gets it, and the game is about to replace what you did last with what the server has
        internal static void SendLast(ZDO zdo, ZDOMan.ZDOPeer server)
        {
            if (Find(zdo) == null || !server.ShouldSend(zdo))
                return;

            var contents = new ZPackage();
            zdo.Serialize(contents);
            var update = new ZPackage();
            update.Write(0);
            update.Write(zdo.m_uid);
            update.Write(zdo.OwnerRevision);
            update.Write(zdo.DataRevision);
            update.Write(zdo.GetOwner());
            update.Write(zdo.GetPosition());
            update.Write(contents);
            update.Write(ZDOID.None);
            server.m_peer.m_rpc.Invoke("ZDOData", update);
        }
    }
}
