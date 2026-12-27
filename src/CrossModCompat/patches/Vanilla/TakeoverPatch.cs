using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Everything in the world counts up one number for its contents and one for its owner. When newer contents come in,
    // the game also takes the owner that comes with them, even if that's older news than what it has.
    // So an update that was already on its way undoes the takeover you just made, and the server never hears of it.
    // It's the same on the server when the last owner still moves the thing while your takeover comes in.
    // Mods that bring your animals and boats through portals leave them behind that way.
    //
    // The server has its own way to get this wrong. It gives away what you own as soon as you're far from it, and that
    // includes the boat your game is about to put down on the other side. Nobody tells your game, so it still does,
    // the server throws that away as old news, and now you see a boat that isn't there for anybody else.
    // So the boat stays yours, unless somebody else used it before you got there. Your game only gets to say where it
    // is now. What's in the hold, and how your animals are doing, is what the server saw last.
    //
    // The hold has its own way to go wrong. An update always carries all of it, so a game that hasn't heard of the last
    // change puts the old contents back, and what somebody just took out is there twice. HoldVersion tells which
    // contents an update started from, and only a change to what the server has now counts. That goes for the owner,
    // for what somebody did just before they lost the boat, and for whoever takes it. If you take a boat with an older
    // hold, you get it with what the server has.
    //
    // Two can also take something at the same moment. Both count one more owner then, and the game goes with whoever
    // moved it last. If the other one is the server, it's yours. The server only takes what nobody else wants.
    internal static class TakeoverPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("Network.Takeovers", clearState: Forget);

        private static readonly MethodInfo create = Guard.Method(
            typeof(ZDOMan),
            "CreateNewZDO",
            typeof(ZDO),
            typeof(ZDOID),
            typeof(Vector3),
            typeof(int)
        );

        private static readonly MethodInfo setRevision = Guard.Setter(typeof(ZDO), "OwnerRevision", typeof(ushort));
        private static readonly MethodInfo getRevision = Guard.Getter(typeof(ZDO), "OwnerRevision", typeof(ushort));
        private static readonly MethodInfo getContents = Guard.Getter(typeof(ZDO), "DataRevision", typeof(uint));

        private static readonly MethodInfo setOwner = Guard.Method(
            typeof(ZDO),
            "SetOwnerInternal",
            typeof(void),
            typeof(long)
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

        private static readonly AccessTools.FieldRef<Player, bool> traveling = AccessTools.FieldRefAccess<Player, bool>(
            Guard.Field(typeof(Player), "m_teleporting", typeof(bool), isStatic: false)
        );

        private static readonly AccessTools.FieldRef<Player, float> sinceTrip = AccessTools.FieldRefAccess<
            Player,
            float
        >(Guard.Field(typeof(Player), "m_teleportCooldown", typeof(float), isStatic: false));

        private static readonly MethodInfo judge = AccessTools.DeclaredMethod(typeof(TakeoverPatch), nameof(Judge));

        // What the update being read said, and whether we know the owner better
        private static ushort arrived;
        private static uint said;
        private static bool outdated;

        // And how it was here before that
        private static long whose;
        private static byte[]? had;

        // The server looks who's near everything, instead of somebody asking for it
        private static bool sweeping;

        // A portal mod puts the host's boat down this soon after they came out
        private const float Patience = 5f;

        // A server without anybody playing on it, as far as your game knows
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

        internal static void Verify() =>
            Group.Confirm("animals and boats that mods bring through portals stay with you.");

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

                    // Everything this update says is in a local by now
                    int[] locals = new[] { find, readOwner, readPosition, readRevision, readContents }
                        .Select(source => Unique(code, i => code[i].Calls(source)))
                        .Append(found)
                        .Select(call => call < 0 ? -1 : StoredIn(code[call + 1]))
                        .ToArray();

                    int body = Unique(code, i => i > read && Sequence(code, i, Is(OpCodes.Ldloca_S), Calls(readBody)));
                    if (locals.Contains(-1) || body < 0)
                        return false;

                    int[] sites = new[] { setRevision, setOwner, getContents, getRevision, deserialize }
                        .Select(step => Unique(code, i => i > start && code[i].Calls(step)))
                        .ToArray();

                    if (sites.Contains(-1) || !sites.SequenceEqual(sites.OrderBy(site => site)))
                        return false;

                    Replace(code[sites[0]], nameof(TakeRevision));
                    Replace(code[sites[1]], nameof(TakeOwner));
                    Replace(code[sites[2]], nameof(TheirContents));
                    Replace(code[sites[3]], nameof(TheirRevision));
                    Replace(code[sites[4]], nameof(TakeContents));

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

        private static void Replace(CodeInstruction call, string method)
        {
            call.opcode = OpCodes.Call;
            call.operand = AccessTools.DeclaredMethod(typeof(TakeoverPatch), method);
        }

        private static CodeInstruction Local(OpCode load, int index) => new CodeInstruction(load, (byte)index);

        private static bool Change(ZDO __instance, long uid)
        {
            if (!Group.Enabled || __instance.GetOwner() == uid)
                return true;

            if (IsWithTheHost(__instance))
                return false;

            // The game only sends a higher number, and the count starts over after this one
            if (__instance.OwnerRevision == ushort.MaxValue)
                __instance.DataRevision++;

            // On a hosted world that's also what the host does
            if (ZNet.instance.IsServer())
                Takeovers.Remember(__instance, uid, taken: !sweeping && !ZNet.instance.IsDedicated());

            return true;
        }

        // Your boat is still at the dock for a moment after you walk into a portal with it. If somebody else gets the hold
        // now, the boat stays there. The server can ask for it too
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

        // On a hosted world nobody sends the boat of the host when they come out. If it goes to somebody else or nobody while
        // they load, it stays behind. Their portal mod puts it down right after that. What they left can still be there for a
        // moment when the server already looks for somebody else who's near it
        private static bool IsWithTheHost(ZDO zdo)
        {
            Player host = Player.m_localPlayer;
            if (!sweeping || !zdo.IsOwner() || !host || !ZNet.instance.IsServer())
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
            arrived = revision;
            said = contents;
            outdated = false;
            whose = 0L;
            had = zdo != null ? HoldVersion.Hold(zdo) : null;

            // Something you've never seen before starts out as yours, that doesn't count
            if (!Group.Enabled || zdo == null)
                return;

            whose = zdo.GetOwner();

            if (!ZNet.instance.IsServer())
            {
                Hear(peer, zdo, owner, ref revision, ref contents);
                return;
            }

            switch (Takeovers.Take(peer, zdo, new ZdoUpdate(revision, contents, owner, position), body))
            {
                case Arrival.Taken:
                    break;
                case Arrival.Contents:
                    outdated = true;
                    contents++;
                    break;
                case Arrival.Done:
                    revision = 0;
                    contents = 0;
                    break;
            }
        }

        // What the server says about something your game knows
        private static void Hear(ZDOMan.ZDOPeer server, ZDO zdo, long owner, ref ushort revision, ref uint contents)
        {
            bool news = contents > zdo.DataRevision;
            int behind = Takeovers.Newer(zdo.OwnerRevision, revision);

            // The server can go back to an older owner, and everybody else has to follow
            bool tied = IsYours(whose) && behind == 0 && Yields(owner, server.m_peer.m_uid);
            outdated = tied || (IsYours(whose) && behind > 0);

            if (outdated)
            {
                revision = Keep(zdo, server, tied, ref contents);
                return;
            }

            // With the same number for the contents the game takes the owner, and then it thinks that the server has the rest
            if (owner != whose && (news || (behind < 0 && contents == zdo.DataRevision)))
                HoldEdits.SendLast(zdo, server);

            if (!news && revision < zdo.OwnerRevision && behind < 0)
            {
                // The game doesn't know that the count starts over
                zdo.SetOwnerInternal(owner);
                zdo.OwnerRevision = revision;
            }
        }

        private static ushort Keep(ZDO zdo, ZDOMan.ZDOPeer server, bool tied, ref uint contents)
        {
            // Everybody else only goes along with a higher number for the contents
            bool news = contents > zdo.DataRevision;
            if (news)
                contents++;
            else if (tied && contents == zdo.DataRevision)
                zdo.DataRevision++;

            if (news || tied)
            {
                // They have the other owner, and they'd only hear of you when it moves again
                server.m_zdos[zdo.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(said, arrived, Time.time);
                ZDOMan.instance.ClientChanged(zdo.m_uid);
            }

            // The game skips an update with nothing new in it, unless it has the higher number for the owner
            return news ? arrived : zdo.OwnerRevision;
        }

        private static bool IsYours(long owner) => owner == ZDOMan.GetSessionID();

        // The server only takes what nobody else wants
        private static bool Yields(long owner, long server) => owner == 0L || owner == NobodyPlaying(server);

        // Your game isn't told which one it is, but the host is on the list of players. While somebody on it is dead or
        // still loading, that could be the host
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

        private static void TakeRevision(ZDO zdo, ushort revision)
        {
            if (!outdated)
                zdo.OwnerRevision = revision;
        }

        private static void TakeOwner(ZDO zdo, long owner)
        {
            if (!outdated)
                zdo.SetOwnerInternal(owner);
        }

        // The last step of an update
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
                OpenHoldPatch.Show(zdo, had);
        }

        // The game notes down what the sender knows, and sends them whatever is newer than that
        private static uint TheirContents(ZDO zdo) => outdated ? said : zdo.DataRevision;

        private static ushort TheirRevision(ZDO zdo) => outdated ? arrived : zdo.OwnerRevision;
    }
}
