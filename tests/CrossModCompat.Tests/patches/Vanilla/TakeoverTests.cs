using System.Collections.Generic;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using static Fakes;
using static ZdoLab;

[TestFixture]
[ClientOnly]
public sealed class TakeoverTests
{
    private const string Fixture = "CrossModCompat.Tests.Takeover";
    private const long Me = 41;
    private const long Server = 42;
    private const long Somebody = 43;

    private static readonly List<ZPackage> sent = [];
    private static ZDO? created;

    private readonly ZdoLab lab = new(Fixture);
    private ZDOMan man = null!;
    private ZDOMan.ZDOPeer server = null!;
    private ZRpc connection = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        lab.Hook(AccessTools.PropertyGetter(typeof(Time), "time"), Now);
        lab.Hook(AccessTools.Method(typeof(ZDOMan), "AddIfPortal"), List);
        lab.Hook(AccessTools.Method(typeof(ZDO), "SetSector"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZNet), "IsServer"), No);
        lab.Hook(AccessTools.Method(typeof(ZRpc), "Invoke"), Send);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        TakeoverPatch.Group.Reset();
        lab.Dispose();
    }

    [SetUp]
    public void SetUp()
    {
        sent.Clear();
        Listed.Clear();
        Clock = 1f;
        connection = Fake<ZRpc>();
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = connection;
        peer.m_uid = Server;
        server = new ZDOMan.ZDOPeer { m_peer = peer };
        man = Fake<ZDOMan>();
        Set(man, "m_sessionID", Me);
        Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO>());
        Set(man, "m_peers", new List<ZDOMan.ZDOPeer> { server });
        Set(man, "m_clientChangeQueue", new HashSet<ZDOID>());
        lab.Replace(typeof(ZDOMan), "s_instance", man);
        lab.Replace(typeof(ZNet), "m_instance", Fake<ZNet>());
        Playing(Me, Somebody);
        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Group.Confirm();
        Assert.That(TakeoverPatch.Group.Enabled, "the group did not install");
    }

    [Test]
    public void UpdateFromBeforeTheTakeoverDoesNotUndoIt()
    {
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 5, dataRevision: 101);
        Assert.That(wolf.IsOwner() && wolf.OwnerRevision == 6, "the server's older update took the wolf back");
        Assert.That(wolf.DataRevision, Is.GreaterThan(100), "the server's newer contents got lost");
        Assert.That(server.ShouldSend(wolf), "the server never hears of the takeover");
    }

    // Only the owner is from before. The game lists portals under the place they're at now
    [Test]
    public void OlderOwnerStillBringsTheRest()
    {
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        var hurt = new ZPackage();
        hurt.Write((ushort)(1 << 1));
        hurt.Write(0);
        hurt.WriteNumItems(1);
        hurt.Write(ZDOVars.s_health);
        hurt.Write(75f);
        Receive(wolf, owner: Server, ownerRevision: 5, dataRevision: 101, hurt, Vector3.right);
        Assert.That(wolf.IsOwner() && wolf.OwnerRevision == 6, "the server's older update took the wolf back");
        Assert.That(wolf.GetPosition(), Is.EqualTo(Vector3.right));
        Assert.That(wolf.GetFloat(ZDOVars.s_health), Is.EqualTo(75f));
        Assert.That(Listed, Is.EqualTo(new[] { (wolf, Vector3.right) }));

        // One more than theirs, and your game counts the move as well
        Assert.That(wolf.DataRevision, Is.EqualTo(103));
        ZDOMan.ZDOPeer.PeerZDOInfo known = server.m_zdos[wolf.m_uid];
        Assert.That((known.m_dataRevision, known.m_ownerRevision), Is.EqualTo((101u, (ushort)5)));
    }

    [TestCase(100u)]
    [TestCase(99u)]
    public void OlderUpdateWithoutAnythingNewChangesNothing(uint dataRevision)
    {
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 5, dataRevision);
        Assert.That(wolf.IsOwner() && wolf.OwnerRevision == 6 && wolf.DataRevision == 100);
        Assert.That(server.m_zdos, Is.Empty);
        Assert.That(Waiting(), Is.Empty);
    }

    // Both take it at the same moment and count the same owners. The server only takes what nobody else wants
    [TestCase(Server, 101u)]
    [TestCase(0, 101u)]
    [TestCase(Server, 100u)]
    [TestCase(Server, 99u)]
    public void TakeoverCountsWhenTheServerDoesTheSame(long heir, uint dataRevision)
    {
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, owner: heir, ownerRevision: 6, dataRevision);
        Assert.That(wolf.IsOwner(), "the wolf stays behind");
        Assert.That(wolf.DataRevision, Is.GreaterThan(dataRevision), "the server goes with its own newer contents");
        Assert.That(server.ShouldSend(wolf), "the server never hears of the takeover");
        Assert.That(Waiting(), Is.EqualTo(new[] { wolf.m_uid }), "the server doesn't hear of it until the wolf moves");
    }

    // On a hosted world the server is somebody playing, and between two players the newer contents win
    [Test]
    public void HostIsAPlayerLikeAnyOther()
    {
        Playing(Me, Server);
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 6, dataRevision: 101);
        Assert.That(wolf.GetOwner(), Is.EqualTo(Server), "the host's game and yours don't agree");
    }

    [TestCase(Server, 7)]
    [TestCase(Somebody, 6)]
    public void ServerStillDecides(long heir, int ownerRevision)
    {
        ZDO wolf = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, heir, ownerRevision, dataRevision: 101);
        Assert.That(wolf.GetOwner() == heir && wolf.OwnerRevision == ownerRevision, "the wolf stayed here");
        Assert.That(!server.ShouldSend(wolf), "the server gets its own update back");
    }

    // The server itself can go back to an older owner, and everybody else has to follow
    [Test]
    public void OthersFollowTheServerToAnOlderOwner()
    {
        ZDO wolf = Known(owner: Somebody, ownerRevision: 6, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 5, dataRevision: 101);
        Assert.That(wolf.GetOwner() == Server && wolf.OwnerRevision == 5, "the wolf belongs to somebody else here");
    }

    // Until the update is read, something you've never seen before is yours and has had no owners yet
    [Test]
    public void ThingsYouSeeForTheFirstTimeKeepTheirOwner()
    {
        ZDO fresh = Known(owner: Me, ownerRevision: 0, dataRevision: 0);
        Objects.Remove(fresh.m_uid);
        lab.Hook(
            AccessTools.Method(typeof(ZDOMan), "CreateNewZDO", [typeof(ZDOID), typeof(Vector3), typeof(int)]),
            Create
        );
        created = fresh;
        Receive(fresh, owner: Somebody, ownerRevision: 40000, dataRevision: 101);
        Assert.That(
            fresh.GetOwner() == Somebody && fresh.OwnerRevision == 40000,
            "you take what belongs to somebody else"
        );
    }

    // The server answers, and doesn't know yet what you just did. Nothing was ever in a new box, and then there's no number
    // and nothing written down about what's in it either
    [TestCase(Me, 6, 5L)]
    [TestCase(Somebody, 5, 5L)]
    [TestCase(Me, 6, 0L)]
    [TestCase(Me, 6, null)]
    public void WhatYouJustDidWithTheHoldStays(long owner, int ownerRevision, long? number)
    {
        ZDO box = Box(number ?? 0L, number == null ? null : [1, 2]);
        box.Set(ZDOVars.s_items, [1]);
        Receive(box, owner, ownerRevision, dataRevision: 200, number is long old ? Hold(old, 1, 2) : null);
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what you took is back");
        Assert.That(box.DataRevision > 200 && server.ShouldSend(box), "the server never hears of it");
        Assert.That(Waiting(), Is.EqualTo(new[] { box.m_uid }), "the server doesn't hear of it until the box changes");
    }

    // The server heard of the first thing you took, and then of the second one
    [Test]
    public void AnswerToTheFirstThingDoesNotUndoTheSecond()
    {
        ZDO box = Box(5L, [1, 2, 3]);
        box.Set(ZDOVars.s_items, [1, 2]);
        Heard(box);
        box.Set(ZDOVars.s_items, [1]);
        Receive(box, Me, ownerRevision: 6, dataRevision: 200, Hold(6L, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what you took last is back");
        Assert.That(box.GetLong(version), Is.EqualTo(6L), "the server takes it for something from before");
        Assert.That(server.ShouldSend(box), "the server never hears of it");
        Receive(box, Me, ownerRevision: 6, dataRevision: 300, Hold(7L, 1));
        Receive(box, Me, ownerRevision: 6, dataRevision: 400, Hold(8L, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 2 }), "nobody can put anything back");
    }

    // Building takes wood out of boxes that belong to somebody else
    [Test]
    public void WhatYouTookFromSomebodyElsesBoxStaysOut()
    {
        ZDO box = Box(5L, [1, 2]);
        box.SetOwnerInternal(Somebody);
        box.Set(ZDOVars.s_items, [1]);
        Receive(box, Somebody, ownerRevision: 6, dataRevision: 200, Hold(5L, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what you took is back");
        Assert.That(box.DataRevision > 200 && server.ShouldSend(box), "the server never hears of it");
        Receive(box, Somebody, ownerRevision: 6, dataRevision: 300, Hold(7L, 3));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 3 }), "nobody else can use it");
    }

    // The answer to the first thing took longer than you waited with the second one
    [Test]
    public void LateAnswerDoesNotUndoWhatYouDidAfterABreak()
    {
        ZDO box = Box(5L, [1]);
        box.Set(ZDOVars.s_items, [1, 2]);
        Heard(box);
        Clock += 63f;
        box.Set(ZDOVars.s_items, [1, 2, 3]);
        Receive(box, Me, ownerRevision: 6, dataRevision: 200, Hold(6L, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 2, 3 }), "what you put in is gone");
    }

    // Stacking all saves the box after every single item
    [Test]
    public void AnswerToTheFirstThingDoesNotUndoManyMore()
    {
        ZDO box = Box(5L, [0]);
        box.Set(ZDOVars.s_items, [1]);
        Heard(box);

        for (byte item = 2; item <= 50; item++)
            box.Set(ZDOVars.s_items, [item]);

        Receive(box, Me, ownerRevision: 6, dataRevision: 200, Hold(6L, 1));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 50 }), "what you put in is gone");
        Assert.That(server.ShouldSend(box), "the server never hears of it");
    }

    // You let somebody else open it, and the server sends what it had before both of that
    [Test]
    public void ServerHearsWhatYouDidBeforeYouGaveItAway()
    {
        ZDO box = Box(5L, [1, 2]);
        box.Set(ZDOVars.s_items, [1]);
        box.SetOwner(Somebody);
        Receive(box, Me, ownerRevision: 6, dataRevision: 200, Hold(5L, 1, 2));
        Assert.That(sent, Has.Count.EqualTo(1), "what you took is back");
        Assert.That(ReadSent(), Is.EqualTo((box.m_uid, (ushort)7, 101u, Somebody)));
    }

    // The server gives it to somebody else and doesn't know what you did right before that. It can have counted to the
    // same number by then
    [TestCase(false, 200u)]
    [TestCase(false, 101u)]
    [TestCase(true, 200u)]
    public void ServerHearsWhatYouDidLast(bool heard, uint dataRevision)
    {
        ZDO box = Box(5L, [1, 2]);
        box.Set(ZDOVars.s_items, [1]);

        if (heard)
            Heard(box);

        Receive(box, Somebody, ownerRevision: 7, dataRevision, Hold(5L, 1, 2));
        Assert.That(box.GetOwner(), Is.EqualTo(Somebody));
        Assert.That(sent, Has.Count.EqualTo(heard ? 0 : 1), "what you took is back");

        if (heard)
            return;

        Assert.That(ReadSent(), Is.EqualTo((box.m_uid, (ushort)6, 101u, Me)));
    }

    // Without newer contents the game only takes the owner when their number is higher, and here it starts over
    [TestCase(101u)]
    [TestCase(100u, TestName = "OwnerCountStartsOverWithoutAnythingNew")]
    public void OwnerCountStartsOver(uint dataRevision)
    {
        ZDO wolf = Known(owner: Me, ownerRevision: ushort.MaxValue, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 0, dataRevision);
        Assert.That(wolf.GetOwner() == Server && wolf.OwnerRevision == 0, "the server can't take the wolf any more");
    }

    [TestCase(Me, 6L)]
    [TestCase(Somebody, 5L)]
    public void ServerStillDecidesWhatIsInTheHold(long owner, long number)
    {
        ZDO box = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        ZDOExtraData.Set(box.m_uid, version, 5L);
        ZDOExtraData.Set(box.m_uid, ZDOVars.s_items, [1]);
        Receive(box, owner, owner == Me ? 6 : 7, dataRevision: 200, Hold(number, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 2 }));
    }

    // The game notes down what it sends
    private void Heard(ZDO zdo) =>
        server.m_zdos[zdo.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(zdo.DataRevision, zdo.OwnerRevision, Clock);

    // What the server got, and it has only the first thing in the hold
    private static (ZDOID, ushort, uint, long) ReadSent()
    {
        ZPackage update = sent[0];
        update.SetPos(0);
        Assert.That(update.ReadInt(), Is.Zero);

        (ZDOID, ushort, uint, long) said = (
            update.ReadZDOID(),
            update.ReadUShort(),
            update.ReadUInt(),
            update.ReadLong()
        );

        update.ReadVector3();
        Assert.That(HoldVersion.Read(update.ReadPackage()).Hold, Is.EqualTo(new byte[] { 1 }));
        Assert.That(update.ReadZDOID().IsNone());
        return said;
    }

    private static readonly int version = "itemsVersion".GetStableHashCode();

    private ZDO Box(long number, byte[]? items)
    {
        ZDO box = Known(owner: Me, ownerRevision: 6, dataRevision: 100);

        if (number != 0L)
            ZDOExtraData.Set(box.m_uid, version, number);

        if (items != null)
            ZDOExtraData.Set(box.m_uid, ZDOVars.s_items, items);

        return box;
    }

    private static void Playing(params long[] players)
    {
        var list = new List<ZNet.PlayerInfo>();
        foreach (long player in players)
            list.Add(new ZNet.PlayerInfo { m_characterID = new ZDOID(player, 1) });

        Set(ZNet.instance, "m_players", list);
    }

    private IEnumerable<ZDOID> Waiting() =>
        (HashSet<ZDOID>)AccessTools.Field(typeof(ZDOMan), "m_clientChangeQueue").GetValue(man);

    private static bool Create(ref ZDO? __result)
    {
        __result = created;
        return false;
    }

    private Dictionary<ZDOID, ZDO> Objects =>
        (Dictionary<ZDOID, ZDO>)AccessTools.Field(typeof(ZDOMan), "m_objectsByID").GetValue(man);

    private ZDO Known(long owner, int ownerRevision, uint dataRevision) =>
        ZdoLab.Known(man, new ZDOID(Server, 9), owner, ownerRevision, dataRevision);

    private void Receive(
        ZDO zdo,
        long owner,
        int ownerRevision,
        uint dataRevision,
        ZPackage? contents = null,
        Vector3 position = default
    ) => ZdoLab.Receive(man, connection, zdo, owner, ownerRevision, dataRevision, position, contents);

    private static bool Send(string method, object[] parameters)
    {
        if (method == "ZDOData")
            sent.Add((ZPackage)parameters[0]);

        return false;
    }
}
