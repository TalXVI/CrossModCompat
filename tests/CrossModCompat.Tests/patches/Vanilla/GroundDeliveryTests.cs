using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class GroundDeliveryTests
{
    private const string Fixture = "CrossModCompat.Tests.GroundDelivery";
    private const long Everybody = 0;
    private const long Server = 42;
    private const long Alice = 43;
    private const long Bob = 44;
    private const long Carol = 45;

    private static readonly Vector3 here = new Vector3(100f, 30f, 0f);
    private static readonly Vector3 farAway = new Vector3(5000f, 30f, 0f);

    // Who got the change
    private static readonly List<long> receivers = [];
    private static readonly Dictionary<ZRpc, long> connections = [];
    private static ZNetView? onServer;
    private static bool isServer;
    private static int applied;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly List<ZNetPeer> players = [];
    private ZRoutedRpc router = null!;
    private ZDO zone = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        Hook(AccessTools.Method(typeof(ZNet), "IsServer"), nameof(IsServer));
        Hook(AccessTools.Method(typeof(ZDOMan), "ClientChanged"), nameof(Skip));
        Hook(AccessTools.Method(typeof(ZNetScene), "FindInstance", [typeof(ZDO)]), nameof(OnServer));
        Hook(AccessTools.Method(typeof(ZNetScene), "InActiveArea", [typeof(Vector3), typeof(Vector3)]), nameof(Near));
        Hook(AccessTools.Method(typeof(ZRpc), "Invoke"), nameof(Send));
        Hook(AccessTools.Method(typeof(ZNetView), "HandleRoutedRPC"), nameof(Handle));
        Hook(AccessTools.Method(typeof(TerrainComp), "DoOperation"), nameof(Apply));
        Hook(AccessTools.Method(typeof(TerrainOp.Settings), "Deserialize"), nameof(Read));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        GroundDeliveryPatch.Group.Reset();
        fixture.UnpatchSelf();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);
    }

    [SetUp]
    public void SetUp()
    {
        receivers.Clear();
        connections.Clear();
        players.Clear();
        onServer = null;
        isServer = true;
        applied = 0;

        foreach (long player in new[] { Alice, Bob, Carol })
            players.Add(Join(player));

        zone = Fake<ZDO>();
        zone.m_uid = new ZDOID(Server, 9);
        AccessTools.Field(typeof(ZDO), "m_position").SetValue(zone, here);
        ZDOMan man = Fake<ZDOMan>();
        Set(man, "m_sessionID", Server);
        Set(man, "m_objectsByID", new Dictionary<ZDOID, ZDO> { [zone.m_uid] = zone });
        ZNet net = Fake<ZNet>();
        Set(net, "m_peers", players);
        router = Fake<ZRoutedRpc>();
        Set(router, "m_server", true);
        Set(router, "m_id", Server);
        Set(router, "m_peers", players);
        Replace(typeof(ZDOMan), "s_instance", man);
        Replace(typeof(ZNet), "m_instance", net);
        Replace(typeof(ZNetScene), "s_instance", Fake<ZNetScene>());
        GroundDeliveryPatch.Group.Reset();
        GroundDeliveryPatch.Prepare();
        GroundDeliveryPatch.Verify();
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
        onServer = Fake<ZNetView>();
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
    }

    // What the server passes on can get there before the news that the zone is yours
    [Test]
    public void PlayerTakesTheZoneWithTheChange()
    {
        isServer = false;
        zone.SetOwnerInternal(Bob);
        ZNetView view = Fake<ZNetView>();
        Set(view, "m_zdo", zone);
        TerrainComp ground = Fake<TerrainComp>();
        Set(ground, "m_nview", view);
        var change = new ZPackage();
        change.Write(here);
        change.Write(false);
        change.SetPos(0);
        AccessTools.Method(typeof(TerrainComp), "RPC_ApplyOperation").Invoke(ground, [Alice, change]);
        Assert.That(applied == 1 && zone.GetOwner() == Server, "the swing did nothing");
    }

    // Like the server does when it hears from Alice
    private void Swing(long aimedAt)
    {
        var data = new ZRoutedRpc.RoutedRPCData
        {
            m_senderPeerID = Alice,
            m_targetPeerID = aimedAt,
            m_targetZDO = zone.m_uid,
            m_methodHash = "RPC_ApplyOperation".GetStableHashCode(),
        };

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

    private void Hook(MethodBase target, string prefix) =>
        fixture.Patch(target, prefix: new HarmonyMethod(typeof(GroundDeliveryTests), prefix));

    private void Replace(Type type, string name, object value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static void Set(object target, string name, object value) =>
        (
            AccessTools.Field(target.GetType(), name) ?? throw new MissingFieldException(target.GetType().Name, name)
        ).SetValue(target, value);

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));

        if (result is UnityEngine.Object)
            AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93001));

        return result;
    }

    private static bool IsServer(ref bool __result)
    {
        __result = isServer;
        return false;
    }

    private static bool OnServer(ref ZNetView? __result)
    {
        __result = onServer;
        return false;
    }

    private static bool Near(Vector3 point, Vector3 centerPosition, ref bool __result)
    {
        __result = Vector3.Distance(point, centerPosition) < 100f;
        return false;
    }

    private static bool Send(ZRpc __instance)
    {
        receivers.Add(connections[__instance]);
        return false;
    }

    // Only the owner does anything with it
    private static bool Handle(ZRoutedRpc.RoutedRPCData __0)
    {
        if (ZDOMan.instance.GetZDO(__0.m_targetZDO).IsOwner())
            receivers.Add(Server);

        return false;
    }

    private static bool Apply()
    {
        applied++;
        return false;
    }

    private static bool Read(ref TerrainOp.Settings __result)
    {
        __result = new TerrainOp.Settings();
        return false;
    }

    private static bool Skip() => false;
}
