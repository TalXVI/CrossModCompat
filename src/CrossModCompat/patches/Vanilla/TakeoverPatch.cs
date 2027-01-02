using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Vanilla takes the owner along with any higher DataRevision, even if the OwnerRevision is older. So one late
    // update undoes a takeover, and whatever a portal mod moved gets left behind. Takeovers is the server side,
    // HoldVersion and HoldEdits keep the chest contents right.
    internal static class TakeoverPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "Network.Takeovers",
            clearState: Forget,
            applied: "animals and boats that mods bring through portals stay with you."
        );

        private static readonly MethodInfo create = Guard.Method(
            typeof(ZDOMan),
            "CreateNewZDO",
            typeof(ZDO),
            typeof(ZDOID),
            typeof(Vector3),
            typeof(int)
        );

        private static readonly MethodInfo find = Guard.Method(
            typeof(ZDOMan),
            "FindPeer",
            typeof(ZDOMan.ZDOPeer),
            typeof(ZRpc)
        );

        private static readonly MethodInfo get = Guard.Method(typeof(ZDOMan), "GetZDO", typeof(ZDO), typeof(ZDOID));
        private static readonly MethodInfo readRevision = Guard.Method(typeof(ZPackage), "ReadUShort", typeof(ushort));
        private static readonly MethodInfo readContents = Guard.Method(typeof(ZPackage), "ReadUInt", typeof(uint));
        private static readonly MethodInfo readOwner = Guard.Method(typeof(ZPackage), "ReadLong", typeof(long));

        private static readonly MethodInfo readPosition = Guard.Method(
            typeof(ZPackage),
            "ReadVector3",
            typeof(Vector3)
        );

        private static readonly MethodInfo readBody = Guard.Method(
            typeof(ZPackage),
            "ReadPackage",
            typeof(void),
            typeof(ZPackage).MakeByRefType()
        );

        private static readonly MethodInfo deserialize = Guard.Method(
            typeof(ZDO),
            "Deserialize",
            typeof(void),
            typeof(ZPackage)
        );

        private static readonly Action<ZDOMan, ZDO, int> addIfPortal = AccessTools.MethodDelegate<
            Action<ZDOMan, ZDO, int>
        >(Guard.Method(typeof(ZDOMan), "AddIfPortal", typeof(void), typeof(ZDO), typeof(int)));

        private static readonly AccessTools.FieldRef<Player, bool> traveling = AccessTools.FieldRefAccess<Player, bool>(
            Guard.Field(typeof(Player), "m_teleporting", typeof(bool), isStatic: false)
        );

        private static readonly AccessTools.FieldRef<Player, float> sinceTrip = AccessTools.FieldRefAccess<
            Player,
            float
        >(Guard.Field(typeof(Player), "m_teleportCooldown", typeof(float), isStatic: false));

        private static readonly MethodInfo judge = AccessTools.DeclaredMethod(typeof(TakeoverPatch), nameof(Judge));

        private static readonly MethodInfo takeContents = AccessTools.DeclaredMethod(
            typeof(TakeoverPatch),
            nameof(TakeContents)
        );

        // Owner and s_items from before the update we're reading
        private static long whose;
        private static byte[]? had;

        // True during ReleaseZDOS, where the server hands out owners without anyone asking
        private static bool sweeping;

        // Portal mods move the host's boat within this many seconds after they come out
        private const float Patience = 5f;

        // Server ID once the player list shows there's no host playing on it
        private static long quiet;

        internal static void Prepare()
        {
            if (Group.Installed)
                return;

            Guard.Build(typeof(ZDOMan).Assembly, ExpectedBuilds.ValheimAllRoles);
            Forget();
            Group.Transpiler(
                Guard.Method(typeof(ZDOMan), "RPC_ZDOData", typeof(void), typeof(ZRpc), typeof(ZPackage)),
                Rewrite
            );
            Group.Prefix(Guard.Method(typeof(ZDO), "SetOwner", typeof(void), typeof(long)), Change);
            Group.Prefix(Guard.Method(typeof(ZDO), "Set", typeof(void), typeof(int), typeof(byte[])), ChangeHold);
            MethodInfo sweep = Guard.Method(typeof(ZDOMan), "ReleaseZDOS", typeof(void), typeof(float));
            Group.Prefix(sweep, BeginSweep, Priority.First);
            Group.Finalizer(sweep, EndSweep);
            Group.Postfix(Guard.Method(typeof(ZNet), "Shutdown", typeof(void), typeof(bool)), Forget);
            Group.Prefix(
                Guard.Method(typeof(Container), "RPC_RequestOpen", typeof(void), typeof(long), typeof(long)),
                KeepForTheTrip
            );
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ZDOMan.RPC_ZDOData changed",
                code =>
                {
                    int start = Unique(code, i => code[i].Calls(create));
                    int read = Unique(code, i => code[i].Calls(readPosition));
                    int found = Unique(code, i => i > read && i < start && code[i].Calls(get));
                    if (read < 0 || found < 0)
                        return false;

                    // RPC_ZDOData has the whole header stored in locals by now
                    int[] locals = new[] { find, readOwner, readPosition, readRevision, readContents }
                        .Select(source => Unique(code, i => code[i].Calls(source)))
                        .Append(found)
                        .Select(call => call < 0 ? -1 : StoredIn(code[call + 1]))
                        .ToArray();

                    int body = Unique(code, i => i > read && Sequence(code, i, Is(OpCodes.Ldloca_S), Calls(readBody)));
                    if (locals.Contains(-1) || body < 0)
                        return false;

                    int taken = Unique(code, i => i > start && code[i].Calls(deserialize));
                    if (taken < 0)
                        return false;

                    code[taken].opcode = OpCodes.Call;
                    code[taken].operand = takeContents;

                    code.InsertRange(
                        found + 2,
                        [
                            Local(OpCodes.Ldloc_S, locals[5]),
                            Local(OpCodes.Ldloc_S, locals[0]),
                            Local(OpCodes.Ldloc_S, locals[1]),
                            Local(OpCodes.Ldloc_S, locals[2]),
                            new CodeInstruction(OpCodes.Ldloc_S, code[body].operand),
                            Local(OpCodes.Ldloca_S, locals[3]),
                            Local(OpCodes.Ldloca_S, locals[4]),
                            new CodeInstruction(OpCodes.Call, judge),
                        ]
                    );
                    return true;
                }
            );

        private static CodeInstruction Local(OpCode load, int index) => new CodeInstruction(load, (byte)index);

        private static bool Change(ZDO __instance, long uid)
        {
            if (!Group.Enabled || __instance.GetOwner() == uid)
                return true;

            if (IsWithTheHost(__instance))
                return false;

            // Clients only take a higher OwnerRevision and this one's about to wrap to 0, so bump DataRevision too
            if (__instance.OwnerRevision == ushort.MaxValue)
                __instance.DataRevision++;

            // On a hosted world this can be the host grabbing it
            if (ZNet.instance.IsServer())
                Takeovers.Remember(__instance, uid, taken: !sweeping && !ZNet.instance.IsDedicated());

            return true;
        }

        // Your boat stays at the dock for a moment after you walk into a portal with it. If another peer gets the chest
        // now, the boat stays there. The server can request it too
        private static bool KeepForTheTrip(Container __instance, long __0)
        {
            Player you = Player.m_localPlayer;
            if (!Group.Enabled || !you || !traveling(you))
                return true;

            ZNetView? view = ChestRegistry.View(__instance);
            if (view == null || !view.IsValid() || !view.IsOwner() || !ComesAlong(view.GetZDO()))
                return true;

            view.InvokeRPC(__0, "RPC_OpenResponse", false);
            return false;
        }

        private static void ChangeHold(ZDO __instance, int __0, byte[] __1)
        {
            if (!Group.Enabled || __0 != ZDOVars.s_items || HoldVersion.IsSame(__1, HoldVersion.Hold(__instance)))
                return;

            if (ZNet.instance.IsServer())
                HoldVersion.NoticeOwnChange(__instance);
            else
                HoldEdits.Note(__instance, __1);
        }

        private static void BeginSweep() => sweeping = true;

        private static void EndSweep() => sweeping = false;

        // There's no landing update for the host's own boat, so if ReleaseZDOS gives it away while they load, it stays
        // behind. Their portal mod moves it right after they come out, so hold on to it until then
        private static bool IsWithTheHost(ZDO zdo)
        {
            Player host = Player.m_localPlayer;
            if (!sweeping || !zdo.IsOwner() || !host)
                return false;

            return (traveling(host) || sinceTrip(host) < Patience) && IsLeftBehind(zdo) && ComesAlong(zdo);
        }

        private static bool IsLeftBehind(ZDO zdo) =>
            !ZNetScene.instance.FindInstance(zdo)
            || !ZNetScene.InActiveArea(zdo.GetPosition(), ZNet.instance.GetReferencePosition());

        private static bool ComesAlong(ZDO zdo)
        {
            if (zdo.GetBool(ZDOVars.s_tamed))
                return true;

            GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            return prefab && (prefab.GetComponent<Ship>() || prefab.GetComponent<Vagon>());
        }

        private static void Judge(
            ZDO? zdo,
            ZDOMan.ZDOPeer peer,
            long owner,
            Vector3 position,
            ZPackage body,
            ref ushort revision,
            ref uint contents
        )
        {
            whose = 0L;
            had = zdo != null ? HoldVersion.Hold(zdo) : null;

            // New ZDO, nothing to compare it with
            if (!Group.Enabled || zdo == null)
                return;

            whose = zdo.GetOwner();

            var update = new ZdoUpdate(revision, contents, owner, position);

            Arrival arrival = ZNet.instance.IsServer()
                ? Takeovers.Take(peer, zdo, update, body)
                : Hear(peer, zdo, update);

            if (arrival == Arrival.Taken)
                return;

            if (arrival == Arrival.Contents)
                TakeOnlyContents(peer, zdo, update, body);

            // Vanilla skips updates with nothing newer in them
            revision = 0;
            contents = 0;
        }

        // Client side, the server sent an update for a ZDO we already have
        private static Arrival Hear(ZDOMan.ZDOPeer server, ZDO zdo, in ZdoUpdate update)
        {
            bool news = update.Contents > zdo.DataRevision;
            int behind = Takeovers.Newer(zdo.OwnerRevision, update.Revision);

            // Only hold on to our own stuff. The server can go back to an older owner, and everyone else has to follow
            bool tied = IsYours(whose) && behind == 0 && Yields(update.Owner, server.m_peer.m_uid);
            if (tied || (IsYours(whose) && behind > 0))
                return Keep(zdo, server, tied, update);

            // Vanilla's about to take the new owner. Even on equal DataRevision it then assumes the server has our
            // data, so send our last chest edit first
            if (update.Owner != whose && (news || (behind < 0 && update.Contents == zdo.DataRevision)))
                HoldEdits.SendLast(zdo, server);

            if (!news && update.Revision < zdo.OwnerRevision && behind < 0)
            {
                // Vanilla doesn't know that OwnerRevision wraps
                zdo.SetOwnerInternal(update.Owner);
                zdo.OwnerRevision = update.Revision;
            }

            return Arrival.Taken;
        }

        private static Arrival Keep(ZDO zdo, ZDOMan.ZDOPeer server, bool tied, in ZdoUpdate update)
        {
            bool news = update.Contents > zdo.DataRevision;

            // Other clients only take our ownership with a higher DataRevision
            if (tied && update.Contents == zdo.DataRevision)
                zdo.DataRevision++;

            if (news || tied)
            {
                // The server still has the other owner, and wouldn't hear from us until the ZDO changes again
                NoteTheirs(server, zdo, update);
                ZDOMan.instance.ClientChanged(zdo.m_uid);
            }

            return news ? Arrival.Contents : Arrival.Done;
        }

        // Vanilla would take the owner too
        private static void TakeOnlyContents(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update, ZPackage body)
        {
            // One higher than theirs so the other clients take it
            zdo.DataRevision = update.Contents + 1;
            zdo.InternalSetPosition(update.Position);
            NoteTheirs(peer, zdo, update);
            TakeContents(zdo, body);
            addIfPortal(ZDOMan.instance, zdo, zdo.GetPrefab());
        }

        // PeerZDOInfo is what we think they have, vanilla sends anything newer
        private static void NoteTheirs(ZDOMan.ZDOPeer peer, ZDO zdo, in ZdoUpdate update) =>
            peer.m_zdos[zdo.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(update.Contents, update.Revision, Time.time);

        private static bool IsYours(long owner) => owner == ZDOMan.GetSessionID();

        // The server only claims what nobody else wants
        private static bool Yields(long owner, long server) => owner == 0L || owner == NobodyPlaying(server);

        // Clients don't get told if the server is a host, but a host is in the player list.
        // Dead or loading players have no character ID, so any of those could be the host
        private static long NobodyPlaying(long server)
        {
            if (quiet == server)
                return server;

            List<ZNet.PlayerInfo> players = ZNet.instance.GetPlayerList();
            if (
                players.Count == 0
                || players.Exists(player => player.m_characterID.IsNone() || player.m_characterID.UserID == server)
            )
                return 0L;

            return quiet = server;
        }

        internal static void Forget()
        {
            Takeovers.Forget();
            HoldVersion.Forget();
            HoldEdits.Forget();
            sweeping = false;
            quiet = 0L;
        }

        private static void TakeContents(ZDO zdo, ZPackage body)
        {
            byte[]? yours =
                Group.Enabled && whose == zdo.GetOwner() && !ZNet.instance.IsServer()
                    ? HoldEdits.Newer(zdo, body)
                    : null;

            zdo.Deserialize(body);

            if (yours != null)
                HoldEdits.SendAgain(zdo, yours);
            else if (Group.Enabled)
                ChestRegistry.Show(zdo, had);
        }
    }
}
