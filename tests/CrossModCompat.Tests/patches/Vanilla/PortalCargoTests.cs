using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class PortalCargoTests
{
    private const string Fixture = "CrossModCompat.Tests.PortalCargo";
    private const long Server = 42;
    private const long Alice = 43;
    private const long Bob = 44;
    private const long Carol = 45;

    private static readonly Vector3 left = new Vector3(100f, 30f, 0f);
    private static readonly Vector3 arrived = new Vector3(5000f, 30f, 0f);

    private static readonly List<long> toldToDrop = [];
    private static readonly int Version = "itemsVersion".GetStableHashCode();
    private static float now;
    private static bool dedicated;

    // What the server gives away when it looks who's near everything, and to whom
    private static readonly List<(ZDO What, long Heir)> sweep = [];

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private ZDOMan man = null!;
    private ZDOMan.ZDOPeer alice = null!;
    private ZDOMan.ZDOPeer bob = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        Hook(AccessTools.PropertyGetter(typeof(Time), "time"), nameof(Now));
        Hook(AccessTools.Method(typeof(ZDOMan), "AddIfPortal"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZDO), "SetSector"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZDOMan), "ReleaseNearbyZDOS"), nameof(GiveAway));
        Hook(AccessTools.Method(typeof(ZNet), "IsServer"), nameof(Yes));
        Hook(AccessTools.Method(typeof(ZNet), "IsDedicated"), nameof(Dedicated));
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
        sweep.Clear();
        now = 1f;
        dedicated = true;
        alice = Player(Alice, arrived);
        bob = Player(Bob, left);
        man = Fake<ZDOMan>();
        Set("m_sessionID", Server);
        Set("m_objectsByID", new Dictionary<ZDOID, ZDO>());
        Set("m_peers", new List<ZDOMan.ZDOPeer> { alice, bob });
        Replace(typeof(ZDOMan), "s_instance", man);
        ZNet net = Fake<ZNet>();
        AccessTools.Field(typeof(ZNet), "m_peers").SetValue(net, new List<ZNetPeer> { alice.m_peer, bob.m_peer });
        Replace(typeof(ZNet), "m_instance", net);
        Replace(typeof(ZRoutedRpc), "s_instance", Fake<ZRoutedRpc>());
        Replace(typeof(Player), "m_localPlayer", null);
        TakeoverPatch.Group.Reset();
        TakeoverPatch.Prepare();
        TakeoverPatch.Verify();
        Assert.That(TakeoverPatch.Group.Enabled, "the group did not install");
    }

    // The server took the boat when Alice was gone or gave it to Bob, and it moved with the waves a few times since
    [TestCase(Server)]
    [TestCase(Bob)]
    public void BoatArrivesWithItsOwner(long heir)
    {
        ZDO boat = LostBy(Alice, heir);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 102);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat is still where Alice left");
        Assert.That(boat.OwnerRevision == 8, "Bob never hears of it");
        Assert.That(
            alice.ShouldSend(boat),
            "Alice's game still counts from before and nothing it says is taken any more"
        );
    }

    // The server gave it to Bob, and what he did with the hold last arrives when Alice has come out with the boat
    [Test]
    public void BoatArrivesWithWhatBobLeftInTheHold()
    {
        ZDO boat = WithHold(LostBy(Alice, Bob), 1, 2);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 112, Goods(1, 2));
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 148, Goods(1));
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back to the dock");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.DataRevision > 148 && alice.ShouldSend(boat), "Alice never hears what Bob did");
    }

    // Alice's game sends the boat once more from the dock when they're already on their way
    [Test]
    public void DepartureIsNotTheLanding()
    {
        ZDO boat = EmptiedByBob();
        ZPackage before = Contents(hold: [1, 2], saddle: 1, health: 100f, turned: Vector3.zero);
        Receive(alice, boat, left, boat.OwnerRevision, dataRevision: 130, before);
        Receive(alice, boat, left, boat.OwnerRevision, dataRevision: 131, before);
        Assert.That(boat.GetOwner(), Is.EqualTo(Server), "Alice isn't there any more");
        Receive(alice, boat, arrived, boat.OwnerRevision, dataRevision: 132, before);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat stays behind");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
    }

    // Bob gave it to the server when Alice took it. With nobody left at the dock, the server passes it on to nobody
    // before they've come out
    [TestCase(true)]
    [TestCase(false)]
    public void BoatArrivesWhenTheServerGaveItUpInTheMeantime(bool first)
    {
        ZDO boat = WithHold(Known(Bob, ownerRevision: 7, dataRevision: 141), 1, 2);
        Receive(bob, boat, left, ownerRevision: 8, dataRevision: 142, Goods(1), owner: Server);

        if (first)
            boat.SetOwner(0);

        // Their game sends the boat once more from the dock
        Receive(alice, boat, left, ownerRevision: 8, dataRevision: 145, Goods(1, 2));

        if (!first)
            boat.SetOwner(0);

        Receive(alice, boat, arrived, ownerRevision: 8, dataRevision: 151, Goods(1, 2));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat stays behind");
        Assert.That(toldToDrop, Is.Empty);
    }

    // The same while the server still takes Alice for being at the dock
    [Test]
    public void LandingOnlyBringsThePlaceUntilAliceHasHeardOfTheRest()
    {
        alice.m_peer.m_refPos = left;
        ZDO boat = EmptiedByBob();
        ZPackage before = Contents(hold: [1, 2], saddle: 1, health: 100f, turned: Vector3.zero);
        Receive(alice, boat, left, boat.OwnerRevision, dataRevision: 102, before);
        Assert.That(boat.GetOwner(), Is.EqualTo(Alice));
        alice.m_peer.m_refPos = arrived;
        Receive(alice, boat, arrived, ownerRevision: 7, dataRevision: 160, before);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "only Alice sees the boat there");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
    }

    // Bob, Carol and Bob again, all with the same number
    [Test]
    public void BoatStaysWhenItWentToSomebodyElseAndBack()
    {
        ZDOMan.ZDOPeer carol = Player(Carol, left);
        ((List<ZDOMan.ZDOPeer>)AccessTools.Field(typeof(ZDOMan), "m_peers").GetValue(man)).Add(carol);
        ZDO boat = LostBy(Alice, Bob);
        Receive(carol, boat, left, ownerRevision: 7, dataRevision: 135);
        Assert.That(boat.GetOwner(), Is.EqualTo(Carol));
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 136);
        Assert.That(boat.GetOwner(), Is.EqualTo(Bob));
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 110);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Bob, "the boat left with what Carol did to it");
    }

    // Bob had it for a while and could have changed anything
    [Test]
    public void BoatStaysWhenItChangedHandsMoreThanOnce()
    {
        ZDO boat = LostBy(Alice, Bob);
        boat.SetOwner(Server);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 102);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Server, "the boat left with what Bob did to it");
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }), "Alice still sees the boat next to them");
    }

    // Both took it at the same moment and count the same owners, but the server gave it to Bob
    [Test]
    public void BoatStaysWhenTheServerTookItFromSomebodyElse()
    {
        ZDO boat = LostBy(Bob, Server);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 400);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Server, "Bob's boat is gone");
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }), "Alice still sees the boat next to them");
    }

    [TestCase(6)]
    [TestCase(7)]
    public void BoatStaysWhenAliceComesMuchTooLate(int ownerRevision)
    {
        ZDO boat = LostBy(Alice, Server);
        now += 600f;
        Receive(alice, boat, arrived, ownerRevision, dataRevision: 102);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Server);
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }));
    }

    // The server gave it to Bob, and he emptied the hold and took the saddle at the old place. Alice's game only knows
    // how it was before, and moves the boat many more times until it hears back
    [Test]
    public void WhatHappenedAtTheOldPlaceStaysThatWay()
    {
        ZDO boat = WithHold(LostBy(Alice, Bob), 1, 2);
        ZPackage emptied = Contents(hold: [1], saddle: 0, health: 75f, turned: Vector3.zero);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 131, emptied);
        ZPackage before = Contents(hold: [1, 2], saddle: 1, health: 100f, turned: new Vector3(0f, 90f, 0f));
        uint count = 102;

        for (int i = 0; i < 1000; i++)
            Receive(alice, boat, arrived + new Vector3(i * 0.01f, 0f, 0f), ownerRevision: 6, ++count, before);

        Assert.That(
            AccessTools.Field(typeof(ZDO), "m_rotation").GetValue(boat),
            Is.EqualTo(new Vector3(0f, 90f, 0f)),
            "the boat faces the wrong way"
        );
        Assert.That(boat.DataRevision > count, "Alice's game has newer contents and ignores these");
        Assert.That(alice.ShouldSend(boat), "Alice never hears what Bob did");
        AssertBobsWork();

        // From here on Alice's game has what the server has, and counts from there
        ZPackage after = Contents(hold: [1, 3], saddle: 0, health: 75f, turned: Vector3.zero, boat.GetLong(Version));
        Receive(alice, boat, arrived + Vector3.right, boat.OwnerRevision, boat.DataRevision + 1, after);
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 3 }), "Alice can't use the hold");
        Assert.That(boat.GetPosition() == arrived + Vector3.right, "the boat stands still");
        Assert.That(toldToDrop, Is.Empty);

        void AssertBobsWork()
        {
            Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
            Assert.That(boat.GetInt(ZDOVars.s_haveSaddleHash), Is.Zero, "the saddle is there twice");
            Assert.That(boat.GetFloat(ZDOVars.s_health), Is.EqualTo(75f), "it healed on the way");
        }
    }

    // The server gave Bob the boat, and his game sent this before it heard that Alice brought it along
    [Test]
    public void LateNewsFromTheOldPlaceDoesNotTakeTheBoatBack()
    {
        ZDO boat = LostBy(Alice, Bob);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 102);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 200);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back to the dock");
        Assert.That(toldToDrop, Is.EqualTo(new[] { Bob }), "Bob still sees the boat at the dock");
    }

    [Test]
    public void LateNewsDoesNotTakeTheBoatBackFromNearbyEither()
    {
        ZDO boat = LostBy(Alice, Bob);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 102);
        bob.m_peer.m_refPos = arrived;
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 200);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back to the dock");
    }

    // Bob took it from the server, or from Alice before the server noticed that they're gone
    [TestCase(true)]
    [TestCase(false)]
    public void BoatStaysWithSomebodyWhoUsedItInTheMeantime(bool noticed)
    {
        ZDO boat = noticed ? LostBy(Alice, Server) : Known(Alice, ownerRevision: 6, dataRevision: 130);
        int taken = boat.OwnerRevision + 1;
        alice.m_zdos[boat.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(101, 6, 1f);
        Receive(bob, boat, left, taken, dataRevision: 131);
        Assert.That(boat.GetOwner() == Bob, "Bob can't take the boat at all");
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 400);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Bob, "Bob's boat is gone");
        Assert.That(
            boat.OwnerRevision == taken && boat.DataRevision == 131,
            "Bob's own game counts from other numbers now"
        );
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }), "Alice still sees the boat next to them");
        Assert.That(alice.ShouldSend(boat), "Alice never sees the boat again");
    }

    // The server took it, and Bob did the same before he heard of that. So he ends up with the server's number
    [Test]
    public void BoatStaysWithSomebodyWhoTookItTogetherWithTheServer()
    {
        ZDO boat = LostBy(Alice, Server);
        Receive(bob, boat, left, boat.OwnerRevision, dataRevision: 131);
        Assert.That(boat.GetOwner() == Bob, "Bob can't take the boat at all");
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 400);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Bob, "Bob's boat is gone");
    }

    [Test]
    public void BoatStaysWhileSomebodyLooksIntoTheHold()
    {
        ZDO boat = LostBy(Alice, Bob);
        ZDOExtraData.Set(boat.m_uid, ZDOVars.s_inUse, 1);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 400);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Bob, "the hold left while Bob was in it");
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }));
    }

    // Bob was the last one to steer it, and his game sent this before it heard that Alice has it now
    [Test]
    public void LateNewsFromTheLastOwnerDoesNotUndoATakeover()
    {
        ZDO boat = Known(Alice, ownerRevision: 7, dataRevision: 130);
        Receive(bob, boat, left + Vector3.right, ownerRevision: 6, dataRevision: 131);
        Assert.That(boat.GetOwner() == Alice && boat.OwnerRevision == 7, "the boat is Bob's again");
        Assert.That(boat.GetPosition() == left + Vector3.right, "Bob's last move got lost");
        Assert.That(bob.ShouldSend(boat), "Bob never hears that it's Alice's now");
    }

    // Alice took it from Bob at the same moment as the server did, so both count the same owners
    [TestCase(Server, true)]
    [TestCase(0, true)]
    [TestCase(0, false)]
    public void BoatArrivesWhenNobodyElseWantedIt(long heir, bool onDedicated)
    {
        dedicated = onDedicated;
        ZDO boat = WithHold(LostBy(Bob, heir), 1, 2);
        boat.Set(ZDOVars.s_items, [1]);
        ZPackage before = Contents(hold: [1, 2], saddle: 0, health: 100f, turned: Vector3.zero);
        Receive(alice, boat, arrived, boat.OwnerRevision, dataRevision: 102, before);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "only Alice sees the boat there");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.OwnerRevision == 8 && alice.ShouldSend(boat), "nobody hears whose boat it is");
        Assert.That(toldToDrop, Is.Empty);
    }

    // The same while Alice is still on deck. The game would go with the newer contents, and that's whoever moved it last
    [TestCase(Server)]
    [TestCase(0)]
    public void TakeoverCountsWhenTheServerDidTheSame(long heir)
    {
        alice.m_peer.m_refPos = left;
        ZDO boat = LostBy(Bob, heir);
        Receive(alice, boat, left, boat.OwnerRevision, dataRevision: 102);
        Assert.That(boat.GetOwner(), Is.EqualTo(Alice), "Alice's game drops the boat before they leave");
        Assert.That(boat.DataRevision, Is.GreaterThan(130), "whoever heard of the server first keeps it that way");
        Assert.That(alice.ShouldSend(boat) && bob.ShouldSend(boat), "nobody hears whose boat it is");
    }

    // Bob gave it to the server when Alice had taken it already
    [TestCase(Server, 131u)]
    [TestCase(0, 131u)]
    [TestCase(Server, 130u)]
    public void HandingItToTheServerDoesNotUndoATakeover(long heir, uint dataRevision)
    {
        ZDO boat = Known(Alice, ownerRevision: 7, dataRevision: 130);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision, owner: heir);
        Assert.That(boat.GetOwner(), Is.EqualTo(Alice), "Alice's game drops the boat before they leave");
        // A game without this mod only listens to a higher number
        Assert.That(boat.DataRevision > dataRevision && bob.ShouldSend(boat), "Bob never hears that it's Alice's now");
    }

    // Bob let Alice into the hold when the server had just taken the boat
    [Test]
    public void HandingItToAliceCountsWhenTheServerDidTheSame()
    {
        alice.m_peer.m_refPos = left;
        ZDO boat = LostBy(Bob, Server);
        Receive(bob, boat, left, boat.OwnerRevision, dataRevision: 130, owner: Alice);
        Assert.That(boat.GetOwner(), Is.EqualTo(Alice), "the hold closes again");
        Assert.That(boat.DataRevision, Is.GreaterThan(130), "Alice's game doesn't listen");
    }

    // The game only sends a higher number, and the count starts over
    [Test]
    public void EverybodyHearsOfTheOwnerAfterTheLastNumber()
    {
        ZDO boat = Known(Alice, ushort.MaxValue, dataRevision: 130);
        alice.m_zdos[boat.m_uid] = new ZDOMan.ZDOPeer.PeerZDOInfo(130, ushort.MaxValue, 1f);
        boat.SetOwner(Server);
        Assert.That(
            boat.OwnerRevision == 0 && alice.ShouldSend(boat),
            "Alice never hears that it isn't theirs any more"
        );
    }

    // On a hosted world the host's own boat has nobody to send it
    [TestCase(true, Bob)]
    [TestCase(true, 0)]
    [TestCase(false, Bob)]
    public void BoatOfTheHostWaitsForThem(bool traveling, long heir)
    {
        dedicated = false;
        Player host = Fake<Player>();
        AccessTools.Field(typeof(Player), "m_teleporting").SetValue(host, traveling);
        AccessTools.Field(typeof(Player), "m_teleportCooldown").SetValue(host, traveling ? 0f : 60f);
        Replace(typeof(Player), "m_localPlayer", host);
        ZNetScene scene = Fake<ZNetScene>();
        AccessTools.Field(typeof(ZNetScene), "m_instances").SetValue(scene, new Dictionary<ZDO, ZNetView>());
        AccessTools.Field(typeof(ZNetScene), "m_namedPrefabs").SetValue(scene, new Dictionary<int, GameObject>());
        Replace(typeof(ZNetScene), "s_instance", scene);
        ZDO wolf = Known(Server, ownerRevision: 7, dataRevision: 130);
        ZDOExtraData.Set(wolf.m_uid, ZDOVars.s_tamed, 1);
        ZDO boar = Known(Server, ownerRevision: 7, dataRevision: 130, id: 10);
        Sweep((wolf, heir), (boar, heir));
        Assert.That(wolf.GetOwner(), Is.EqualTo(traveling ? Server : heir));
        Assert.That(boar.GetOwner(), Is.EqualTo(heir), "wild animals stand still until the host is back");

        // Somebody asked for it, and they're told that they can have it
        wolf.SetOwner(Bob);
        Assert.That(wolf.GetOwner(), Is.EqualTo(Bob));
    }

    // The host can want the boat too, or the server only looked who's near it
    [TestCase(true)]
    [TestCase(false)]
    public void BoatStaysWithTheHostWhoTookIt(bool wanted)
    {
        dedicated = false;
        ZDO boat = Known(Alice, ownerRevision: 6, dataRevision: 130);

        if (wanted)
            boat.SetOwner(Server);
        else
            Sweep((boat, Server));

        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 132);
        Assert.That(boat.GetOwner(), Is.EqualTo(wanted ? Server : Alice));
        Assert.That(boat.GetPosition(), Is.EqualTo(wanted ? left : arrived));
    }

    // On a hosted world, what belongs to the server is what the host uses
    [TestCase(Bob, true)]
    [TestCase(Server, false)]
    public void BoatStaysWithSomebodyWhoTookItAtTheSameMoment(long other, bool onDedicated)
    {
        dedicated = onDedicated;
        ZDO boat = Known(other, ownerRevision: 7, dataRevision: 130);
        Receive(alice, boat, arrived, ownerRevision: 7, dataRevision: 400);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == other, "somebody lost their boat");
        Assert.That(toldToDrop, Is.EqualTo(new[] { Alice }), "Alice still sees the boat next to them");
    }

    [Test]
    public void OldNewsAboutSomethingLeftBehindStaysOldNews()
    {
        ZDO boat = LostBy(Alice, Server);
        Receive(alice, boat, left + Vector3.right, ownerRevision: 6, dataRevision: 102);
        Assert.That(boat.GetPosition() == left && boat.GetOwner() == Server);
        Assert.That(toldToDrop, Is.Empty);
    }

    [Test]
    public void OwnerCountCanStartOverOnTheWay()
    {
        ZDO boat = LostBy(Alice, Server, ownerRevision: ushort.MaxValue);
        Receive(alice, boat, arrived, ushort.MaxValue, dataRevision: 102);
        Receive(alice, boat, arrived + Vector3.right, ushort.MaxValue, dataRevision: 103);
        Assert.That(boat.GetOwner() == Alice && boat.OwnerRevision == 1, "the old number counts as the newer one");
        Assert.That(alice.ShouldSend(boat), "Alice never hears of the new number");
    }

    // Bob took something out and gave the boat to the server. Alice's game hadn't heard of either when it took the boat
    [Test]
    public void TakeoverDoesNotBringBackWhatWasTakenOut()
    {
        alice.m_peer.m_refPos = left;
        ZDO boat = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 130), 1, 2);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 131, Goods(1), owner: Server);
        Receive(alice, boat, left + Vector3.right, ownerRevision: 7, dataRevision: 132, Goods(1, 2));
        // Their game counts on until it hears back
        Receive(alice, boat, left + Vector3.right, ownerRevision: 7, dataRevision: 150, Goods(1, 2));

        Assert.That(boat.GetOwner() == Alice && boat.OwnerRevision == 7, "Alice can't take the boat");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.DataRevision > 150 && alice.ShouldSend(boat), "Alice never hears what Bob did");
    }

    // Alice's game can be more than one update behind when it takes the boat, and Bob doesn't have to give it away
    [TestCase(true)]
    [TestCase(false)]
    public void TakeoverDoesNotBringBackWhatWasTakenOutEarlier(bool tied)
    {
        alice.m_peer.m_refPos = left;
        ZDO boat = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 130), 1, 2, 3);
        Receive(bob, boat, left, ownerRevision: 6, dataRevision: 131, Goods(1, 2));
        Receive(bob, boat, left, tied ? 7 : 6, dataRevision: 132, Goods(1), owner: tied ? Server : Bob);
        Receive(alice, boat, left, ownerRevision: 7, dataRevision: 133, Goods(1, 2, 3));
        Assert.That(boat.GetOwner() == Alice && boat.OwnerRevision == 7, "Alice can't take the boat");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(alice.ShouldSend(boat), "Alice never hears what Bob did");
    }

    // Mods that stack your items into a box take it and fill it in one go
    [TestCase(true)]
    [TestCase(false)]
    public void TakeoverBringsWhatItPutIn(bool tied)
    {
        alice.m_peer.m_refPos = left;
        ZDO box = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 130), 1, 2);
        Receive(bob, box, left, tied ? 7 : 6, dataRevision: 131, Goods(1), owner: tied ? Server : Bob);
        long seen = box.GetLong(Version);
        ZPackage filled = Contents(hold: [1, 3], saddle: 0, health: 100f, turned: Vector3.zero, seen);
        Receive(alice, box, left, ownerRevision: 7, dataRevision: 132, filled);
        long version = box.GetLong(Version);

        // Their game never hears of the new number and keeps sending the one it had
        Receive(alice, box, left, ownerRevision: 7, dataRevision: 133, filled);
        Assert.That(box.GetOwner(), Is.EqualTo(Alice));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 3 }), "what Alice put in is gone");
        Assert.That(version, Is.Not.EqualTo(seen), "nobody can tell that the box changed");
        Assert.That(box.GetLong(Version), Is.EqualTo(version), "the number went back");
    }

    // The server took it from Bob, and what he did last arrives when Alice has come out with the boat
    [Test]
    public void LastEditCountsAfterTheBoatWentOn()
    {
        ZDO boat = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 130), 1, 2);
        boat.SetOwner(Server);
        Receive(alice, boat, arrived, boat.OwnerRevision, dataRevision: 141, Goods(1, 2));
        Assert.That(boat.GetOwner(), Is.EqualTo(Alice));

        // He gave it to the server as well, because something there had asked for it
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 144, Goods(1), owner: Server);
        Receive(alice, boat, arrived, ownerRevision: 7, dataRevision: 145, Goods(1, 2));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back");
        Assert.That(alice.ShouldSend(boat), "Alice never hears what Bob did");
    }

    // Alice opens the hold right after they came out, before their game has heard back
    [TestCase(Server)]
    [TestCase(Bob)]
    public void AliceCanUseTheHoldRightAway(long heir)
    {
        ZDO boat = WithHold(Known(Alice, ownerRevision: 6, dataRevision: 130), 1, 2);
        Sweep((boat, heir));
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141, Goods(1, 2));
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 143, Goods(1));

        // His game hands it over without having heard of that
        if (heir == Bob)
            Receive(bob, boat, left, ownerRevision: 8, dataRevision: 148, Goods(1, 2), owner: Server);

        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 144, Goods(1));
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat stays behind");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Alice took is back");
    }

    // The server's first answer reaches Alice between two things they take out, and it still has both in it
    [Test]
    public void AliceCanKeepUsingTheHold()
    {
        ZDO boat = WithHold(LostBy(Alice, Server), 1, 2);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141, Goods(1, 2));
        uint answer = boat.DataRevision;
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 143, Goods(1));

        // Their game counts on from the answer now, and sends what was in it for as long as they don't touch the hold
        Receive(alice, boat, arrived, boat.OwnerRevision, answer + 1, Goods(1, 2));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Alice took first is back");

        Receive(alice, boat, arrived, boat.OwnerRevision, answer + 3, Goods());
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.Empty, "what Alice took then is back");
    }

    // The hold looks like it did before then, and Alice's game never heard of the number in between
    [TestCase(true)]
    [TestCase(false)]
    public void AliceCanPutItBack(bool landed)
    {
        ZDO box = WithHold(landed ? LostBy(Alice, Server) : Known(Alice, ownerRevision: 6, dataRevision: 130), 1, 2);
        Vector3 place = landed ? arrived : left;
        Receive(alice, box, place, ownerRevision: 6, dataRevision: 141, Goods(1, 2));
        Receive(alice, box, place, ownerRevision: 6, dataRevision: 143, Goods(1));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Alice took is back");

        Receive(alice, box, place, ownerRevision: 6, dataRevision: 145, Goods(1, 2));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1, 2 }), "what Alice put back is gone");
    }

    // Alice is quick, and the answer to the landing is still on its way after five of them
    [Test]
    public void AnswerThatTakesLongDoesNotBringAnythingBack()
    {
        ZDO boat = WithHold(LostBy(Alice, Server), 1, 2, 3, 4, 5, 6);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141, Goods(1, 2, 3, 4, 5, 6));
        uint answer = boat.DataRevision;
        uint count = 142;

        foreach (byte[] rest in new byte[][] { [1, 2, 3, 4, 5], [1, 2, 3, 4], [1, 2, 3], [1, 2], [1] })
            Receive(alice, boat, arrived, ownerRevision: 6, count++, Goods(rest));

        Receive(alice, boat, arrived, boat.OwnerRevision, answer + 1, Goods(1, 2, 3, 4, 5, 6));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Alice took is back");
    }

    // The host put something in and took it out again, and Alice's game only knows how it was before
    [Test]
    public void AliceCanUseABoxThatLooksLikeItDidBefore()
    {
        alice.m_peer.m_refPos = left;
        ZDO box = WithHold(Known(Server, ownerRevision: 6, dataRevision: 130), 1);
        box.Set(ZDOVars.s_items, [1, 2]);
        box.Set(ZDOVars.s_items, [1]);
        Receive(alice, box, left, ownerRevision: 7, dataRevision: 133, Goods(1));
        Receive(alice, box, left, ownerRevision: 7, dataRevision: 134, Goods());
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.Empty, "what Alice took is back");
    }

    // "Take all" takes the box and empties it in one go. The server is further than Alice's game, but not with the items
    [TestCase(6, 131u)]
    [TestCase(6, 135u)]
    [TestCase(7, 131u)]
    [TestCase(7, 135u)]
    public void ClaimCountsWhenTheServerIsFurther(int serverRevision, uint serverData)
    {
        alice.m_peer.m_refPos = left;
        ZDO box = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 130), 1, 2);

        if (serverRevision == 7)
            box.SetOwner(Server);

        box.DataRevision = serverData;
        Receive(alice, box, left, ownerRevision: 7, dataRevision: 131, Goods());
        Assert.That(box.GetOwner(), Is.EqualTo(Alice));
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.Empty, "what Alice took is back");
        Assert.That(alice.ShouldSend(box), "Alice never hears the new numbers");
    }

    // Nothing was ever in it, so there's nothing written down about what's in it either
    [Test]
    public void FirstThingInANewBoxCounts()
    {
        ZDO boat = LostBy(Alice, Bob);
        ZDOExtraData.Set(boat.m_uid, ZDOVars.s_addedDefaultItems, 1);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 132, Goods(1));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob put in is gone");
    }

    // The server had it for a moment between Alice and Carol
    [Test]
    public void LastEditCountsAfterItWentOnTwice()
    {
        ZDO boat = WithHold(LostBy(Alice, Bob), 1, 2);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141, Goods(1, 2));
        boat.SetOwner(Server);
        boat.SetOwner(Carol);
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 132, Goods(1));
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
        Assert.That(boat.GetOwner(), Is.EqualTo(Carol));
    }

    // Like DepartureIsNotTheLanding, but the server has already passed the boat on to nobody
    [Test]
    public void DepartureIsNotTheLandingWhenTheServerGaveItUp()
    {
        ZDO boat = EmptiedByBob();
        boat.SetOwner(0L);
        Receive(alice, boat, left, ownerRevision: 7, dataRevision: 145, Goods(1, 2));
        Assert.That(alice.m_forceSend, Is.Empty, "Alice's game drops it before they come out");
        Receive(alice, boat, arrived, ownerRevision: 7, dataRevision: 151, Goods(1, 2));
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat stays behind");
        Assert.That(boat.GetByteArray(ZDOVars.s_items), Is.EqualTo(new byte[] { 1 }), "what Bob took is back");
    }

    // The server had given it to Alice before they came out with it, and Bob's game hadn't heard of that
    [TestCase(141u)]
    [TestCase(190u)]
    public void BoatThatWasAliceAlreadyStaysThere(uint dataRevision)
    {
        ZDO boat = LostBy(Bob, Alice);
        boat.DataRevision = 146;
        Receive(alice, boat, arrived, ownerRevision: 7, dataRevision);
        Assert.That(boat.GetPosition(), Is.EqualTo(arrived));
        Receive(bob, boat, left, ownerRevision: 6, dataRevision: 147);
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back to the dock");
    }

    // The world around the host only goes a moment after they do
    [Test]
    public void BoatOfTheHostWaitsForThemWhileItIsStillThere()
    {
        dedicated = false;
        Player host = Fake<Player>();
        AccessTools.Field(typeof(Player), "m_teleporting").SetValue(host, true);
        Replace(typeof(Player), "m_localPlayer", host);
        ZDO wolf = Known(Server, ownerRevision: 7, dataRevision: 130);
        ZDOExtraData.Set(wolf.m_uid, ZDOVars.s_tamed, 1);
        ZNetScene scene = Fake<ZNetScene>();

        AccessTools
            .Field(typeof(ZNetScene), "m_instances")
            .SetValue(scene, new Dictionary<ZDO, ZNetView> { [wolf] = Fake<ZNetView>() });

        Replace(typeof(ZNetScene), "s_instance", scene);

        AccessTools.Field(typeof(ZNet), "m_referencePosition").SetValue(ZNet.instance, arrived);
        Sweep((wolf, Bob));
        Assert.That(wolf.GetOwner(), Is.EqualTo(Server), "the wolf stays behind");

        // They haven't left yet
        AccessTools.Field(typeof(ZNet), "m_referencePosition").SetValue(ZNet.instance, left);
        Sweep((wolf, Bob));
        Assert.That(wolf.GetOwner(), Is.EqualTo(Bob));
    }

    // Bob could still have something in there that the server hasn't heard of
    [Test]
    public void DockKeepsAHoldThatIsNotSentYet()
    {
        ZDO boat = WithHold(LostBy(Alice, Bob), 1, 2);
        Receive(alice, boat, arrived, ownerRevision: 6, dataRevision: 141, Goods(1, 2));
        Receive(bob, boat, left, ownerRevision: 7, dataRevision: 148, Goods(1, 2));
        Assert.That(toldToDrop, Is.Empty, "Bob's last change goes away with the boat");
        Assert.That(boat.GetPosition() == arrived && boat.GetOwner() == Alice, "the boat went back to the dock");
        Assert.That(boat.DataRevision > 148 && bob.ShouldSend(boat), "Bob still sees the boat at the dock");
    }

    // The server is further with the rest, and then the game compares the numbers as they are
    [Test]
    public void OwnerCountCanStartOverWhenTheServerIsFurther()
    {
        alice.m_peer.m_refPos = left;
        ZDO box = WithHold(Known(Bob, ushort.MaxValue, dataRevision: 135), 1, 2);
        Receive(alice, box, left, ownerRevision: 0, dataRevision: 132, Goods());
        Assert.That(box.GetOwner() == Alice && box.OwnerRevision == 0, "Alice can't take the box");
        Receive(bob, box, left, ushort.MaxValue, dataRevision: 136, Goods(1, 2));
        Assert.That(box.GetOwner() == Alice && box.OwnerRevision == 0, "the box is Bob's again");
        Assert.That(box.GetByteArray(ZDOVars.s_items), Is.Empty, "what Alice took is back");
    }

    // Both games think that it's theirs until one of them hears a higher number
    [TestCase(Bob, true)]
    [TestCase(Server, false)]
    public void SomebodyHearsAboutATie(long other, bool onDedicated)
    {
        dedicated = onDedicated;
        alice.m_peer.m_refPos = left;
        ZDO boat = Known(other, ownerRevision: 7, dataRevision: 130);
        Receive(alice, boat, left, ownerRevision: 7, dataRevision: 130);
        Assert.That(boat.GetOwner(), Is.EqualTo(other));
        Assert.That(boat.DataRevision, Is.GreaterThan(130), "Alice's game doesn't listen");
    }

    private void Sweep(params (ZDO What, long Heir)[] entries)
    {
        sweep.AddRange(entries);
        AccessTools.Method(typeof(ZDOMan), "ReleaseZDOS").Invoke(man, [3f]);
        Assert.That(sweep, Is.Empty, "the server didn't look");
    }

    private static bool GiveAway()
    {
        foreach ((ZDO what, long heir) in sweep)
            what.SetOwner(heir);

        sweep.Clear();
        return false;
    }

    private static ZPackage Goods(params byte[] items) =>
        Contents(items, saddle: 0, health: 100f, turned: Vector3.zero);

    private ZDO LostBy(long player, long heir, int ownerRevision = 6)
    {
        ZDO zdo = Known(player, ownerRevision, dataRevision: 130);
        Sweep((zdo, heir));
        return zdo;
    }

    // Bob took one of two things out of the hold, and then the server took the boat. Alice's game hasn't heard of either
    private ZDO EmptiedByBob()
    {
        ZDO boat = WithHold(Known(Bob, ownerRevision: 6, dataRevision: 129), 1, 2);
        Receive(bob, boat, left, ownerRevision: 6, dataRevision: 130, Goods(1));
        boat.SetOwner(Server);
        return boat;
    }

    // The game marks everything with a hold like this
    private static ZDO WithHold(ZDO zdo, params byte[] items)
    {
        ZDOExtraData.Set(zdo.m_uid, ZDOVars.s_addedDefaultItems, 1);
        ZDOExtraData.Set(zdo.m_uid, ZDOVars.s_items, items);
        return zdo;
    }

    private ZDO Known(long owner, int ownerRevision, uint dataRevision, uint id = 9)
    {
        ZDO zdo = Fake<ZDO>();
        zdo.m_uid = new ZDOID(Server, id);
        ZDOExtraData.Release(zdo, zdo.m_uid);
        zdo.SetOwnerInternal(owner);
        AccessTools.Field(typeof(ZDO), "m_position").SetValue(zdo, left);
        zdo.OwnerRevision = (ushort)ownerRevision;
        zdo.DataRevision = dataRevision;
        var known = (Dictionary<ZDOID, ZDO>)AccessTools.Field(typeof(ZDOMan), "m_objectsByID").GetValue(man);
        known[zdo.m_uid] = zdo;
        return zdo;
    }

    private void Receive(
        ZDOMan.ZDOPeer sender,
        ZDO zdo,
        Vector3 position,
        int ownerRevision,
        uint dataRevision,
        ZPackage? contents = null,
        long? owner = null
    )
    {
        var update = new ZPackage();
        update.Write(0);
        update.Write(zdo.m_uid);
        update.Write((ushort)ownerRevision);
        update.Write(dataRevision);
        update.Write(owner ?? sender.m_peer.m_uid);
        update.Write(position);
        update.Write(contents ?? Contents());
        update.Write(ZDOID.None);
        update.SetPos(0);
        AccessTools.Method(typeof(ZDOMan), "RPC_ZDOData").Invoke(man, [sender.m_peer.m_rpc, update]);
    }

    private static ZPackage Contents()
    {
        var contents = new ZPackage();
        contents.Write((ushort)0);
        contents.Write(0);
        return contents;
    }

    // Every game sends back the number that came with the hold it has
    private static ZPackage Contents(byte[] hold, int saddle, float health, Vector3 turned, long version = 0L)
    {
        const int floats = 1 << 1;
        const int ints = 1 << 4;
        const int longs = 1 << 5;
        const int byteArrays = 1 << 7;
        const int rotation = 1 << 12;
        var contents = new ZPackage();
        contents.Write((ushort)(floats | ints | (version != 0L ? longs : 0) | byteArrays | rotation));
        contents.Write(0);
        contents.Write(turned);
        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_health);
        contents.Write(health);
        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_haveSaddleHash);
        contents.Write(saddle);

        if (version != 0L)
        {
            contents.WriteNumItems(1);
            contents.Write(Version);
            contents.Write(version);
        }

        contents.WriteNumItems(1);
        contents.Write(ZDOVars.s_items);
        contents.Write(hold);
        return contents;
    }

    private static ZDOMan.ZDOPeer Player(long id, Vector3 position)
    {
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = Fake<ZRpc>();
        peer.m_uid = id;
        peer.m_refPos = position;
        return new ZDOMan.ZDOPeer { m_peer = peer };
    }

    private void Set(string name, object value) => AccessTools.Field(typeof(ZDOMan), name).SetValue(man, value);

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(PortalCargoTests), prefix));

    private void Replace(Type type, string name, object? value)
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

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Dedicated(ref bool __result)
    {
        __result = dedicated;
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
}
