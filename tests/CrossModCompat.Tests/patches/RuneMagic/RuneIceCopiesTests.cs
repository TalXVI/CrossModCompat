using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using static Fakes;
using Object = UnityEngine.Object;

// Two players froze the same spot, and both PCs have to end up deleting the same piece
[TestFixture]
public sealed class RuneIceCopiesTests
{
    private const string Fixture = "CrossModCompat.Tests.RuneIceCopies";
    private const long Alice = 700;
    private const long Bob = 300;

    private static readonly List<object> destroyed = [];
    private static Transform place = null!;
    private static GameObject held = null!;

    private readonly SavedStatics statics = new();
    private Assembly? rune;
    private Harmony fixture = null!;
    private Type ice = null!;
    private IDictionary pieces = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        rune = Program.Load("RuneMagic.dll");
        if (rune == null)
            return;

        ice = rune.GetType("ValheimMod.Monobehaviours.IceTimedDestruction", true);
        pieces = (IDictionary)AccessTools.Field(ice, "cellMapping").GetValue(null);
        fixture = new Harmony(Fixture);
        place = Fake<Transform>();
        held = Fake<GameObject>();
        Hook(typeof(Component), "get_transform", nameof(Place));
        Hook(typeof(Component), "get_gameObject", nameof(Held));
        Hook(typeof(Transform), "get_position", nameof(Position));
        Hook(typeof(Object), "get_name", nameof(Name));
        Hook(typeof(ZNet), "IsServer", nameof(Yes));
        Hook(ice, "DestroyNow", nameof(Destroy));
        statics.Replace(typeof(ZNet), "m_instance", Fake<ZNet>());
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        RuneIceCopiesPatch.Group.Reset();
        fixture?.UnpatchSelf();

        statics.Dispose();
    }

    [SetUp]
    public void SetUp()
    {
        if (rune == null)
            Assert.Ignore("RuneMagic is not installed");

        RuneIceCopiesPatch.Group.Reset();
        RuneIceCopiesPatch.Prepare(rune);
        RuneIceCopiesPatch.Group.Confirm();
        Assert.That(RuneIceCopiesPatch.Group.Enabled, "the group did not install");
    }

    // Each PC sees its own piece first, and met itself before it met anybody else
    [Test]
    public void BothPlayersDeleteTheSamePiece()
    {
        Meet(Alice, Bob);
        long onAlicesScreen = Deleted(me: Alice, first: Alice, second: Bob);
        Meet(Bob, Alice);
        long onBobsScreen = Deleted(me: Bob, first: Bob, second: Alice);
        Assert.That(
            onAlicesScreen == onBobsScreen,
            $"Alice deleted the piece of {onAlicesScreen}, Bob the piece of {onBobsScreen}"
        );
    }

    [Test]
    public void PieceThatStaysKeepsTheSizeOfTheOneItReplaces()
    {
        Meet(Alice, Bob);
        Deleted(me: Alice, first: Alice, second: Bob);
        object standing = pieces.Values.Cast<object>().Single();
        Assert.That(!destroyed.Contains(standing), "the deleted piece still counts as the ice in this spot");
        Assert.That((float)AccessTools.Field(ice, "currentScaleFactor").GetValue(standing) == .8f, "the ice shrank");
    }

    // The game numbers players in the order this PC met them
    private static void Meet(params long[] players)
    {
        ZDOID.Reset();

        foreach (long player in players)
            _ = new ZDOID(player, 1);
    }

    // Whose piece goes
    private long Deleted(long me, long first, long second)
    {
        destroyed.Clear();
        pieces.Clear();
        ZDOMan man = Fake<ZDOMan>();
        AccessTools.Field(typeof(ZDOMan), "m_sessionID").SetValue(man, me);
        statics.Replace(typeof(ZDOMan), "s_instance", man);

        Arrive(first, .8f);
        Arrive(second, 0f);
        Assert.That(destroyed.Count == 1, $"{destroyed.Count} pieces deleted");
        ZDO gone = Record(destroyed[0]);
        Assert.That(gone.IsOwner(), "the piece only went away on one screen");
        return gone.m_uid.UserID;
    }

    private void Arrive(long owner, float size)
    {
        ZDO record = Fake<ZDO>();
        record.m_uid = new ZDOID(owner, 5);
        record.SetOwnerInternal(owner);
        ZNetView view = Fake<ZNetView>();
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, record);
        object piece = Fake(ice);
        AccessTools.Field(ice, "m_nview").SetValue(piece, view);
        AccessTools.Field(ice, "currentScaleFactor").SetValue(piece, size);
        AccessTools.Method(ice, "ensureUniqueness").Invoke(piece, null);
    }

    private ZDO Record(object piece) => ((ZNetView)AccessTools.Field(ice, "m_nview").GetValue(piece)).GetZDO();

    private void Hook(Type type, string name, string prefix) =>
        fixture.Patch(AccessTools.Method(type, name), prefix: new HarmonyMethod(typeof(RuneIceCopiesTests), prefix));

    private static bool Place(ref Transform __result)
    {
        __result = place;
        return false;
    }

    private static bool Held(ref GameObject __result)
    {
        __result = held;
        return false;
    }

    private static bool Position(ref Vector3 __result)
    {
        __result = Vector3.zero;
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "iceberg3";
        return false;
    }

    private static bool Destroy(object __instance)
    {
        destroyed.Add(__instance);
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }
}
