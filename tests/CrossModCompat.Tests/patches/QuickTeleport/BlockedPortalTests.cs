using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class BlockedPortalTests
{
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

    [Test]
    public void BlockedDungeonExitStopsWaitingAfterTheFade()
    {
        Assembly steady = Program.LoadOrIgnore("SteadyFrame.dll");
        DungeonDoorPatch.Prepare(teleport, steady);
        Assert.That(DungeonDoorPatch.Group.Confirm(), Is.True);
        Type settings = steady.GetType("SteadyFrame.Core.SteadySettings", true);
        Type loading = steady.GetType("SteadyFrame.Transitions.LoadMode", true);
        Type gates = steady.GetType("SteadyFrame.Transitions.TeleportGates", true);
        MethodInfo waiting = AccessTools.Method(gates, "KeepWaiting");
        using var statics = new SavedStatics();

        var file = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/dungeon.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        object config = FormatterServices.GetUninitializedObject(settings);
        AccessTools.Field(settings, "Enabled").SetValue(config, file.Bind("fixture", "enabled", true));
        AccessTools.Field(settings, "PortalDungeonFade").SetValue(config, file.Bind("fixture", "fade", 2f));
        statics.Replace(steady.GetType("SteadyFrame.SteadyFramePlugin", true), "Cfg", config);
        AccessTools.FieldRef<Player, float> timer = AccessTools.FieldRefAccess<Player, float>("m_teleportTimer");
        statics.Replace(loading, "_timer", timer);
        statics.Replace(loading, "_distant", AccessTools.FieldRefAccess<Player, bool>("m_distantTeleport"));
        Player player = Fakes.Fake<Player>();
        statics.Replace(typeof(Player), "m_localPlayer", player);
        Func<float, float> wait = Trip(portal: false);

        timer(player) = wait(2f);
        Assert.That(waiting.Invoke(null, [player]), Is.True);
        timer(player) = wait(1f);
        Assert.That(waiting.Invoke(null, [player]), Is.False);
    }

    private Func<float, float> Trip(bool portal)
    {
        Type policy = teleport!.GetType("QuickTeleport.Teleport.TeleportPolicy", true);

        ConstructorInfo profile = AccessTools
            .GetDeclaredConstructors(teleport.GetType("QuickTeleport.Teleport.TeleportProfile", true))
            .Single();

        object safety = Enum.ToObject(profile.GetParameters()[3].ParameterType, 0);
        object trip = Activator.CreateInstance(policy, profile.Invoke([portal, .5f, 0f, safety]));
        MethodInfo advance = AccessTools.Method(policy, "Advance");

        return seconds =>
        {
            float timer = (float)advance.Invoke(trip, [seconds, true, true]);
            AccessTools.Method(policy, "MarkPlayerMoved").Invoke(trip, null);
            return timer;
        };
    }
}
