using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class VpoAnimationTests
{
    private const string Owner = "CrossModCompat.VPO.Animation";
    private static readonly NativeFakes native = new();
    private static bool value;
    private static int writes;
    private VpoAnimationLab? fixtures;
    private Player? previousPlayer;
    private LogScope? logs;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? vpoPath = Program.FindPlugin("ValheimPerformanceOptimizations.dll");
        string? zenPath = Program.FindPlugin("Zen.ModLib.dll");
        if (vpoPath == null || zenPath == null)
            return;

        fixtures = new VpoAnimationLab(vpoPath, zenPath);
        previousPlayer = Player.m_localPlayer;
        logs = LogScope.Capture(error: fixtures.errors.Add);
        fixtures.Open();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        try
        {
            if (fixtures != null)
            {
                fixtures.fixture.UnpatchSelf();
                Player.m_localPlayer = previousPlayer!;
            }

            native.Dispose();
        }
        finally
        {
            logs?.Dispose();
            logs = null;
        }
    }

    [TearDown]
    public void TearDown() => fixtures?.Reset();

    [Test]
    public void SkipsAbsentOptionalMods()
    {
        VpoAnimationLab lab = RequireFixtures();
        VpoAnimationPatch.Prepare(lab.vpo, null);
        VpoAnimationPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(Owner) && lab.errors.Count == 0,
            "an absent mod must leave the group inactive"
        );
    }

    [Test]
    public void RejectsChangedModBuilds()
    {
        VpoAnimationLab lab = RequireFixtures();
        Assembly changed = typeof(VpoAnimationTests).Assembly;
        Assert.Throws<NotSupportedException>(() => VpoAnimationPatch.Prepare(changed, lab.zen));
        Assert.Throws<NotSupportedException>(() => VpoAnimationPatch.Prepare(lab.vpo, changed));
        Assert.That(!Harmony.HasAnyPatches(Owner), "a changed mod must not install the ordering prefix");
    }

    [Test]
    public void RejectsMissingModHook()
    {
        VpoAnimationLab lab = RequireFixtures();
        lab.vpoOwner.Patch(lab.target, prefix: new HarmonyMethod(lab.vpoPrefix));
        VpoAnimationPatch.Prepare(lab.vpo, lab.zen);
        VpoAnimationPatch.Verify();
        Assert.That(
            lab.errors.Exists(message => message.Contains("VPO.Animation: NOT APPLIED"))
                && !Harmony.HasAnyPatches(Owner),
            "a missing mod prefix must reject the group"
        );
    }

    [Test]
    public void PreservesQueuedAttackState()
    {
        VpoAnimationLab lab = RequireFixtures();
        foreach (bool zenFirst in new[] { false, true })
        {
            lab.Reset();

            if (zenFirst)
                lab.zenOwner.Patch(lab.target, prefix: new HarmonyMethod(lab.zenPrefix));

            lab.vpoOwner.Patch(lab.target, prefix: new HarmonyMethod(lab.vpoPrefix));

            if (!zenFirst)
                lab.zenOwner.Patch(lab.target, prefix: new HarmonyMethod(lab.zenPrefix));

            VpoAnimationPatch.Prepare(lab.vpo, lab.zen);
            VpoAnimationPatch.Verify();
            Assert.That(lab.errors.Count == 0 && Harmony.HasAnyPatches(Owner), "the audited hooks must be ordered");
            Player player = native.Fake<Player>();
            ZSyncAnimation animation = native.Fake<ZSyncAnimation>();
            AccessTools.Field(typeof(ZSyncAnimation), "m_nview").SetValue(animation, native.Fake<ZNetView>());
            AccessTools.Field(typeof(Character), "m_zanim").SetValue(player, animation);
            Player.m_localPlayer = player;
            var pending = (IDictionary)AccessTools.Field(lab.zenType, "ZSyncAnimPending").GetValue(null);
            pending.Clear();
            int hash = ZSyncAnimation.GetHash("onGround");
            animation.SetBool(hash, true);
            Assert.That(
                !value && writes == 1 && (bool)pending[hash]!,
                "Zen must delay the true value while an attack is active"
            );
            AccessTools.Field(lab.zenType, "_isZSyncAnimUpdatePending").SetValue(null, true);

            try
            {
                animation.SetBool(hash, (bool)pending[hash]!);
            }
            finally
            {
                AccessTools.Field(lab.zenType, "_isZSyncAnimUpdatePending").SetValue(null, false);
            }

            Assert.That(value && writes == 2, "VPO must allow Zen's queued true through to the animator");
        }
    }

    private VpoAnimationLab RequireFixtures()
    {
        if (fixtures == null)
            Assert.Ignore("ValheimPerformanceOptimizations.dll or Zen.ModLib.dll is not installed in PROFILE_PATH.");

        return fixtures!;
    }

    private static bool Owned(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool AttackedRecently(ref float __result)
    {
        __result = 0.1f;
        return false;
    }

    private static bool FeatureOn(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static void Record(bool current)
    {
        value = current;
        writes++;
    }

    private static IEnumerable<CodeInstruction> ReplaceOriginal()
    {
        yield return new CodeInstruction(OpCodes.Ldarg_2);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(VpoAnimationTests), nameof(Record)));
        yield return new CodeInstruction(OpCodes.Ret);
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(VpoAnimationTests), name));

    private sealed class VpoAnimationLab
    {
        internal readonly Assembly vpo;
        internal readonly Assembly zen;
        internal readonly Type zenType;
        internal readonly MethodInfo vpoPrefix;
        internal readonly MethodInfo zenPrefix;
        internal readonly MethodInfo target;
        internal readonly Harmony fixture;
        internal readonly Harmony vpoOwner;
        internal readonly Harmony zenOwner;
        internal readonly List<string> errors;

        internal VpoAnimationLab(string vpoPath, string zenPath)
        {
            vpo = Assembly.LoadFrom(vpoPath);
            Guard.Build(vpo, ExpectedBuilds.Vpo);
            zen = Assembly.LoadFrom(zenPath);
            Type vpoType = vpo.GetType("ValheimPerformanceOptimizations.Patches.AnimatorParameterCachePatch", true)!;
            zenType = zen.GetType("Zen.FixVanilla.FixExploitAttackAnim", true)!;
            vpoPrefix = AccessTools.Method(vpoType, "SetBoolPrefix");
            zenPrefix = AccessTools.Method(zenType, "ZSyncAnimation_SetBool");
            target = AccessTools.Method(typeof(ZSyncAnimation), "SetBool", [typeof(int), typeof(bool)]);
            fixture = new Harmony("CrossModCompat.Tests.VpoAnimation");
            vpoOwner = new Harmony(Mods.Vpo);
            zenOwner = new Harmony(Mods.ZenModLib);
            errors = [];
        }

        internal void Open()
        {
            fixture.Patch(target, transpiler: Hook(nameof(ReplaceOriginal)));
            fixture.Patch(AccessTools.Method(typeof(ZNetView), "IsOwner"), prefix: Hook(nameof(Owned)));
            fixture.Patch(
                AccessTools.Method(typeof(Character), "GetTimeSinceLastAttack"),
                prefix: Hook(nameof(AttackedRecently))
            );
            fixture.Patch(AccessTools.PropertyGetter(zenType, "IsFeatureEnabled"), prefix: Hook(nameof(FeatureOn)));
        }

        internal void Reset()
        {
            VpoAnimationPatch.Group.Reset();
            vpoOwner.Unpatch(target, vpoPrefix);
            zenOwner.Unpatch(target, zenPrefix);
            errors.Clear();
            value = false;
            writes = 0;
        }
    }
}
