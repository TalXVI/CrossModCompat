using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ServerOnly]
public sealed class SendLoopTests
{
    private const string Owner = "CrossModCompat.Network.SendLoop";
    private static int sends;
    private readonly Harmony fixture = new Harmony("CrossModCompat.Tests.SendLoop");
    private readonly Harmony networkOwner = new Harmony(Mods.Network);
    private readonly Harmony zenOwner = new Harmony(Mods.ZenModLib);
    private readonly List<string> errors = [];
    private Assembly network = null!;
    private Assembly zen = null!;
    private MethodInfo networkPrefix = null!;
    private MethodInfo zenPrefix = null!;
    private MethodInfo target = null!;
    private Type plugin = null!;
    private Type toggle = null!;
    private ConfigFile config = null!;
    private LogScope? logs;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        network = Program.LoadOrIgnore("Network.dll");
        zen = Program.LoadOrIgnore("Zen.ModLib.dll");
        plugin = network.GetType("Network.Network", true)!;
        toggle = network.GetType("Network.Network+Toggle", true)!;
        Type zenType = zen.GetType("Zen.FixVanilla.Optimizations.OptimizeNetworkZDOManSendToPeers2", true)!;
        networkPrefix = AccessTools.Method(
            network.GetType("Network.Sending.PeerSendRate+ServeEveryPeerOnAnInterval", true)!,
            "Prefix"
        );
        zenPrefix = AccessTools.Method(zenType, "ZDOMan_SendZDOToPeers2");
        target = AccessTools.Method(typeof(ZDOMan), "SendZDOToPeers2");
        config = new ConfigFile(Path.Combine(Path.GetTempPath(), "CrossModCompat.Tests.SendLoop.cfg"), false);
        logs = LogScope.Capture(error: errors.Add);

        fixture.Patch(AccessTools.Method(typeof(ZDOMan), "SendZDOs"), prefix: Hook(nameof(Count)));
        fixture.Patch(AccessTools.PropertyGetter(zenType, "IsFeatureEnabled"), prefix: Hook(nameof(FeatureOn)));
        Bind("enableNetworkingImprovements", Enum.ToObject(toggle, 1));
        Bind("adaptiveZdoScheduler", Enum.ToObject(toggle, 1));
        Bind("sendInterval", 0.05f);
        Bind("maxPeersPerFrame", 0);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        fixture.UnpatchSelf();
        logs?.Dispose();
    }

    [TearDown]
    public void TearDown() => Reset();

    [Test]
    public void SkipsAbsentOptionalMods()
    {
        SendLoopPatch.Prepare(network, null);
        SendLoopPatch.Verify();
        SendLoopPatch.Prepare(null, zen);
        SendLoopPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(Owner) && errors.Count == 0, "an absent mod must leave the group inactive");
    }

    [Test]
    public void RejectsChangedModBuilds()
    {
        _ = Assert.Throws<NotSupportedException>(() => SendLoopPatch.Prepare(typeof(SendLoopTests).Assembly, zen));
        _ = Assert.Throws<NotSupportedException>(() => SendLoopPatch.Prepare(network, typeof(SendLoopTests).Assembly));
        Assert.That(!Harmony.HasAnyPatches(Owner), "a changed mod must not install the hook");
    }

    [Test]
    public void RejectsMissingNetworkHook()
    {
        zenOwner.Patch(target, prefix: new HarmonyMethod(zenPrefix));
        SendLoopPatch.Prepare(network, zen);
        SendLoopPatch.Verify();
        Assert.That(
            errors.Exists(message => message.Contains("Network.SendLoop: NOT APPLIED"))
                && !Harmony.HasAnyPatches(Owner),
            "a missing Network prefix must reject the group"
        );
        Assert.That(Send() == 4, "rejecting the group must leave Zen's send loop running");
    }

    [Test]
    public void SendsOnceWhicheverSchedulerIsOn()
    {
        foreach (bool zenFirst in new[] { false, true })
        {
            Reset();

            if (zenFirst)
                zenOwner.Patch(target, prefix: new HarmonyMethod(zenPrefix));

            networkOwner.Patch(target, prefix: new HarmonyMethod(networkPrefix));

            if (!zenFirst)
                zenOwner.Patch(target, prefix: new HarmonyMethod(zenPrefix));

            SendLoopPatch.Prepare(network, zen);
            SendLoopPatch.Verify();
            Assert.That(errors.Count == 0 && Harmony.HasAnyPatches(Owner), "the audited hooks must be accepted");

            // The fake peers have no socket, so Network's scheduler sends nothing and every count is Zen's
            Assert.That(Send() == 0, "Zen sent on top of Network's scheduler");
            Set("adaptiveZdoScheduler", 0);
            Assert.That(Send() == 4, "Zen must send once Network's scheduler is off");
            Set("adaptiveZdoScheduler", 1);
            Assert.That(Send() == 0, "Zen must stop again once Network's scheduler is back on");
        }
    }

    private static bool Count()
    {
        sends++;
        return false;
    }

    private static bool FeatureOn(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(SendLoopTests), name));

    private int Send()
    {
        var man = (ZDOMan)FormatterServices.GetUninitializedObject(typeof(ZDOMan));
        var peers = new List<ZDOMan.ZDOPeer>();
        for (int i = 0; i < 4; i++)
            peers.Add((ZDOMan.ZDOPeer)FormatterServices.GetUninitializedObject(typeof(ZDOMan.ZDOPeer)));

        AccessTools.Field(typeof(ZDOMan), "m_peers").SetValue(man, peers);
        sends = 0;
        AccessTools.Method(typeof(ZDOMan), "SendZDOToPeers2").Invoke(man, [1f]);
        return sends;
    }

    private void Bind(string field, object value)
    {
        MethodInfo bind = typeof(ConfigFile)
            .GetMethods()
            .Single(m =>
                m.Name == nameof(ConfigFile.Bind)
                && m.GetParameters()
                    .Select(p => p.ParameterType.Name)
                    .SequenceEqual(["String", "String", "T", "String"])
            )
            .MakeGenericMethod(value.GetType());

        object entry = bind.Invoke(config, ["Test", field, value, ""]);
        AccessTools.Field(plugin, field).SetValue(null, entry);
    }

    private void Set(string field, int value) =>
        ((ConfigEntryBase)AccessTools.Field(plugin, field).GetValue(null)).BoxedValue = Enum.ToObject(toggle, value);

    private void Reset()
    {
        SendLoopPatch.Group.Reset();
        networkOwner.Unpatch(target, networkPrefix);
        zenOwner.Unpatch(target, zenPrefix);
        Set("adaptiveZdoScheduler", 1);
        errors.Clear();
    }
}
