using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

// Players and the server take a boat, give it away, change its hold and bring it through portals, and what they send
// each other arrives whenever it likes. The players' games are written out here the way the stock game sends and
// receives. Whoever changed the hold knew what was in it, so in the end every change has to count and everybody has to
// see the same boat.
[TestFixture]
public sealed class AnyOrderTests
{
    private const string Fixture = "CrossModCompat.Tests.AnyOrder";
    private const long Server = 100;
    private const int Runs = 200;
    private const float Away = 3000f;

    private static readonly long[] ids = [200, 300, 400];
    private static readonly int Version = "itemsVersion".GetStableHashCode();
    private static readonly MethodInfo receive = AccessTools.Method(typeof(ZDOMan), "RPC_ZDOData");
    private static readonly List<long> toldToDrop = [];

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly List<ZDOMan.ZDOPeer> peers = [];
    private readonly Dictionary<ZDOID, ZDO> objects = [];
    private ZDOMan man = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        Hook(AccessTools.PropertyGetter(typeof(Time), "time"), nameof(Now));
        Hook(AccessTools.Method(typeof(ZDOMan), "AddIfPortal"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZDO), "SetSector"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZNet), "IsServer"), nameof(Yes));
        Hook(AccessTools.Method(typeof(ZNet), "IsDedicated"), nameof(Yes));
        Hook(AccessTools.Method(typeof(ZNetScene), "InActiveArea", [typeof(Vector3), typeof(Vector3)]), nameof(Near));
        Hook(
            AccessTools.Method(
                typeof(ZRoutedRpc),
                "InvokeRoutedRPC",
                [typeof(long), typeof(ZDOID), typeof(string), typeof(object[])]
            ),
            nameof(Tell)
        );
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        TakeoverPatch.Group.Reset();
        fixture.UnpatchSelf();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);
    }

    [SetUp]
    public void SetUp()
    {
        toldToDrop.Clear();
        objects.Clear();
        peers.Clear();

        foreach (long id in ids)
        {
            ZNetPeer peer = Fake<ZNetPeer>();
            peer.m_rpc = Fake<ZRpc>();
            peer.m_uid = id;
            peers.Add(new ZDOMan.ZDOPeer { m_peer = peer });
        }

        man = Fake<ZDOMan>();
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, Server);
        AccessTools.Field(typeof(ZDOMan), "m_objectsByID").SetValue(man, objects);
        AccessTools.Field(typeof(ZDOMan), "m_peers").SetValue(man, peers);
        Replace(typeof(ZDOMan), "s_instance", man);
        ZNet net = Fake<ZNet>();
        AccessTools.Field(typeof(ZNet), "m_peers").SetValue(net, peers.Select(entry => entry.m_peer).ToList());
        Replace(typeof(ZNet), "m_instance", net);
        Replace(typeof(ZRoutedRpc), "s_instance", Fake<ZRoutedRpc>());
        Replace(typeof(Player), "m_localPlayer", null);
        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Verify();
        Assert.That(TakeoverPatch.Group.Enabled, "the group did not install");
    }

    // With repeats, things are put back the way they were, so old contents and new ones look the same
    [Test]
    public void EveryChangeCounts([Values(1, 2, 3)] int players, [Values] bool server, [Values] bool repeats)
    {
        List<string> broken = [];
        for (int steps = 6; steps <= 46; steps += 8)
        {
            for (int run = 0; run < Runs; run++)
            {
                if (new Story(this, (run * 131) + steps, steps, players, server, repeats).Play() is string what)
                    broken.Add(what);
            }
        }

        Assert.That(
            broken,
            Is.Empty,
            broken.Count + " broken, like " + broken.OrderBy(what => what.Length).FirstOrDefault()
        );
    }

    private ZDO New(long owner)
    {
        ZDO zdo = Fake<ZDO>();
        zdo.m_uid = new ZDOID(Server, 9);
        ZDOExtraData.Release(zdo, zdo.m_uid);
        zdo.SetOwnerInternal(owner);
        zdo.OwnerRevision = 7;
        zdo.DataRevision = 40;
        objects[zdo.m_uid] = zdo;
        TakeoverPatch.Forget();
        return zdo;
    }

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(AnyOrderTests), prefix));

    private void Replace(Type type, string name, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static T Fake<T>()
        where T : class => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static bool Now(ref float __result)
    {
        __result = 1f;
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Near(Vector3 point, Vector3 centerPosition, ref bool __result)
    {
        __result = Vector3.Distance(point, centerPosition) < 100f;
        return false;
    }

    private static bool Tell(long targetPeerID, string methodName)
    {
        if (methodName == "DestroyZDO")
            toldToDrop.Add(targetPeerID);

        return false;
    }

    private static bool Skip() => false;

    private sealed class Copy
    {
        internal ushort OwnerRevision { get; set; }
        internal uint DataRevision { get; set; }
        internal long Owner { get; set; }
        internal byte[]? Hold { get; set; }
        internal long? Version { get; set; }
        internal float Place { get; set; }

        // Which change it has, to know who has seen the last one
        internal int Change { get; set; }

        internal bool IsAway => Place > Away / 2f;

        internal Copy Clone() => (Copy)MemberwiseClone();

        public override string ToString() =>
            $"{OwnerRevision}/{DataRevision} of {Owner} at {Place} [{string.Join(",", Hold ?? [])}] v{Version}";
    }

    private sealed class Client(int index)
    {
        internal int Index { get; } = index;
        internal long Id { get; } = ids[index];
        internal Queue<(Copy Copy, bool Edit)> Up { get; } = new();

        // Nothing means that it has to drop it
        internal Queue<Copy?> Down { get; } = new();

        internal Copy? Has { get; set; }
        internal bool Moved { get; set; }
        internal bool IsAway { get; set; }

        // What the server has as far as this game knows
        internal ushort KnownOwnerRevision { get; set; }
        internal uint KnownDataRevision { get; set; }
        internal uint LastEdit { get; set; }

        internal void Know(Copy copy) =>
            (KnownOwnerRevision, KnownDataRevision) = (copy.OwnerRevision, copy.DataRevision);
    }

    private sealed class BrokenException(string what) : Exception(what);

    private sealed class Story(AnyOrderTests test, int seed, int steps, int players, bool server, bool repeats)
    {
        private readonly System.Random random = new(seed);
        private readonly List<string> log = [];
        private readonly List<Copy> past = [];
        private readonly List<Client> clients = [];
        private readonly ZDO boat = test.New(ids[seed % players]);
        private byte[]? latest;
        private Client? editor;
        private int change;
        private int knownChange;
        private int contents;

        // The stock game mixes these up all by itself
        private bool beyondHelp;

        internal string? Play()
        {
            Begin();

            try
            {
                for (int step = 0; step < steps; step++)
                    Step(clients[random.Next(players)], random.Next(server ? 15 : 12));

                Settle();
            }
            catch (BrokenException broken) when (beyondHelp)
            {
                log.Add(broken.Message);
            }
            catch (BrokenException broken)
            {
                return $"{seed}, {steps} steps: {broken.Message}\n  " + string.Join("\n  ", log);
            }

            return null;
        }

        private void Begin()
        {
            if (random.Next(4) == 0)
                ZDOExtraData.Set(boat.m_uid, ZDOVars.s_addedDefaultItems, 1);
            else
                ZDOExtraData.Set(boat.m_uid, ZDOVars.s_items, latest = [1, 2]);

            if (random.Next(2) == 0 && latest != null)
                ZDOExtraData.Set(boat.m_uid, Version, 5L);

            for (int index = 0; index < players; index++)
            {
                var client = new Client(index) { Has = OnTheServer() };
                client.Know(client.Has);
                clients.Add(client);
                ZDOMan.ZDOPeer peer = test.peers[index];
                peer.m_peer.m_refPos = Vector3.zero;
                peer.m_zdos[boat.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(boat.DataRevision, boat.OwnerRevision, 0f);
            }

            Say("start");
        }

        private void Step(Client client, int what)
        {
            switch (what)
            {
                case 0 or 1 when client.Has?.Owner == client.Id && Knows(client):
                    Edit(client);
                    break;
                case 2 when client.Has?.Owner == client.Id:
                    Move(client, client.Has.Place + random.Next(3) - 1);
                    break;
                case 3 when client.Has != null && client.Has.Owner != client.Id:
                    Claim(client);
                    break;
                case 4 when client.Has?.Owner == client.Id:
                    GiveAway(client);
                    break;
                case 5 when client.Moved:
                    Send(client, edit: false);
                    break;
                case 6 or 7 when client.Up.Count > 0:
                    ServerHears(client);
                    break;
                case 8 or 9 when client.Down.Count > 0:
                    Hear(client);
                    break;
                case 10:
                    ServerSends(client);
                    break;
                case 11:
                    Travel(client);
                    break;
                case 12 or 13:
                    ServerGivesAway();
                    break;
                case 14 when boat.GetOwner() == Server && !repeats:
                    ServerEdits();
                    break;
            }
        }

        private void Edit(Client client)
        {
            Copy copy = Change(client);
            copy.DataRevision++;
            copy.Hold = latest = NextHold(copy.Hold);
            copy.Change = ++change;
            editor = client;
            Say($"{client.Id} edits: {copy}");
            Send(client, edit: true);
        }

        private void Move(Client client, float place)
        {
            Copy copy = Change(client);
            copy.DataRevision++;
            copy.Place = place;
            client.IsAway = copy.IsAway;
            Say($"{client.Id} moves it: {copy}");
            SendSometimes(client);
        }

        // Taking all, or a mod that puts something in, takes it and changes it at once
        private void Claim(Client client)
        {
            bool edit = random.Next(2) == 0 && Knows(client);
            Copy copy = Change(client);
            copy.Owner = client.Id;
            copy.OwnerRevision++;
            Say($"{client.Id} takes it: {copy}");

            if (edit)
                Edit(client);
            else
                SendSometimes(client);
        }

        private void GiveAway(Client client)
        {
            long heir = Heir();
            if (heir == client.Id)
                return;

            Copy copy = Change(client);
            copy.Owner = heir;
            copy.OwnerRevision++;
            Say($"{client.Id} gives it away: {copy}");
            Send(client, edit: false);
        }

        // The server hears where they are only every two seconds
        private void Travel(Client client)
        {
            if (random.Next(2) == 0)
                test.peers[client.Index].m_peer.m_refPos = new Vector3(client.IsAway ? Away : 0f, 0f, 0f);
            else if (client.Has?.Owner == client.Id)
                Move(client, client.Has.IsAway ? 0f : Away);
        }

        private void ServerGivesAway()
        {
            boat.SetOwner(Heir());
            Say("the server gives it away");
        }

        private void ServerEdits()
        {
            bool upToDate =
                clients.TrueForAll(client => client.Has == null || client.Has.DataRevision <= boat.DataRevision)
                && HasHeardEverything(except: null)
                && IsSame(OnTheServer().Hold, latest);

            if (!upToDate)
                return;

            latest = NextHold(latest);
            editor = null;
            knownChange = ++change;
            boat.Set(ZDOVars.s_items, latest);
            Say("the server edits");
        }

        private long Heir() =>
            random.Next(3) switch
            {
                0 => 0L,
                1 => Server,
                _ => ids[random.Next(players)],
            };

        private byte[] NextHold(byte[]? hold)
        {
            if (!repeats)
                return [(byte)(++contents % 250), (byte)(contents / 250)];

            List<byte> items = [.. hold ?? []];
            if (items.Count > 0 && random.Next(2) == 0)
                items.RemoveAt(items.Count - 1);
            else
                items.Add((byte)(items.Count + 1));

            return [.. items];
        }

        private static Copy Change(Client client)
        {
            client.Moved = true;
            return client.Has = client.Has!.Clone();
        }

        private void SendSometimes(Client client)
        {
            if (random.Next(2) == 0)
                Send(client, edit: false);
        }

        private void Send(Client client, bool edit)
        {
            client.Moved = false;
            Copy copy = client.Has!;
            if (copy.OwnerRevision > client.KnownOwnerRevision || copy.DataRevision > client.KnownDataRevision)
            {
                client.Up.Enqueue((copy.Clone(), edit));
                client.Know(copy);
            }
        }

        private void ServerHears(Client client)
        {
            (Copy copy, bool edit) = client.Up.Dequeue();
            NoticeWhatNobodyCanTell(client, copy, edit);

            var update = new ZPackage();
            update.Write(0);
            update.Write(boat.m_uid);
            update.Write(copy.OwnerRevision);
            update.Write(copy.DataRevision);
            update.Write(copy.Owner);
            update.Write(new Vector3(copy.Place, 0f, 0f));
            update.Write(Contents(copy));
            update.Write(ZDOID.None);
            update.SetPos(0);
            receive.Invoke(test.man, [test.peers[client.Index].m_peer.m_rpc, update]);
            Say($"the server hears {client.Id}: {copy}");

            foreach (Client other in clients)
            {
                if (toldToDrop.Contains(other.Id))
                    other.Down.Enqueue(null);
            }

            toldToDrop.Clear();

            if (!HasHeardEverything(except: null))
                return;

            if (!IsSame(OnTheServer().Hold, latest))
                throw new BrokenException($"the server doesn't have [{string.Join(",", latest ?? [])}]");

            knownChange = change;
        }

        private static ZPackage Contents(Copy copy)
        {
            const int ints = 1 << 4;
            const int longs = 1 << 5;
            const int byteArrays = 1 << 7;
            var contents = new ZPackage();
            contents.Write((ushort)(ints | (copy.Version != null ? longs : 0) | (copy.Hold != null ? byteArrays : 0)));
            contents.Write(0);
            contents.WriteNumItems(1);
            contents.Write(ZDOVars.s_addedDefaultItems);
            contents.Write(1);

            if (copy.Version is long version)
            {
                contents.WriteNumItems(1);
                contents.Write(AnyOrderTests.Version);
                contents.Write(version);
            }

            if (copy.Hold is byte[] hold)
            {
                contents.WriteNumItems(1);
                contents.Write(ZDOVars.s_items);
                contents.Write(hold);
            }

            return contents;
        }

        private void NoticeWhatNobodyCanTell(Client client, Copy copy, bool edit)
        {
            // Put back within a round trip, under exactly the number the server had it with
            beyondHelp |=
                edit
                && past.Exists(old =>
                    old.Version == copy.Version
                    && IsSame(old.Hold, copy.Hold)
                    && old.DataRevision > client.LastEdit
                    && old.DataRevision <= copy.DataRevision
                );

            // The game counts the move itself when somebody gives it to the server, and then the next one is lost
            beyondHelp |= copy.DataRevision == boat.DataRevision && copy.IsAway != OnTheServer().IsAway;

            if (edit)
                client.LastEdit = copy.DataRevision;
        }

        private void ServerSends(Client client)
        {
            ZDOMan.ZDOPeer peer = test.peers[client.Index];
            peer.m_forceSend.Remove(boat.m_uid);

            if (!peer.ShouldSend(boat))
                return;

            Copy copy = OnTheServer();
            copy.Change = knownChange;
            client.Down.Enqueue(copy);
            peer.m_zdos[boat.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(boat.DataRevision, boat.OwnerRevision, 0f);
        }

        // Like ZDOMan.RPC_ZDOData
        private void Hear(Client client)
        {
            Copy? copy = client.Down.Dequeue();
            if (copy == null)
            {
                client.Has = null;
                client.Moved = false;
                client.Know(new Copy());
                Say($"{client.Id} drops it");
                return;
            }

            // They moved it themselves before this arrived, and it has the same number now
            beyondHelp |= copy.DataRevision == client.Has?.DataRevision && !IsSame(copy.Hold, client.Has.Hold);

            if (client.Has == null || copy.DataRevision > client.Has.DataRevision)
            {
                Copy taken = copy.Clone();
                taken.Hold ??= client.Has?.Hold;
                taken.Version ??= client.Has?.Version;
                client.Has = taken;
                client.Know(copy);
            }
            else if (copy.OwnerRevision > client.Has.OwnerRevision)
            {
                client.Has = client.Has.Clone();
                client.Has.Owner = copy.Owner;
                client.Has.OwnerRevision = copy.OwnerRevision;
                client.Know(copy);
            }

            Say($"{client.Id} hears {copy} and has {client.Has}");
        }

        private void Settle()
        {
            Say("no more changes");

            for (int round = 0; round < 40; round++)
            {
                if (DeliverEverything())
                    continue;

                foreach (Client client in clients)
                    CheckAgainstTheServer(client);

                // And whoever has it can go on with it
                if (clients.Find(client => client.Id == boat.GetOwner()) is Client owner)
                {
                    Edit(owner);
                    ServerHears(owner);
                }

                return;
            }

            throw new BrokenException("it never settles");
        }

        private bool DeliverEverything()
        {
            bool any = false;
            foreach (Client client in clients)
            {
                if (client.Moved)
                    Send(client, edit: false);

                for (; client.Up.Count > 0; any = true)
                    ServerHears(client);
            }

            foreach (Client client in clients)
            {
                ServerSends(client);

                for (; client.Down.Count > 0; any = true)
                    Hear(client);
            }

            return any;
        }

        private void CheckAgainstTheServer(Client client)
        {
            Copy real = OnTheServer();

            if (client.Has == null || !IsSame(client.Has.Hold, latest))
                throw new BrokenException($"{client.Id} ends with {client.Has}");

            // The next move brings the rest
            if (client.Has.IsAway != real.IsAway)
                throw new BrokenException($"{client.Id} sees it on the other side");

            if (IsNobodys(client.Has.Owner) ? !IsNobodys(real.Owner) : client.Has.Owner != real.Owner)
                throw new BrokenException($"{client.Id} thinks that it belongs to {client.Has.Owner}");
        }

        private static bool IsNobodys(long owner) => owner is 0L or Server;

        // Two who change the same thing at the same moment can't both have it
        private bool Knows(Client client) =>
            IsSame(client.Has!.Hold, latest)
            && (
                editor == client
                || (
                    client.Has.Change == change
                    && HasHeardEverything(except: client)
                    && IsSame(OnTheServer().Hold, latest)
                )
            );

        private bool HasHeardEverything(Client? except) =>
            clients.TrueForAll(client => client == except || client.Up.All(update => !update.Edit));

        private static bool IsSame(byte[]? one, byte[]? other) => (one ?? []).SequenceEqual(other ?? []);

        private Copy OnTheServer() =>
            new()
            {
                OwnerRevision = boat.OwnerRevision,
                DataRevision = boat.DataRevision,
                Owner = boat.GetOwner(),
                Hold = boat.GetByteArray(ZDOVars.s_items),
                Version = boat.GetLong(Version) is var version && version != 0L ? version : null,
                Place = boat.GetPosition().x,
            };

        private void Say(string what)
        {
            Copy copy = OnTheServer();
            past.Add(copy);
            log.Add($"{what} | server {copy}");
        }
    }
}
