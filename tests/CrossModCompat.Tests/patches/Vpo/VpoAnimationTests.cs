using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
[ClientOnly]
public sealed class VpoAnimationTests
{
    private const string Owner = "CrossModCompat.VPO.Animation";
    private static readonly List<IntPtr> pointers = [];
    private static bool value;
    private static int writes;
    private VpoAnimationLab? fixtures;
    private Player? previousPlayer;
    private LogScope? logs;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string plugins = Path.Combine(Program.Profile, "BepInEx/plugins");

        string? vpoPath = Directory
            .GetFiles(plugins, "ValheimPerformanceOptimizations.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        string? zenPath = Directory.GetFiles(plugins, "Zen.ModLib.dll", SearchOption.AllDirectories).SingleOrDefault();
        if (vpoPath == null || zenPath == null || Guard.Sha256(vpoPath) != ExpectedBuilds.Vpo)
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
                fixtures.Reset();
                fixtures.fixture.UnpatchSelf();
                Player.m_localPlayer = previousPlayer!;
            }

            foreach (IntPtr pointer in pointers)
                Marshal.FreeHGlobal(pointer);

            pointers.Clear();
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
    public void SkipsAbsentOptionalMods() => RequireFixtures().SkipsAbsentOptionalMods();

    [Test]
    public void RejectsChangedModBuilds() => RequireFixtures().RejectsChangedModBuilds();

    [Test]
    public void RejectsMissingModHook() => RequireFixtures().RejectsMissingModHook();

    [Test]
    public void PreservesQueuedAttackState() => RequireFixtures().PreservesQueuedAttackState();

    private VpoAnimationLab RequireFixtures()
    {
        if (fixtures == null)
            Assert.Ignore("ValheimPerformanceOptimizations.dll or Zen.ModLib.dll is not installed in PROFILE_PATH.");

        return fixtures!;
    }

    private static bool Unchanged(Patch before, Patch after)
    {
        bool identity =
            before.PatchMethod == after.PatchMethod && before.owner == after.owner && before.priority == after.priority;

        bool details =
            before.debug == after.debug
            && before.before.SequenceEqual(after.before)
            && before.after.SequenceEqual(after.after);

        return identity && details;
    }

    private static T Fake<T>()
        where T : UnityEngine.Object
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, pointers.Count);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(result, pointer);
        return result;
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
            throw new Exception("changed mod build was accepted");
        }
        catch (NotSupportedException) { }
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

        internal void SkipsAbsentOptionalMods()
        {
            Reset();
            VpoAnimationPatch.Prepare(vpo, null);
            VpoAnimationPatch.Verify();
            Assert.That(
                !Harmony.HasAnyPatches(Owner) && errors.Count == 0,
                "an absent mod must leave the group inactive"
            );
        }

        internal void RejectsChangedModBuilds()
        {
            Reset();
            Reject(() => VpoAnimationPatch.Prepare(typeof(VpoAnimationTests).Assembly, zen));
            Reject(() => VpoAnimationPatch.Prepare(vpo, typeof(VpoAnimationTests).Assembly));
            Assert.That(!Harmony.HasAnyPatches(Owner), "a changed mod must not install the ordering prefix");
        }

        internal void RejectsMissingModHook()
        {
            Reset();
            vpoOwner.Patch(target, prefix: new HarmonyMethod(vpoPrefix));
            VpoAnimationPatch.Prepare(vpo, zen);
            VpoAnimationPatch.Verify();
            Assert.That(
                errors.Exists(message => message.Contains("VPO.Animation: NOT APPLIED"))
                    && !Harmony.HasAnyPatches(Owner),
                "a missing mod prefix must reject the group"
            );
            Assert.That(
                Harmony.GetPatchInfo(target).Prefixes.Count(p => p.owner == Mods.Vpo && p.PatchMethod == vpoPrefix)
                    == 1,
                "rejecting the group must retain the mod prefix"
            );
        }

        internal void PreservesQueuedAttackState()
        {
            foreach (bool zenFirst in new[] { false, true })
            {
                Reset();

                if (zenFirst)
                    zenOwner.Patch(target, prefix: new HarmonyMethod(zenPrefix));

                vpoOwner.Patch(target, prefix: new HarmonyMethod(vpoPrefix));

                if (!zenFirst)
                    zenOwner.Patch(target, prefix: new HarmonyMethod(zenPrefix));

                Patch originalVpo = Guard.Sole(target, vpoPrefix, Mods.Vpo, HarmonyPatchType.Prefix);
                Patch originalZen = Guard.Sole(target, zenPrefix, Mods.ZenModLib, HarmonyPatchType.Prefix);
                VpoAnimationPatch.Prepare(vpo, zen);
                VpoAnimationPatch.Verify();
                Assert.That(errors.Count == 0 && Harmony.HasAnyPatches(Owner), "the audited hooks must be ordered");
                Assert.That(
                    Unchanged(originalVpo, Guard.Sole(target, vpoPrefix, Mods.Vpo, HarmonyPatchType.Prefix))
                        && Unchanged(
                            originalZen,
                            Guard.Sole(target, zenPrefix, Mods.ZenModLib, HarmonyPatchType.Prefix)
                        ),
                    "the original VPO and Zen.ModLib hook metadata must remain unchanged"
                );
                Player player = Fake<Player>();
                ZSyncAnimation animation = Fake<ZSyncAnimation>();
                AccessTools.Field(typeof(ZSyncAnimation), "m_nview").SetValue(animation, Fake<ZNetView>());
                AccessTools.Field(typeof(Character), "m_zanim").SetValue(player, animation);
                Player.m_localPlayer = player;
                var pending = (IDictionary)AccessTools.Field(zenType, "ZSyncAnimPending").GetValue(null);
                pending.Clear();
                int hash = ZSyncAnimation.GetHash("onGround");
                animation.SetBool(hash, true);
                Assert.That(
                    !value && writes == 1 && (bool)pending[hash]!,
                    "Zen must delay the true value while an attack is active"
                );
                AccessTools.Field(zenType, "_isZSyncAnimUpdatePending").SetValue(null, true);

                try
                {
                    animation.SetBool(hash, (bool)pending[hash]!);
                }
                finally
                {
                    AccessTools.Field(zenType, "_isZSyncAnimUpdatePending").SetValue(null, false);
                }

                Assert.That(value && writes == 2, "VPO must allow Zen's queued true through to the animator");
            }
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
