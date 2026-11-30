using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class ClientShutdownTests
{
    private static readonly List<IntPtr> pointers = [];
    private static readonly Dictionary<Behaviour, bool> enabled = [];
    private static int sequence;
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
        AccessTools
            .Method(typeof(BepInEx.Paths), "SetExecutablePath")
            .Invoke(
                null,
                [
                    typeof(ClientShutdownTests).Assembly.Location,
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/BepInEx"),
                    Program.Managed,
                    new[] { Path.Combine(Program.Profile, "BepInEx/core") },
                ]
            );

        string tunePath =
            Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx/plugins"),
                    "ValheimTune.dll",
                    SearchOption.AllDirectories
                )
                .SingleOrDefault()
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

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    [Test]
    [ServerOnly]
    public void TuneProfilePolicyRetainsDedicatedServerHooks()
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

        foreach (
            string key in new[] { "OverrideSendRate", "OverrideSendWindow", "TopKSort", "SaveDirtyFix", "DeadZdoPrune" }
        )
        {
            ((BepInEx.Configuration.ConfigEntry<bool>)AccessTools.Field(settings, key).GetValue(null)).Value = false;
        }

        AccessTools.Field(tuneType, "Log").SetValue(null, new BepInEx.Logging.ManualLogSource("offline Tune"));
        new Harmony("akoozie.valheimtune").PatchAll(tune);

        MethodBase[] before = Harmony
            .GetAllPatchedMethods()
            .Where(m => Harmony.GetPatchInfo(m)!.Owners.Contains("akoozie.valheimtune"))
            .ToArray();

        ClientShutdownPatch.Prepare(tune);
        ClientShutdownPatch.Verify();
        Assert.That(
            before.Length > 0 && before.All(m => Harmony.GetPatchInfo(m)!.Owners.Contains("akoozie.valheimtune")),
            "server Tune hooks changed"
        );
    }

    [Test]
    [ClientOnly]
    public void DisablesTuneUpdateAndOnlyTuneHarmonyRegistrations()
    {
        var info = new List<string>();
        var errors = new List<string>();
        using var logs = LogScope.Capture(info: info.Add, warning: info.Add, error: errors.Add);

        var plugin = (BaseUnityPlugin)FormatterServices.GetUninitializedObject(tuneType);
        // Fake m_CachedPtr so Unity's == null check passes, then stub Behaviour.enabled
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, ++sequence);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(plugin, pointer);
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

    [Test]
    [ClientOnly]
    public void MissingTuneInstanceLogsFailedGateWithoutBreakingStartup()
    {
        var info = new List<string>();
        var errors = new List<string>();
        using var logs = LogScope.Capture(info: info.Add, warning: info.Add, error: errors.Add);

        instance.SetValue(null, null);
        ClientShutdownPatch.Prepare(tune);
        ClientShutdownPatch.Verify();
        Assert.That(
            errors.Count == 1 && errors[0].Contains("required launch gate failed"),
            "missing-instance diagnostic"
        );
    }
}
