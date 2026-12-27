using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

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
    private static float now;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private ZDOMan man = null!;
    private ZDOMan.ZDOPeer server = null!;
    private ZRpc connection = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        fixture.Patch(
            AccessTools.PropertyGetter(typeof(Time), "time"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Now))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZDOMan), "AddIfPortal"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Skip))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZNet), "IsServer"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(No))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZDO), "SetSector"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Skip))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZDOMan), "SetDirtySector"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Skip))
        );
        fixture.Patch(
            AccessTools.Method(typeof(ZRpc), "Invoke"),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Send))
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
        sent.Clear();
        now = 1f;
        connection = Fake<ZRpc>();
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = connection;
        peer.m_uid = Server;
        server = new ZDOMan.ZDOPeer { m_peer = peer };
        man = Fake<ZDOMan>();
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, Me);
        AccessTools.Field(typeof(ZDOMan), "m_objectsByID").SetValue(man, new Dictionary<ZDOID, ZDO>());
        AccessTools.Field(typeof(ZDOMan), "m_peers").SetValue(man, new List<ZDOMan.ZDOPeer> { server });
        AccessTools.Field(typeof(ZDOMan), "m_clientChangeQueue").SetValue(man, new HashSet<ZDOID>());
        Replace(typeof(ZDOMan), "s_instance", man);
        Replace(typeof(ZNet), "m_instance", Fake<ZNet>());
        Playing(Me, Somebody);
        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Verify();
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

    // Both take it at the same moment and count the same owners. The server only takes what nobody else wants
    [TestCase(Server, 101u)]
    [TestCase(0, 101u)]
    [TestCase(Server, 100u)]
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
    [TestCase(Somebody, 7)]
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

    [Test]
    public void OwnerCountStartsOverAfterItsLastNumber()
    {
        ZDO wolf = Known(owner: Me, ownerRevision: ushort.MaxValue, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 0, dataRevision: 101);
        Assert.That(wolf.GetOwner() == Server, "the server can't take the wolf any more");
    }

    // Until the update is read, something you've never seen before is yours and has had no owners yet
    [Test]
    public void ThingsYouSeeForTheFirstTimeKeepTheirOwner()
    {
        ZDO fresh = Known(owner: Me, ownerRevision: 0, dataRevision: 0);
        Objects.Remove(fresh.m_uid);
        fixture.Patch(
            AccessTools.Method(typeof(ZDOMan), "CreateNewZDO", [typeof(ZDOID), typeof(Vector3), typeof(int)]),
            prefix: new HarmonyMethod(typeof(TakeoverTests), nameof(Create))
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
        now += 63f;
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

    // The game only takes the owner when their number is higher, and here it starts over
    [Test]
    public void OwnerCountStartsOverWithoutAnythingNew()
    {
        ZDO wolf = Known(owner: Me, ownerRevision: ushort.MaxValue, dataRevision: 100);
        Receive(wolf, owner: Server, ownerRevision: 0, dataRevision: 100);
        Assert.That(wolf.GetOwner() == Server && wolf.OwnerRevision == 0, "the server can't take the wolf any more");
    }

    [TestCase(Me, 6L)]
    [TestCase(Somebody, 5L)]
    [TestCase(Me, 0L)]
    public void ServerStillDecidesWhatIsInTheHold(long owner, long number)
    {
        ZDO box = Known(owner: Me, ownerRevision: 6, dataRevision: 100);
        ZDOExtraData.Set(box.m_uid, version, number == 0L ? 0L : 5L);
        ZDOExtraData.Set(box.m_uid, ZDOVars.s_items, [1]);
        Receive(box, owner, owner == Me ? 6 : 7, dataRevision: 200, Hold(number, 1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 2 }));
    }

    // The game notes down what it sends
    private void Heard(ZDO zdo) =>
        server.m_zdos[zdo.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(zdo.DataRevision, zdo.OwnerRevision, now);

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

    private static ZPackage Hold(long number, params byte[] items)
    {
        const int longs = 1 << 5;
        const int byteArrays = 1 << 7;
        var contents = new ZPackage();
        contents.Write((ushort)(longs | byteArrays));
        contents.Write(0);
        contents.WriteNumItems(1);
        contents.Write(version);
        contents.Write(number);
        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_items);
        contents.Write(items);
        return contents;
    }

    private static void Playing(params long[] players)
    {
        var list = new List<ZNet.PlayerInfo>();
        foreach (long player in players)
            list.Add(new ZNet.PlayerInfo { m_characterID = new ZDOID(player, 1) });

        AccessTools.Field(typeof(ZNet), "m_players").SetValue(ZNet.instance, list);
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

    private ZDO Known(long owner, int ownerRevision, uint dataRevision)
    {
        ZDO zdo = Fake<ZDO>();
        zdo.m_uid = new ZDOID(Server, 9);
        ZDOExtraData.Release(zdo, zdo.m_uid);
        zdo.SetOwnerInternal(owner);
        zdo.OwnerRevision = (ushort)ownerRevision;
        zdo.DataRevision = dataRevision;
        Objects[zdo.m_uid] = zdo;
        return zdo;
    }

    private void Receive(ZDO zdo, long owner, int ownerRevision, uint dataRevision, ZPackage? contents = null)
    {
        if (contents == null)
        {
            contents = new ZPackage();
            contents.Write((ushort)0);
            contents.Write(0);
        }

        var update = new ZPackage();
        update.Write(0);
        update.Write(zdo.m_uid);
        update.Write((ushort)ownerRevision);
        update.Write(dataRevision);
        update.Write(owner);
        update.Write(Vector3.zero);
        update.Write(contents);
        update.Write(ZDOID.None);
        update.SetPos(0);
        AccessTools.Method(typeof(ZDOMan), "RPC_ZDOData").Invoke(man, [connection, update]);
    }

    private void Replace(Type type, string name, object value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));

        if (result is UnityEngine.Object)
            AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93001));

        return result;
    }

    private static bool Now(ref float __result)
    {
        __result = now;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Send(string method, object[] parameters)
    {
        if (method == "ZDOData")
            sent.Add((ZPackage)parameters[0]);

        return false;
    }

    private static bool Skip() => false;
}
