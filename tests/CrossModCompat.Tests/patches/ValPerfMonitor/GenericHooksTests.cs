using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
public sealed class GenericHooksTests
{
    private const int Hash = 1234;
    private static readonly ZDOID id = new ZDOID(7, 1);
    private readonly Harmony vpoOwner = new Harmony(Mods.Vpo);
    private object? instrumenter;

    [TearDown]
    public void TearDown()
    {
        if (instrumenter != null)
            AccessTools.Method(instrumenter.GetType(), "Unhook").Invoke(instrumenter, null);

        instrumenter = null;
        GenericHooksPatch.Group.Reset();

        foreach (MethodBase target in vpoOwner.GetPatchedMethods().ToArray())
            vpoOwner.Unpatch(target, HarmonyPatchType.All, Mods.Vpo);

        ZDOExtraData.Reset();
    }

    // Both mods finish setting up in Start, so either one can go first
    [TestCase(true)]
    [TestCase(false)]
    public void TextStaysWritableWhileVpoHooksAreTimed(bool verifiedFirst)
    {
        Assembly vpo = Load("ValheimPerformanceOptimizations.dll");
        Assembly monitor = Load("ValPerfMonitor.dll");
        Type hook = vpo.GetType("ValheimPerformanceOptimizations.Patches.ZDOHelperInitAndSetPatch", true)!;
        AccessTools.Method(hook, "Initialize").Invoke(null, [null, vpoOwner]);

        GenericHooksPatch.Prepare(monitor);

        if (verifiedFirst)
            GenericHooksPatch.Verify();

        TimeEveryHook(monitor);

        MethodInfo prefix = AccessTools.Method(hook, "InitAndSetPrefix");
        Assert.That(Timed(prefix.MakeGenericMethod(typeof(float))), "the monitor no longer times VPO's number hook");
        ZDOExtraData.Set(id, Hash, "Home");
        Assert.That(ZDOExtraData.GetString(id, Hash), Is.EqualTo("Home"));
    }

    // Same calls it makes a few seconds after you spawn with Record on launch on
    private void TimeEveryHook(Assembly monitor)
    {
        object Create(string type, params object[] args) =>
            Activator.CreateInstance(monitor.GetType("ValPerfMonitor." + type, true)!, args);

        var log = new ManualLogSource("ValPerfMonitor");
        string folder = Path.Combine(BepInEx.Paths.BepInExRootPath, "ValPerfMonitor");
        instrumenter = Create(
            "Instrumenter",
            new Harmony(Mods.ValPerfMonitor),
            Create("ModRegistry", 60),
            log,
            monitor,
            Array.Empty<string>(),
            Create("SafetyGuard", folder, log)
        );

        var run = Traverse.Create(instrumenter);
        run.Method("Scan", false, false).GetValue();
        run.Method("Rehook").GetValue();

        while (run.Method("Drain", 1000.0).GetValue<bool>()) { }
    }

    private static bool Timed(MethodInfo hook) =>
        Harmony.GetPatchInfo(hook)?.Owners.Contains(Mods.ValPerfMonitor) == true;

    private static Assembly Load(string file)
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path == null)
            Assert.Ignore(file + " is not installed in PROFILE_PATH.");

        return Assembly.LoadFrom(path!);
    }
}
