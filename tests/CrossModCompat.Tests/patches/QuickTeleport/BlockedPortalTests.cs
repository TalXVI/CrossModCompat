using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
[ClientOnly]
public sealed class BlockedPortalTests
{
    private static Vector3 position;
    private Assembly? teleport;

    [OneTimeSetUp]
    public void OneTimeSetUp() => teleport = Program.Load("QuickTeleport.dll");

    [SetUp]
    public void SetUp()
    {
        if (teleport == null)
            Assert.Ignore("QuickTeleport is not installed");
    }

    [TearDown]
    public void TearDown() => DungeonDoorPatch.Group.Reset();

    // The game wants more than 8 to let you out of a portal, and more than 15 to put you on top of the ground
    [Test]
    public void PortalTimerReachesTheGamesWayOut()
    {
        Func<float, float> wait = Trip(portal: true);

        Assert.That(wait(1f) is > 8f and < 15f, "QuickTeleport's shortcut is gone");
        Assert.That(wait(13f) is > 8f and < 15f, "gave up on the floor too early");
        Assert.That(wait(2f) > 15f, "the game never gives up looking for a floor");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BlockedDungeonDoorSendsYouBackAfterALongFade(bool steadyFirst)
    {
        Assembly steady = Program.LoadOrIgnore("SteadyFrame.dll");
        Type settings = steady.GetType("SteadyFrame.Core.SteadySettings", true);
        Type loading = steady.GetType("SteadyFrame.Transitions.LoadMode", true);
        Type gates = AccessTools.GetTypesFromAssembly(steady).Single(t => t.Name == "Patch_Player_UpdateTeleport");
        Type timing = teleport!.GetType("QuickTeleport.Patches.PlayerUpdateTeleportPatch", true);
        Type plugin = AccessTools.GetTypesFromAssembly(teleport).Single(t => t.Name == "QuickTeleportPlugin");
        Type tracker = AccessTools.GetTypesFromAssembly(teleport).Single(t => t.Name == "TeleportTracker");
        MethodInfo update = AccessTools.Method(typeof(Player), "UpdateTeleport");
        var mods = new Harmony("CrossModCompat.Tests.DungeonDoor");

        void Stub(MethodBase target, string name) =>
            mods.Patch(target, prefix: new HarmonyMethod(typeof(BlockedPortalTests), name));

        using var statics = new SavedStatics();

        var file = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/dungeon.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        object config = FormatterServices.GetUninitializedObject(settings);
        AccessTools.Field(settings, "Enabled").SetValue(config, file.Bind("fixture", "enabled", true));
        AccessTools.Field(settings, "PortalDungeonFade").SetValue(config, file.Bind("fixture", "fade", 2f));
        statics.Replace(steady.GetType("SteadyFrame.SteadyFramePlugin", true), "Cfg", config);
        statics.Replace(loading, "_timer", AccessTools.FieldRefAccess<Player, float>("m_teleportTimer"));
        statics.Replace(loading, "_distant", AccessTools.FieldRefAccess<Player, bool>("m_distantTeleport"));
        statics.Replace(plugin, "_enableQuickTeleport", file.Bind("fixture", "quick", true));
        statics.Replace(tracker, "_current", null);
        statics.Replace(typeof(EnvMan), "s_instance", Fakes.Fake<EnvMan>());
        statics.Replace(typeof(ZNetScene), "s_instance", Fakes.Fake<ZNetScene>());
        statics.Replace(typeof(ZoneSystem), "s_instance", Fakes.Fake<ZoneSystem>());
        Player player = Fakes.Fake<Player>();
        statics.Replace(typeof(Player), "m_localPlayer", player);
        AccessTools.Field(typeof(Player), "m_teleporting").SetValue(player, true);
        AccessTools.Field(typeof(Character), "m_body").SetValue(player, Fakes.Fake<Rigidbody>());
        AccessTools.Field(typeof(Player), "m_teleportTargetPos").SetValue(player, new Vector3(0f, 5000f, 0f));
        AccessTools.Field(typeof(Player), "m_teleportFromPos").SetValue(player, new Vector3(7f, 30f, 7f));

        try
        {
            var quick = new HarmonyMethod(timing, "Prefix");
            var steadier = new HarmonyMethod(gates, "Transpiler");

            if (steadyFirst)
                mods.Patch(update, transpiler: steadier);

            mods.Patch(
                update,
                prefix: quick,
                postfix: new HarmonyMethod(timing, "Postfix"),
                finalizer: new HarmonyMethod(timing, "Finalizer")
            );

            if (!steadyFirst)
                mods.Patch(update, transpiler: steadier);

            DungeonDoorPatch.Prepare(teleport, steady);
            Assert.That(DungeonDoorPatch.Group.Confirm(), Is.True);

            Stub(AccessTools.PropertyGetter(typeof(Component), "transform"), nameof(TransformOf));
            Stub(AccessTools.PropertyGetter(typeof(Transform), "position"), nameof(ReadPosition));
            Stub(AccessTools.PropertySetter(typeof(Transform), "position"), nameof(WritePosition));
            Stub(AccessTools.PropertySetter(typeof(Transform), "rotation"), nameof(Skip));
            Stub(AccessTools.PropertySetter(typeof(Rigidbody), "linearVelocity"), nameof(Skip));
            Stub(AccessTools.Method(typeof(EnvMan), "ForceInstantEnvironmentSwitch"), nameof(Skip));
            Stub(AccessTools.Method(typeof(Character), "SetLookDir"), nameof(Skip));
            Stub(AccessTools.Method(typeof(Character), "ResetCloth"), nameof(Skip));
            Stub(AccessTools.Method(typeof(Player), "Message"), nameof(Skip));
            Stub(AccessTools.Method(typeof(ZNetScene), "IsAreaReady", [typeof(Vector3)]), nameof(Yes));
            Stub(AccessTools.Method(typeof(ZoneSystem), "IsZoneLoaded", [typeof(Vector2s)]), nameof(Yes));
            Stub(AccessTools.Method(typeof(ZoneSystem), "FindFloor"), nameof(Skip));
            Stub(AccessTools.Method(plugin, "LogCompletion"), nameof(Skip));

            AccessTools.Method(tracker, "Start").Invoke(null, [player, Profile(portal: false)]);

            update.Invoke(player, [2.1f]);
            Assert.That(player.IsTeleporting(), Is.True, "gave up before the fade was over");

            update.Invoke(player, [1f]);
            Assert.That(player.IsTeleporting(), Is.False, "still waiting on a blocked door");
            Assert.That(position, Is.EqualTo(new Vector3(7f, 30f, 7f)));
        }
        finally
        {
            mods.UnpatchSelf();
        }
    }

    private object Profile(bool portal)
    {
        ConstructorInfo profile = AccessTools
            .GetDeclaredConstructors(teleport!.GetType("QuickTeleport.Teleport.TeleportProfile", true))
            .Single();

        return profile.Invoke([portal, .5f, 0f, Enum.ToObject(profile.GetParameters()[3].ParameterType, 0)]);
    }

    private static bool TransformOf(ref Transform __result)
    {
        __result = Fakes.Fake<Transform>();
        return false;
    }

    private static bool ReadPosition(ref Vector3 __result)
    {
        __result = position;
        return false;
    }

    private static bool WritePosition(Vector3 __0)
    {
        position = __0;
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool Skip() => false;

    private Func<float, float> Trip(bool portal)
    {
        Type policy = teleport!.GetType("QuickTeleport.Teleport.TeleportPolicy", true);

        object trip = Activator.CreateInstance(policy, Profile(portal));
        MethodInfo advance = AccessTools.Method(policy, "Advance");

        return seconds =>
        {
            float timer = (float)advance.Invoke(trip, [seconds, true, true]);
            AccessTools.Method(policy, "MarkPlayerMoved").Invoke(trip, null);
            return timer;
        };
    }
}
