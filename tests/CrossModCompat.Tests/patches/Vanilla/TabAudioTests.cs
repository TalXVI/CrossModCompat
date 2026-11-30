using System;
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
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class TabAudioTests
{
    private const string Ours = "CrossModCompat.UI.TabAudio";
    private const string Fixture = "CrossModCompat.Tests.TabAudio";
    private static readonly List<GameObject> created = [];
    private static readonly List<IntPtr> pointers = [];
    private static readonly MethodInfo play = AccessTools.Method(typeof(ButtonSfx), "PlaySfx");

    private static readonly MethodInfo instantiate = typeof(Object)
        .GetMethods()
        .Single(m => m.Name == "Instantiate" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
        .MakeGenericMethod(typeof(GameObject));

    private Assembly? communityPatch;
    private Type? vcpGroup;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        if (Program.IsServer)
            return;

        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx", "plugins"),
                "ValheimCommunityPatch.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path == null)
            return;

        communityPatch = Assembly.LoadFrom(path);
        vcpGroup = communityPatch.GetType("ValheimCommunityPatch.Patches.Correctness.DoubleClickSoundPatch");
    }

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown() => Cleanup();

    [Test]
    [ServerOnly]
    public void DedicatedRoleRemainsInactive()
    {
        Prepare();
        Verify();
        Assert.That(!TabAudioPatch.Group.Enabled, "server never enables UI behavior");
        Assert.That(
            !Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours)),
            "server has no UI hooks"
        );
    }

    [Test]
    [ClientOnly]
    public void PreservesVibrationAndSoundTimerWithVcpDoubleClickFix()
    {
        if (communityPatch == null || vcpGroup == null)
            Assert.Ignore("ValheimCommunityPatch.dll is not installed in PROFILE_PATH.");

        const string owner = "MidnightsFX.ValheimCommunityPatch";
        string configPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".cfg");
        var config = new BepInEx.Configuration.ConfigFile(configPath, false);
        Type settings = communityPatch.GetType("ValheimCommunityPatch.ValConfig", true)!;
        FieldInfo configField = AccessTools.Field(settings, "cfg");
        object? previousConfig = configField.GetValue(null);
        Player? previousPlayer = Player.m_localPlayer;

        try
        {
            configField.SetValue(null, config);
            AccessTools.Method(vcpGroup, "BindConfig").Invoke(null, null);
            new Harmony(owner).CreateClassProcessor(vcpGroup).Patch();
            Prepare();
            Verify();
            new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
            ButtonSfx button = Fake<ButtonSfx>(1);
            GameObject sound = Fake<GameObject>(2);
            GameObject vibration = Fake<GameObject>(3);
            button.m_sfxPrefab = sound;
            Player.m_localPlayer = Fake<Player>(4);
            InventoryGui gui = Fake<InventoryGui>(5);

            gui.m_setActiveGroupEffects = new EffectList
            {
                m_effectPrefabs = [new EffectList.EffectData { m_enabled = true, m_prefab = sound }],
            };

            AccessTools.Method(vcpGroup, "SetActiveGroupPostfix").Invoke(null, [gui, true, true]);
            using var ticket = ScopedOverride.TabAudioTicket(NewTicket(button, sound, Time.frameCount));
            SetTimer("m_sfxTimer", -100);
            SetTimer("m_vibrationTimer", -100);
            play.Invoke(button, [sound, vibration]);
            Assert.That(
                created.SequenceEqual(new[] { vibration }),
                "duplicate audio is skipped and vibration is retained"
            );
            Assert.That(
                LastFrame("m_sfxTimer") == Time.frameCount && LastFrame("m_vibrationTimer") == Time.frameCount,
                "both original timers reset"
            );
        }
        finally
        {
            new Harmony(owner).UnpatchSelf();
            configField.SetValue(null, previousConfig);
            Player.m_localPlayer = previousPlayer!;

            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }

    [Test]
    [ClientOnly]
    public void RejectsDuplicateVcpClickHooksWithoutRemovingThem()
    {
        if (communityPatch == null || vcpGroup == null)
            Assert.Ignore("ValheimCommunityPatch.dll is not installed in PROFILE_PATH.");

        const string owner = "MidnightsFX.ValheimCommunityPatch";
        MethodInfo hook = AccessTools.Method(vcpGroup, "PlaySfxPrefix");
        var errors = new List<string>();

        try
        {
            using var _ = LogScope.Capture(error: errors.Add);
            var harmony = new Harmony(owner);
            harmony.Patch(play, prefix: new HarmonyMethod(hook));
            harmony.Patch(play, prefix: new HarmonyMethod(hook));
            Prepare();
            Verify();
            Assert.That(!TabAudioPatch.Group.Enabled, "ambiguous VCP hooks left the audio group enabled");
            Assert.That(
                errors.Count == 1 && errors[0].StartsWith("UI.TabAudio: NOT APPLIED"),
                "missing rejection diagnostic"
            );
            Assert.That(
                Harmony.GetPatchInfo(play)!.Prefixes.Count(p => p.owner == owner && p.PatchMethod == hook) == 2,
                "rejection removed VCP hooks"
            );
            Assert.That(
                !Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours)),
                "rejection left CMC hooks installed"
            );
        }
        finally
        {
            new Harmony(owner).UnpatchSelf();
        }
    }

    private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code) =>
        TabAudioPatch.Rewrite(code, play);

    [Test]
    [ClientOnly]
    public void RewritesOnlySoundInstantiation()
    {
        List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(play);
        var result = Rewrite(original).ToList();
        Assert.That(result.Count == original.Count + 1, "only one extra instance argument");
        int index = original.FindIndex(i => i.Calls(instantiate));
        Assert.That(
            index >= 0
                && ILMatch.Sequence(
                    result,
                    index,
                    ILMatch.Is(OpCodes.Ldarg_0),
                    i => i.operand is MethodInfo helper && helper.DeclaringType == typeof(TabAudioPatch)
                ),
            "instance supplied to the scoped helper in place of the audio call"
        );
        result.RemoveAt(index);
        result[index] = original[index];
        Assert.That(Same(original, result), "all branches, timer resets, vibration and labels preserved");
    }

    [Test]
    [ClientOnly]
    public void RejectsMissingOrAmbiguousAudioCalls()
    {
        foreach (bool extra in new[] { false, true })
        {
            List<CodeInstruction> source = PatchProcessor.GetOriginalInstructions(play);
            int index = source.FindIndex(i => i.Calls(instantiate));

            if (extra)
                source.Insert(index, new CodeInstruction(source[index]));
            else
                source.RemoveAt(index);

            Assert.That(Same(source, Rewrite(source).ToList()), "mismatch retains original instructions");
        }
    }

    [Test]
    [ClientOnly]
    public void TicketRequiresSameComponentAndConsumesOnce()
    {
        ButtonSfx a = Fake<ButtonSfx>(1);
        ButtonSfx b = Fake<ButtonSfx>(2);
        GameObject sound = Fake<GameObject>(3);
        GameObject other = Fake<GameObject>(4);
        TabAudioTicket token = NewTicket(a, sound, 10);
        Assert.That(
            !token.Consume(b, sound, 10) && !token.Consume(a, other, 10) && !token.Consume(a, sound, 11),
            "unrelated playback retained"
        );
        Assert.That(token.Consume(a, sound, 10) && !token.Consume(a, sound, 10), "one redundant sound skipped");
    }

    [Test]
    [ClientOnly]
    public void PatchedButtonKeepsTimerGatesAndVibration()
    {
        Prepare();
        Verify();
        new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
        ButtonSfx button = Fake<ButtonSfx>(1);
        GameObject sound = Fake<GameObject>(2);
        GameObject vibration = Fake<GameObject>(3);
        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        using var ticket = ScopedOverride.TabAudioTicket(NewTicket(button, sound, Time.frameCount));
        play.Invoke(button, [sound, vibration]);
        Assert.That(
            created.SequenceEqual(new[] { vibration }),
            "duplicate audio skipped; vibration instantiated normally"
        );
        Assert.That(
            LastFrame("m_sfxTimer") == Time.frameCount && LastFrame("m_vibrationTimer") == Time.frameCount,
            "both original timers reset"
        );
        play.Invoke(button, [sound, vibration]);
        Assert.That(created.Count == 1, "same-frame audio and vibration gates still reject");
        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        play.Invoke(button, [sound, vibration]);
        Assert.That(
            created.SequenceEqual(new[] { vibration, sound, vibration }),
            "consumed ticket leaves subsequent calls unchanged"
        );
    }

    [Test]
    [ClientOnly]
    public void MissingTicketKeepsOrdinarySound()
    {
        Prepare();
        Verify();
        new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
        ButtonSfx a = Fake<ButtonSfx>(1);
        ButtonSfx b = Fake<ButtonSfx>(2);
        GameObject sound = Fake<GameObject>(3);
        GameObject vibration = Fake<GameObject>(4);

        using (ScopedOverride.TabAudioTicket(NewTicket(a, sound, Time.frameCount)))
        {
            SetTimer("m_sfxTimer", -100);
            SetTimer("m_vibrationTimer", -100);
            play.Invoke(b, [sound, vibration]);
            Assert.That(created.SequenceEqual(new[] { sound, vibration }), "unrelated component unaffected");
        }

        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        play.Invoke(a, [sound, vibration]);
        Assert.That(created.SequenceEqual(new[] { sound, vibration, sound, vibration }), "ordinary feedback retained");
    }

    [Test]
    [ClientOnly]
    public void RetainsForeignRegistrationsOnFailedVerify()
    {
        new Harmony(Fixture).Patch(play, prefix: Hook(nameof(OtherPrefix)));
        Patch foreign = Harmony.GetPatchInfo(play)!.Prefixes.Single(p => p.owner == Fixture);
        Prepare();
        Assert.That(Harmony.GetPatchInfo(play)!.Prefixes.Contains(foreign), "foreign registration retained");
        _ = Rewrite(new[] { new CodeInstruction(OpCodes.Ret) }).ToArray();
        Verify();
        Assert.That(
            !Harmony.GetAllPatchedMethods().Any(m => Harmony.GetPatchInfo(m)!.Owners.Contains(Ours)),
            "entire group removed on mismatch"
        );
        Assert.That(Harmony.GetPatchInfo(play)!.Prefixes.Contains(foreign), "foreign hook survives rollback");
    }

    [Test]
    [ClientOnly]
    public void SpawnedOverridesCannotQualifyAsClick()
    {
        ZSFX expected = Fake<ZSFX>(1);
        ZSFX actual = Fake<ZSFX>(2);
        AudioClip clip = Fake<AudioClip>(3);
        foreach (ZSFX sound in new[] { expected, actual })
        {
            sound.m_audioClips = [clip];
            sound.m_playOnAwake = true;
            sound.m_minPitch = sound.m_maxPitch = 1f;
            sound.m_minVol = sound.m_maxVol = 0.6f;
        }

        bool Match() => TabAudioPatch.MatchingSound(expected, actual);

        Assert.That(Match(), "same sound accepted");

        foreach (
            string field in new[]
            {
                "m_playOnAwake",
                "m_maxConcurrentSources",
                "m_minDelay",
                "m_maxDelay",
                "m_minPitch",
                "m_maxPitch",
                "m_minVol",
                "m_maxVol",
                "m_fadeInDuration",
            }
        )
        {
            FieldInfo f = AccessTools.Field(typeof(ZSFX), field);
            object previous = f.GetValue(actual);
            object value;
            if (f.FieldType == typeof(bool))
                value = false;
            else if (f.FieldType == typeof(int))
                value = 1;
            else
                value = 0.5f;

            f.SetValue(actual, value);
            Assert.That(!Match(), field + " override retained");
            f.SetValue(actual, previous);
        }

        actual.m_audioClips = [Fake<AudioClip>(4)];
        Assert.That(!Match(), "different clip retained");
        actual.m_audioClips = null!;
        Assert.That(!Match(), "missing clip retained");
    }

    [Test]
    [ClientOnly]
    public void RepeatedInstallStaysIdempotent()
    {
        Prepare();
        Verify();

        static int Registrations() =>
            Harmony.GetAllPatchedMethods().Sum(m => Guard.All(Harmony.GetPatchInfo(m)).Count(h => h.owner == Ours));

        int before = Registrations();
        Prepare();
        Verify();
        Assert.That(before > 0 && TabAudioPatch.Group.Enabled && Registrations() == before, "registrations unchanged");
    }

    [Test]
    [ClientOnly]
    public void FinalizerRestoresNestedScope()
    {
        Prepare();
        Verify();
        new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
        InventoryGui gui = Fake<InventoryGui>(10);
        gui.m_tabCraft = Fake<UnityEngine.UI.Button>(11);
        gui.m_tabUpgrade = Fake<UnityEngine.UI.Button>(12);
        TabAudioPatch.BeginCraft(gui, out _);
        TabAudioPatch.BeginUpgrade(gui, out TabAudioPatch.Scope? outer);
        var error = new InvalidOperationException("fixture");
        Exception? result = TabAudioPatch.End(error, outer);
        Assert.That(ReferenceEquals(result, error), "nested finalizer exception propagates");
        Assert.That(ReferenceEquals(TabAudioPatch.scope, outer), "outer craft scope restored");
        ButtonSfx craft = Fake<ButtonSfx>(13);
        ButtonSfx other = Fake<ButtonSfx>(14);
        GameObject sound = Fake<GameObject>(15);
        GameObject vibration = Fake<GameObject>(16);
        using var ticket = ScopedOverride.TabAudioTicket(NewTicket(craft, sound, Time.frameCount));
        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        play.Invoke(craft, [sound, vibration]);
        Assert.That(
            created.SequenceEqual(new[] { vibration }),
            "restored outer scope still suppresses its matching click"
        );
        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        play.Invoke(other, [sound, vibration]);
        Assert.That(
            created.SequenceEqual(new[] { vibration, sound, vibration }),
            "restored outer scope does not suppress an unrelated click"
        );
    }

    private static void Prepare() => TabAudioPatch.Prepare();

    private static void Verify() => TabAudioPatch.Verify();

    private static TabAudioTicket NewTicket(ButtonSfx source, GameObject sound, int frame) =>
        new TabAudioTicket(source, sound, frame);

    private static bool Same(IList<CodeInstruction> a, IList<CodeInstruction> b) =>
        a.Count == b.Count
        && a.Zip(
                b,
                (x, y) =>
                    x.opcode == y.opcode
                    && Equals(x.operand, y.operand)
                    && x.labels.SequenceEqual(y.labels)
                    && x.blocks.SequenceEqual(y.blocks)
            )
            .All(v => v);

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(TabAudioTests), name));

    private static bool Instantiate(GameObject __0, ref GameObject __result)
    {
        created.Add(__0);
        __result = __0;
        return false;
    }

    private static void OtherPrefix() { }

    private static void SetTimer(string name, int last)
    {
        var timer = new SfxTimer();
        AccessTools.Field(typeof(SfxTimer), "m_lastTriggerFrame").SetValue(timer, last);
        AccessTools.Field(typeof(ButtonSfx), name).SetValue(null, timer);
    }

    private static int LastFrame(string name) =>
        (int)
            AccessTools
                .Field(typeof(SfxTimer), "m_lastTriggerFrame")
                .GetValue(AccessTools.Field(typeof(ButtonSfx), name).GetValue(null));

    private static T Fake<T>(int id)
        where T : Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, id);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
        return value;
    }

    private static void Cleanup()
    {
        new Harmony(Fixture).UnpatchSelf();

        foreach (string field in new[] { "scope", "ticket" })
            AccessTools.Field(typeof(TabAudioPatch), field).SetValue(null, null);

        TabAudioPatch.Group.Reset();

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
        created.Clear();
    }
}
