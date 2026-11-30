using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

// Install/hash checks only, actual PhysX repro has to run in real Linux Unity
[TestFixture]
public sealed class RuneIceInstallationTests
{
    private const string Owner = "CrossModCompat.RuneMagic.Ice";
    private Assembly? rune;
    private MethodInfo? awake;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "RuneMagic.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path == null)
            return;

        rune = Assembly.LoadFrom(path);
        awake = AccessTools.DeclaredMethod(
            rune.GetType("ValheimMod.Monobehaviours.IceTimedDestruction", true),
            "Awake"
        );
    }

    [SetUp]
    public void SetUp() => Program.ResetGroups();

    [TearDown]
    public void TearDown() => Program.ResetGroups();

    [Test]
    public void RejectsUnsupportedBuildAndLeavesAbsentModsInactive()
    {
        var messages = new List<string>();
        var errors = new List<string>();
        Install(null, messages, errors);
        Assert.That(errors.Count == 0 && !Harmony.HasAnyPatches(Owner), string.Join("\n", errors));
        Install(typeof(RuneIceInstallationTests).Assembly, messages, errors);
        Assert.That(
            errors.Count(e => e.StartsWith("RuneMagic.Ice: NOT APPLIED")) == 1
                && errors.Exists(e => e.Contains("Re-audit required.")),
            "unknown RuneMagic build was not rejected: " + string.Join("\n", errors)
        );
        Assert.That(!Harmony.HasAnyPatches(Owner), "unsupported build installed an ice hook");
    }

    [Test]
    public void RegistersAndVerifiesIceInitializationOnEachSupportedRole()
    {
        if (rune == null || awake == null)
            Assert.Ignore("RuneMagic.dll is not installed in PROFILE_PATH.");

        var messages = new List<string>();
        var errors = new List<string>();
        Install(rune, messages, errors);
        Assert.That(errors.Count == 0, string.Join("\n", errors));
        Assert.That(
            Harmony.GetPatchInfo(awake)?.Postfixes.Count(p => p.owner == Owner) == 1,
            "ice initialization hook missing"
        );
        Assert.That(
            messages.Count(m => m.StartsWith("RuneMagic.Ice: APPLIED")) == 1,
            "ice startup verification missing"
        );
        CompatibilityInstaller.Verify();
        Assert.That(
            messages.Count(m => m.StartsWith("RuneMagic.Ice: APPLIED")) == 1,
            "verification repeated the ice result"
        );
    }

    private static void Install(Assembly? runeMagic, List<string> messages, List<string> errors)
    {
        CompatibilityInstaller.Install(
            g => g == "hyleanlegend.RuneMagic" ? runeMagic : null,
            messages.Add,
            _ => { },
            errors.Add
        );
        CompatibilityInstaller.Verify();
    }
}
