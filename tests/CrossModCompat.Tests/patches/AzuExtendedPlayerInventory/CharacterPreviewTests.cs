using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture, ClientOnly]
public sealed class CharacterPreviewTests
{
    private const string Owner = "Azumatt.AzuExtendedPlayerInventory";
    private const string Foreign = "CrossModCompat.Tests.Preview.Foreign";
    private const string Failure = "CrossModCompat.Tests.Preview.Failure";
    private const string Ours = "CrossModCompat.Preview.AzuEPI";
    private static Assembly azuEpi = null!;
    private static MethodInfo equip = null!;
    private static MethodInfo unequip = null!;
    private static MethodInfo visuals = null!;
    private static MethodInfo animation = null!;
    private static MethodInfo refresh = null!;
    private static MethodInfo equipHook = null!;
    private static MethodInfo unequipHook = null!;
    private static MethodInfo visualHook = null!;
    private static MethodInfo animationHook = null!;
    private static FieldInfo previewField = null!;
    private static FieldInfo animatorField = null!;
    private static Animator sourceAnimator = null!;
    private static Animator previewAnimator = null!;
    private static int sourceState;
    private static int previewState;
    private static int writes;
    private static float sourceBlend;
    private static float previewBlend;
    private static bool rejectRemoval;
    private static readonly List<string> errors = [];
    private static readonly List<string> messages = [];
    private static readonly List<IntPtr> nativeIds = [];

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        azuEpi = Assembly.LoadFrom(
            Path.Combine(
                Program.Profile,
                "BepInEx",
                "plugins",
                "Azumatt-AzuExtendedPlayerInventory",
                "AzuExtendedPlayerInventory.dll"
            )
        );
        equip = AccessTools.Method(typeof(Humanoid), "EquipItem", [typeof(ItemDrop.ItemData), typeof(bool)]);
        unequip = AccessTools.Method(typeof(Humanoid), "UnequipItem", [typeof(ItemDrop.ItemData), typeof(bool)]);
        visuals = AccessTools.Method(typeof(VisEquipment), "UpdateEquipmentVisuals");
        equipHook = AzuEpiHook("EquipItem");
        unequipHook = AzuEpiHook("UnequipItem");
        visualHook = AzuEpiHook("VisEquipmentPatch");
        animation = AccessTools.Method(typeof(Humanoid), "SetupAnimationState");
        animationHook = AccessTools.Method(
            azuEpi.GetType("AzuEPI.Game.PlayerPreview.UpdatePlayerPreviewVisuals", true),
            "Postfix"
        );
        refresh = AccessTools.Method(
            azuEpi.GetType("AzuEPI.Game.PlayerPreview.PlayerPreviewManager", true),
            "UpdatePlayerPreview"
        );
        previewField = AccessTools.Field(
            azuEpi.GetType("AzuEPI.Game.PlayerPreview.AzuEPICharacterPanel", true),
            "playerPreviewComp"
        );
        animatorField = AccessTools.Field(typeof(Character), "m_animator");
    }

    [OneTimeTearDown]
    public void TearDownFixture() => Program.ResetGroups();

    [SetUp]
    public void SetUp()
    {
        Cleanup();
        errors.Clear();
        messages.Clear();
    }

    [TearDown]
    public void TearDown() => Cleanup();

    [Test]
    public void RemovesOnlyTwoExactAzuEpiPostfixesRetainsVisualRefreshAndOtherOwners()
    {
        Register();
        var owner = new Harmony(Owner);
        owner.Patch(equip, postfix: Hook(nameof(OtherPostfix)));
        var foreign = new Harmony(Foreign);
        foreign.Patch(
            equip,
            prefix: Hook(nameof(OtherPrefix)),
            postfix: Hook(nameof(OtherPostfix)),
            finalizer: Hook(nameof(OtherFinalizer))
        );
        foreign.Patch(equip, ilmanipulator: Hook(nameof(OtherManipulator)));
        foreign.Patch(unequip, postfix: Hook(nameof(OtherPostfix)));

        string[] retained = Snapshot(includeIndex: true)
            .Where(s => !s.Contains(Token(equipHook)) && !s.Contains(Token(unequipHook)))
            .ToArray();

        Request(azuEpi);
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 0, string.Join("\n", errors));
        Assert.That(!Present(equip, equipHook) && !Present(unequip, unequipHook), "broad hooks removed");
        Assert.That(
            retained.SequenceEqual(Snapshot(includeIndex: true).Where(s => !s.Contains(":" + Ours + ":"))),
            "all retained hooks and their ordering indices unchanged"
        );

        MethodBase[] ours = Harmony
            .GetAllPatchedMethods()
            .Where(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours))
            .ToArray();

        Assert.That(
            ours.Length == 1 && ours[0] == refresh && Harmony.GetPatchInfo(refresh)!.Postfixes.Single().owner == Ours,
            "only the local preview update receives the stance postfix"
        );
        Assert.That(
            !Array.Exists(typeof(Plugin).Assembly.GetReferencedAssemblies(), a => a.Name == azuEpi.GetName().Name),
            "no hard AzuEPI assembly dependency"
        );
        Assert.That(messages.Count(m => m.StartsWith("Preview.AzuEPI: APPLIED")) == 1, "applied log");
        string[] applied = Snapshot();
        CompatibilityInstaller.Verify();
        Assert.That(
            applied.SequenceEqual(Snapshot()) && messages.Count(m => m.StartsWith("Preview.AzuEPI: APPLIED")) == 1,
            "verification idempotent"
        );
    }

    [Test]
    public void WaitsUntilStartVerificationForDeferredAzuEpiRegistrations()
    {
        Request(azuEpi);
        Register();
        Assert.That(
            Present(equip, equipHook) && Present(unequip, unequipHook),
            "prepare leaves AzuEPI behavior intact"
        );
        CompatibilityInstaller.Verify();
        Assert.That(
            errors.Count == 0 && !Present(equip, equipHook) && !Present(unequip, unequipHook),
            "deferred registrations removed"
        );
    }

    [Test]
    public void AbsentOptionalModRetainsAllExistingHooks()
    {
        Register();
        string[] before = Snapshot();
        Request(null);
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 0 && before.SequenceEqual(Snapshot()), "absent optional mod safe");
    }

    [Test]
    public void UnsupportedAssemblyRejectedWithoutMutation()
    {
        Register();
        string[] before = Snapshot();
        Request(typeof(CharacterPreviewTests).Assembly);
        CompatibilityInstaller.Verify();
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("Preview.AzuEPI: NOT APPLIED"),
            "unsupported build reported"
        );
        Assert.That(before.SequenceEqual(Snapshot()), "hash rejection leaves hooks intact");
    }

    [Test]
    public void MissingSecondPostfixCannotPartiallyRemoveFirst()
    {
        Register(includeUnequip: false);
        RejectionLeavesHooks();
    }

    [Test]
    public void MissingRetainedVisualRefreshPathLeavesBroadHooksIntact()
    {
        Register(includeVisuals: false);
        RejectionLeavesHooks();
    }

    [Test]
    public void MissingRetainedLocalAnimationUpdatePathLeavesBroadHooksIntact()
    {
        Register(includeAnimation: false);
        RejectionLeavesHooks();
    }

    [Test]
    public void WrongHarmonyOwnerLeavesBothHooksIntact()
    {
        Register(unequipOwner: Foreign);
        RejectionLeavesHooks();
    }

    [Test]
    public void ExpectedMethodRegisteredAsPrefixIsRejected()
    {
        Register(includeUnequip: false);
        new Harmony(Owner).Patch(unequip, prefix: new HarmonyMethod(unequipHook));
        RejectionLeavesHooks();
    }

    [Test]
    public void DuplicateExpectedMethodAsIlManipulatorIsRejected()
    {
        Register();

        MethodInfo tryRefresh = AccessTools.Method(
            azuEpi.GetType("AzuEPI.Game.PlayerPreview.PlayerPreviewManager", true),
            "TryRefresh"
        );

        new Harmony(Foreign).Patch(tryRefresh, prefix: Hook(nameof(SkipRefresh)));
        new Harmony(Foreign).Patch(unequip, ilmanipulator: new HarmonyMethod(unequipHook));
        RejectionLeavesHooks();
    }

    [Test]
    public void FailureDuringSecondRemovalRestoresFirstAzuEpiHook()
    {
        Register();
        string[] before = Snapshot();

        MethodInfo unpatch = AccessTools.Method(typeof(Harmony), "Unpatch", [typeof(MethodBase), typeof(MethodInfo)]);

        new Harmony(Failure).Patch(unpatch, prefix: Hook(nameof(RejectSecondRemoval)));
        rejectRemoval = true;
        Request(azuEpi);
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 1 && errors[0].Contains("AzuEPI hooks retained"), "rollback reported");
        Assert.That(before.SequenceEqual(Snapshot()), "original owner/method/priority/order constraints restored");
    }

    [Test]
    public void FailureAfterSecondRemovalRestoresBothHooksAndRemovesStancePostfix()
    {
        Register();
        string[] before = Snapshot();

        MethodInfo unpatch = AccessTools.Method(typeof(Harmony), "Unpatch", [typeof(MethodBase), typeof(MethodInfo)]);

        new Harmony(Failure).Patch(unpatch, finalizer: Hook(nameof(RejectAfterSecondRemoval)));
        rejectRemoval = true;
        Request(azuEpi);
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 1 && errors[0].Contains("AzuEPI hooks retained"), "rollback reported");
        Assert.That(before.SequenceEqual(Snapshot()), "both original hooks restored and replacement removed");
    }

    [Test]
    public void LocalWeaponStanceFollowsSourceWithoutRepeatingUnchangedWrites()
    {
        Register();
        Request(azuEpi);
        CompatibilityInstaller.Verify();
        MethodInfo sync = Harmony.GetPatchInfo(refresh)!.Postfixes.Single(p => p.owner == Ours).PatchMethod;
        Player local = Fake<Player>(1);
        Player clone = Fake<Player>(2);
        sourceAnimator = Fake<Animator>(3);
        previewAnimator = Fake<Animator>(4);
        animatorField.SetValue(local, sourceAnimator);
        animatorField.SetValue(clone, previewAnimator);
        Player.m_localPlayer = local;
        previewField.SetValue(null, clone);
        StubAnimator();
        sourceState = 3;
        sourceBlend = 3;
        previewState = 0;
        previewBlend = 0;
        writes = 0;
        sync.Invoke(null, [local]);
        Assert.That(previewState == 3 && previewBlend == 3 && writes == 2, "bow stance copied");
        sync.Invoke(null, [local]);
        Assert.That(writes == 2, "unchanged stance does not write again");
        sourceState = 4;
        sourceBlend = 4;
        sync.Invoke(null, [local]);
        Assert.That(previewState == 4 && previewBlend == 4 && writes == 4, "sword/shield stance copied");
        sourceState = 0;
        sourceBlend = 0;
        sync.Invoke(null, [Fake<Player>(5)]);
        Assert.That(writes == 4, "unrelated humanoid ignored");
        previewField.SetValue(null, null);
        sync.Invoke(null, [local]);
        Assert.That(writes == 4, "missing preview ignored");
        previewField.SetValue(null, clone);
        animatorField.SetValue(clone, null);
        sync.Invoke(null, [local]);
        Assert.That(writes == 4, "missing preview animator ignored");
        animatorField.SetValue(clone, previewAnimator);
        Player.m_localPlayer = null;
        sync.Invoke(null, [local]);
        Assert.That(writes == 4, "absent local player ignored");
        Player.m_localPlayer = local;
        animatorField.SetValue(local, null);
        sync.Invoke(null, [local]);
        Assert.That(writes == 4, "missing source animator ignored");
        animatorField.SetValue(local, sourceAnimator);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(clone, IntPtr.Zero);
        sync.Invoke(null, [local]);
        Assert.That(writes == 4, "destroyed preview ignored");
    }

    private static MethodInfo AzuEpiHook(string suffix) =>
        AccessTools.Method(
            azuEpi.GetType("AzuEPI.Game.PlayerPreview.PreviewInstantRefresh_" + suffix, true),
            "Postfix"
        );

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(CharacterPreviewTests), name));

    private static void Register(
        bool includeUnequip = true,
        bool includeVisuals = true,
        string unequipOwner = Owner,
        bool includeAnimation = true
    )
    {
        new Harmony(Owner).Patch(
            equip,
            postfix: new HarmonyMethod(equipHook)
            {
                priority = Priority.High,
                before = ["CrossModCompat.Tests.Preview.Before"],
                after = ["CrossModCompat.Tests.Preview.After"],
            }
        );

        if (includeUnequip)
            new Harmony(unequipOwner).Patch(unequip, postfix: new HarmonyMethod(unequipHook));

        if (includeVisuals)
            new Harmony(Owner).Patch(visuals, postfix: new HarmonyMethod(visualHook));

        if (includeAnimation)
            new Harmony(Owner).Patch(animation, postfix: new HarmonyMethod(animationHook));
    }

    private static void Request(Assembly? assembly) =>
        CompatibilityInstaller.Install(guid => guid == Owner ? assembly : null, messages.Add, messages.Add, errors.Add);

    private static void RejectionLeavesHooks()
    {
        string[] before = Snapshot();
        Request(azuEpi);
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 1 && errors[0].StartsWith("Preview.AzuEPI: NOT APPLIED"), "guard rejected");
        Assert.That(before.SequenceEqual(Snapshot()), "preflight leaves every hook intact");
    }

    private static bool Present(MethodInfo target, MethodInfo method) =>
        Harmony.GetPatchInfo(target)?.Postfixes.Any(p => p.PatchMethod == method) == true;

    private static string Token(MethodInfo method) => method.DeclaringType!.FullName + "." + method.Name;

    private static string[] Snapshot(bool includeIndex = false)
    {
        var result = new List<string>();
        foreach (MethodInfo target in new[] { equip, unequip, visuals, animation, refresh })
        {
            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null)
                continue;

            void Add(string kind, IEnumerable<Patch> patches)
            {
                result.AddRange(
                    patches.Select(p =>
                        target.Name
                        + ":"
                        + kind
                        + ":"
                        + p.owner
                        + ":"
                        + Token(p.PatchMethod)
                        + ":"
                        + p.priority
                        + ":"
                        + string.Join(",", p.before)
                        + ":"
                        + string.Join(",", p.after)
                        + ":"
                        + p.debug
                        + ":"
                        + p.debugEmitPath
                        + (includeIndex ? ":" + p.index : "")
                    )
                );
            }

            Add("prefix", info.Prefixes);
            Add("postfix", info.Postfixes);
            Add("transpiler", info.Transpilers);
            Add("finalizer", info.Finalizers);
            Add("ilmanipulator", info.ILManipulators);
        }

        return result.OrderBy(s => s, StringComparer.Ordinal).ToArray();
    }

    private static void Cleanup()
    {
        rejectRemoval = false;
        new Harmony(Failure).UnpatchSelf();
        new Harmony(Foreign).UnpatchSelf();
        new Harmony(Owner).UnpatchSelf();
        CharacterPreviewPatch.Group.Reset();
        Player.m_localPlayer = null;

        if (previewField != null)
            previewField.SetValue(null, null);

        foreach (IntPtr pointer in nativeIds)
            Marshal.FreeHGlobal(pointer);

        nativeIds.Clear();
    }

    private static void OtherPrefix() { }

    private static void OtherPostfix() { }

    private static void OtherManipulator() { }

    private static bool SkipRefresh() => false;

    private static T Fake<T>(int id)
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        // Unity 6 reads the instance ID straight out of m_CachedPtr, so allocate a dummy pointer or == explodes
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        nativeIds.Add(pointer);
        Marshal.WriteInt32(pointer, id);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, pointer);
        return value;
    }

    private static void StubAnimator()
    {
        var fixture = new Harmony(Foreign);
        fixture.Patch(
            AccessTools.Method(typeof(Animator), "GetInteger", [typeof(string)]),
            prefix: Hook(nameof(ReadState))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Animator), "GetFloat", [typeof(string)]),
            prefix: Hook(nameof(ReadBlend))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Animator), "SetInteger", [typeof(string), typeof(int)]),
            prefix: Hook(nameof(WriteState))
        );
        fixture.Patch(
            AccessTools.Method(typeof(Animator), "SetFloat", [typeof(string), typeof(float)]),
            prefix: Hook(nameof(WriteBlend))
        );
    }

    private static bool ReadState(Animator __instance, string __0, ref int __result)
    {
        Assert.That(__0 == "statei", "only weapon stance integer read");
        __result = ReferenceEquals(__instance, sourceAnimator) ? sourceState : previewState;
        return false;
    }

    private static bool ReadBlend(Animator __instance, string __0, ref float __result)
    {
        Assert.That(__0 == "statef", "only weapon stance blend read");
        __result = ReferenceEquals(__instance, sourceAnimator) ? sourceBlend : previewBlend;
        return false;
    }

    private static bool WriteState(Animator __instance, string __0, int __1)
    {
        Assert.That(
            ReferenceEquals(__instance, previewAnimator) && __0 == "statei",
            "only preview stance integer written"
        );
        previewState = __1;
        writes++;
        return false;
    }

    private static bool WriteBlend(Animator __instance, string __0, float __1)
    {
        Assert.That(
            ReferenceEquals(__instance, previewAnimator) && __0 == "statef",
            "only preview stance blend written"
        );
        previewBlend = __1;
        writes++;
        return false;
    }

    private static Exception? OtherFinalizer(Exception? __exception) => __exception;

    private static void RejectSecondRemoval(Harmony __instance, MethodBase __0)
    {
        if (rejectRemoval && __instance.Id == Ours && __0 == unequip)
            throw new InvalidOperationException("Injected second-removal failure");
    }

    private static Exception? RejectAfterSecondRemoval(Harmony __instance, MethodBase __0, Exception? __exception)
    {
        return rejectRemoval && __instance.Id == Ours && __0 == unequip
            ? new InvalidOperationException("Injected failure after second removal")
            : __exception;
    }
}
