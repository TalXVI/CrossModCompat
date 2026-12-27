using System;
using System.IO;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class BlockedPortalTests
{
    private Assembly? teleport;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "QuickTeleport.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path != null)
            teleport = Assembly.LoadFrom(path);
    }

    [SetUp]
    public void SetUp()
    {
        if (teleport == null)
            Assert.Ignore("QuickTeleport is not installed");

        BlockedPortalPatch.Group.Reset();
        BlockedPortalPatch.Prepare(teleport);
        BlockedPortalPatch.Verify();
        Assert.That(BlockedPortalPatch.Group.Enabled, "the group did not install");
    }

    [TearDown]
    public void TearDown() => BlockedPortalPatch.Group.Reset();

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
    public void DungeonTimerStays()
    {
        Func<float, float> wait = Trip(portal: false);
        Assert.That(wait(20f) is > 2f and < 8f, "the timer of a dungeon door changed");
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

        return seconds => (float)advance.Invoke(trip, [seconds, true]);
    }
}
