using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class ClientShutdownTests
{
    private static readonly NativeFakes native = new();
    private static readonly Dictionary<Behaviour, bool> enabled = [];
    private Assembly tune = null!;
    private Type tuneType = null!;
    private FieldInfo instance = null!;

    private static bool SetEnabled(Behaviour __instance, bool __0)
    {
        enabled[__instance] = __0;
        return false;
    }

    private static bool Skip() => false;

    private static void Noop() { }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(ClientShutdownTests), name));

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string tunePath =
            Program.FindPlugin("ValheimTune.dll")
            ?? throw new FileNotFoundException("ValheimTune.dll not found under PROFILE_PATH/BepInEx/plugins.");

        tune = Assembly.LoadFrom(tunePath);
        tuneType = tune.GetType("ValheimTune.Plugin", true)!;
        instance = AccessTools.Field(tuneType, "Instance");
    }

    [SetUp]
    public void SetUp() => ClientShutdownPatch.Group.Reset();

    [TearDown]
    public void TearDown()
    {
        ClientShutdownPatch.Group.Reset();

        foreach (string owner in new[] { "akoozie.valheimtune", "CrossModCompat.Tests.Tune" })
            new Harmony(owner).UnpatchSelf();

        instance.SetValue(null, null);
        enabled.Clear();

        native.Dispose();
    }

    [Test]
    [ServerOnly]
    public void TuneRetainsDedicatedServerHooks()
    {
        var cfg = new BepInEx.Configuration.ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/tune-never-written.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        Type settings = tune.GetType("ValheimTune.Cfg", true)!;
        AccessTools.Method(settings, "Bind").Invoke(null, [cfg]);

        AccessTools.Field(tuneType, "Log").SetValue(null, new BepInEx.Logging.ManualLogSource("offline Tune"));
        new Harmony("akoozie.valheimtune").PatchAll(tune);

        MethodBase[] before = Harmony
            .GetAllPatchedMethods()
            .Where(m => Harmony.GetPatchInfo(m)!.Owners.Contains("akoozie.valheimtune"))
            .ToArray();

        // Without an instance the client path bails before it unhooks anything
        instance.SetValue(null, Fakes.Fake(tuneType));
        var errors = new List<string>();
        using var logs = LogScope.Capture(error: errors.Add);
        ClientShutdownPatch.Prepare(tune);
        ClientShutdownPatch.Verify();
        Assert.That(errors, Is.Empty, "the client path ran on a server");
        Assert.That(
            before.Length > 0 && before.All(m => Harmony.GetPatchInfo(m)!.Owners.Contains("akoozie.valheimtune")),
            "server Tune hooks changed"
        );
    }

    [Test]
    [ClientOnly]
    public void DisablesTuneUpdateAndOnlyTuneHarmonyRegistrations()
    {
        var errors = new List<string>();
        using var logs = LogScope.Capture(error: errors.Add);

        // Fake m_CachedPtr so Unity's == null check passes, then stub Behaviour.enabled
        var plugin = (BaseUnityPlugin)native.Fake(tuneType);
        instance.SetValue(null, plugin);
        var fixture = new Harmony("CrossModCompat.Tests.Tune");
        fixture.Patch(AccessTools.PropertySetter(typeof(Behaviour), "enabled"), prefix: Hook(nameof(SetEnabled)));
        MethodInfo target = AccessTools.Method(typeof(ZNetScene), "CreateDestroyObjects");
        new Harmony("akoozie.valheimtune").Patch(target, prefix: Hook(nameof(Skip)));
        fixture.Patch(target, postfix: Hook(nameof(Noop)));
        ClientShutdownPatch.Prepare(tune);
        ClientShutdownPatch.Verify();
        Assert.That(
            errors.Count == 0 && enabled.TryGetValue(plugin, out bool value) && !value,
            "Tune component still runs"
        );
        Assert.That(!Harmony.GetPatchInfo(target)!.Owners.Contains("akoozie.valheimtune"), "Tune patches remain");
        Assert.That(Harmony.GetPatchInfo(target)!.Owners.Contains(fixture.Id), "foreign patches removed");
    }
}
