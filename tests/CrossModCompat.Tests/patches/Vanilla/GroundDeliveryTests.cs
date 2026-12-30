using System;
using System.Collections.Generic;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using static Fakes;
using static ZdoLab;

[TestFixture]
public sealed class GroundDeliveryTests
{
    private const string Fixture = "CrossModCompat.Tests.GroundDelivery";
    private const long Everybody = 0;
    private const long Server = 42;
    private const long Me = Server;
    private const long Alice = 43;
    private const long Bob = 44;
    private const long Carol = 45;

    private static readonly Vector3 here = new Vector3(100f, 30f, 0f);
    private static readonly Vector3 farAway = new Vector3(5000f, 30f, 0f);

    // Who got the change
    private static readonly List<long> receivers = [];
    private static readonly Dictionary<ZRpc, long> connections = [];
    private static ZNetView? loaded;
    private static bool isServer;

    private readonly ZdoLab lab = new(Fixture);
    private readonly List<ZNetPeer> players = [];
    private ZRoutedRpc router = null!;
    private ZDO zone = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        lab.Hook(AccessTools.Method(typeof(ZNet), "IsServer"), IsServer);
        lab.Hook(AccessTools.Method(typeof(ZDOMan), "ClientChanged"), Skip);
        lab.Hook(AccessTools.Method(typeof(ZNetScene), "FindInstance", [typeof(ZDO)]), Loaded);
        lab.Hook(AccessTools.Method(typeof(ZNetScene), "InActiveArea", [typeof(Vector3), typeof(Vector3)]), Near);
        lab.Hook(AccessTools.Method(typeof(ZRpc), "Invoke"), Send);
        lab.Hook(AccessTools.Method(typeof(TerrainComp), "DoOperation"), Apply);
        lab.Hook(AccessTools.Method(typeof(TerrainOp.Settings), "Deserialize"), Read);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        GroundDeliveryPatch.Group.Reset();
        lab.Dispose();
    }

    [SetUp]
    public void SetUp()
    {
        receivers.Clear();
        connections.Clear();
        players.Clear();
        loaded = null;
        isServer = true;

        foreach (long player in new[] { Alice, Bob, Carol })
            players.Add(Join(player));

        zone = Fake<ZDO>();
        zone.m_uid = new ZDOID(Server, 9);
        Set(zone, "m_position", here);
        ZDOMan man = Fake<ZDOMan>();
        Set(man, "m_sessionID", Server);
        Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO> { [zone.m_uid] = zone });
        ZNet net = Fake<ZNet>();
        Set(net, "m_peers", players);
        router = Fake<ZRoutedRpc>();
        Set(router, "m_server", true);
        Set(router, "m_id", Server);
        Set(router, "m_peers", players);
        lab.Replace(typeof(ZDOMan), "s_instance", man);
        lab.Replace(typeof(ZNet), "m_instance", net);
        lab.Replace(typeof(ZNetScene), "s_instance", Fake<ZNetScene>());
        GroundDeliveryPatch.Group.Reset();
        GroundDeliveryPatch.Prepare();
        GroundDeliveryPatch.Group.Confirm();
        Assert.That(GroundDeliveryPatch.Group.Enabled, "the group did not install");
    }

    [Test]
    public void OwnerWhoIsThereGetsTheChange()
    {
        zone.SetOwnerInternal(Bob);
        Swing(aimedAt: Bob);
        Assert.That(receivers, Is.EqualTo(new[] { Bob }));
        Assert.That(zone.GetOwner() == Bob);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SomebodyWhoIsThereGetsItWhenTheOwnerLeft(bool disconnected)
    {
        zone.SetOwnerInternal(Bob);

        if (disconnected)
            players.RemoveAt(1);
        else
            players[1].m_refPos = farAway;

        Swing(aimedAt: Bob);
        Assert.That(receivers, Is.EqualTo(new[] { Alice }), "the swing did nothing");
        Assert.That(zone.GetOwner() == Alice, "the next swing gets lost too");
    }

    [Test]
    public void NewOwnerGetsWhatWasMeantForTheOldOne()
    {
        zone.SetOwnerInternal(Carol);
        Swing(aimedAt: Bob);
        Assert.That(receivers, Is.EqualTo(new[] { Carol }));
    }

    [TestCase(Everybody)]
    [TestCase(Server)]
    [TestCase(Bob)]
    public void ServerOnlyKeepsWhatItCanDo(long aimedAt)
    {
        zone.SetOwnerInternal(Server);
        Swing(aimedAt);
        Assert.That(receivers, Is.EqualTo(new[] { Alice }), "a server without the ground there swallowed the swing");

        receivers.Clear();
        zone.SetOwnerInternal(Server);
        Load();
        Swing(aimedAt);
        Assert.That(receivers, Is.EqualTo(new[] { Server }), "a server that has the ground loaded gave it away");
    }

    [Test]
    public void ZoneWithoutOwnerGoesToOnePlayer()
    {
        zone.SetOwnerInternal(0);
        Swing(aimedAt: Everybody);
        Assert.That(receivers, Is.EqualTo(new[] { Alice }));
        Assert.That(zone.GetOwner() == Alice);

        receivers.Clear();
        zone.SetOwnerInternal(0);
        Load();
        Swing(aimedAt: Everybody);
        Assert.That(receivers, Is.EqualTo(new[] { Server }), "a server that has the ground loaded lost the swing");
    }

    // What the server passes on can get there before the news that the zone is yours
    [Test]
    public void PlayerTakesTheZoneWithTheChange()
    {
        PlayAsClient();
        Load();
        zone.SetOwnerInternal(Bob);
        Swing(aimedAt: Me);
        Assert.That(receivers, Is.EqualTo(new[] { Me }), "the swing did nothing");
        Assert.That(zone.GetOwner() == Me);
    }

    // The server picks who does it, and that can be you
    [Test]
    public void SwingInAZoneWithoutOwnerCountsOnce()
    {
        PlayAsClient();
        Load();
        zone.SetOwnerInternal(0);
        router.InvokeRoutedRPC(Everybody, zone.m_uid, "RPC_ApplyOperation", Change());
        Assert.That(receivers, Is.EqualTo(new[] { Alice, Bob, Carol }), "it counted before the server picked somebody");
        Assert.That(zone.GetOwner() == 0, "you took the zone before the server picked somebody");

        receivers.Clear();
        Swing(aimedAt: Me);
        Assert.That(receivers, Is.EqualTo(new[] { Me }));
    }

    // A server without this mod sends it to every player
    [Test]
    public void PlayerLeavesSwingsForEverybodyAlone()
    {
        PlayAsClient();
        Load();
        zone.SetOwnerInternal(0);
        Swing(aimedAt: Everybody);
        Assert.That(receivers, Is.Empty, "every player nearby does it");
        Assert.That(zone.GetOwner() == 0);
    }

    // The server can send it to you right after you went through a portal
    [Test]
    public void PlayerWhoLeftDoesNotTakeTheZone()
    {
        PlayAsClient();
        zone.SetOwnerInternal(Bob);
        Swing(aimedAt: Me);
        Assert.That(zone.GetOwner() == Bob);
    }

    private void PlayAsClient()
    {
        isServer = false;
        Set(router, "m_server", false);
    }

    private void Load()
    {
        loaded = Fake<ZNetView>();
        Set(loaded, "m_zdo", zone);
        Set(
            loaded,
            "m_functions",
            AccessTools.CreateInstance(AccessTools.Field(typeof(ZNetView), "m_functions").FieldType)
        );
        TerrainComp ground = Fake<TerrainComp>();
        Set(ground, "m_nview", loaded);
        loaded.Register(
            "RPC_ApplyOperation",
            AccessTools.MethodDelegate<Action<long, ZPackage>>(
                AccessTools.Method(typeof(TerrainComp), "RPC_ApplyOperation"),
                ground
            )
        );
    }

    private static ZPackage Change()
    {
        var change = new ZPackage();
        change.Write(here);
        change.Write(false);
        return change;
    }

    // Something Alice did gets here
    private void Swing(long aimedAt)
    {
        var data = new ZRoutedRpc.RoutedRPCData
        {
            m_senderPeerID = Alice,
            m_targetPeerID = aimedAt,
            m_targetZDO = zone.m_uid,
            m_methodHash = "RPC_ApplyOperation".GetStableHashCode(),
        };

        data.m_parameters.Write(Change());
        var message = new ZPackage();
        data.Serialize(message);
        message.SetPos(0);
        AccessTools.Method(typeof(ZRoutedRpc), "RPC_RoutedRPC").Invoke(router, [players[0].m_rpc, message]);
    }

    private static ZNetPeer Join(long id)
    {
        ZNetPeer peer = Fake<ZNetPeer>();
        peer.m_rpc = Fake<ZRpc>();
        peer.m_uid = id;
        peer.m_refPos = here;
        connections[peer.m_rpc] = id;
        return peer;
    }

    private static bool IsServer(ref bool __result)
    {
        __result = isServer;
        return false;
    }

    private static bool Loaded(ref ZNetView? __result)
    {
        __result = loaded;
        return false;
    }

    private static bool Send(ZRpc __instance)
    {
        receivers.Add(connections[__instance]);
        return false;
    }

    private static bool Apply()
    {
        receivers.Add(Me);
        return false;
    }

    private static bool Read(ref TerrainOp.Settings __result)
    {
        __result = new TerrainOp.Settings();
        return false;
    }
}
