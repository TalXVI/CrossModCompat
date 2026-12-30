using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
    private static readonly NativeFakes native = new();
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

        communityPatch = Program.Load("ValheimCommunityPatch.dll");
        if (communityPatch == null)
            return;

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
        TabAudioPatch.Prepare();
        TabAudioPatch.Verify();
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
            TabAudioPatch.Prepare();
            TabAudioPatch.Verify();
            new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
            ButtonSfx button = native.Fake<ButtonSfx>();
            GameObject sound = native.Fake<GameObject>();
            GameObject vibration = native.Fake<GameObject>();
            button.m_sfxPrefab = sound;
            Player.m_localPlayer = native.Fake<Player>();
            InventoryGui gui = native.Fake<InventoryGui>();

            gui.m_setActiveGroupEffects = new EffectList
            {
                m_effectPrefabs = [new EffectList.EffectData { m_enabled = true, m_prefab = sound }],
            };

            AccessTools.Method(vcpGroup, "SetActiveGroupPostfix").Invoke(null, [gui, true, true]);
            using var ticket = ScopedOverride.TabAudioTicket(new TabAudioTicket(button, sound, Time.frameCount));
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
            TabAudioPatch.Prepare();
            TabAudioPatch.Verify();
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
        ButtonSfx a = native.Fake<ButtonSfx>();
        ButtonSfx b = native.Fake<ButtonSfx>();
        GameObject sound = native.Fake<GameObject>();
        GameObject other = native.Fake<GameObject>();
        var token = new TabAudioTicket(a, sound, 10);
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
        TabAudioPatch.Prepare();
        TabAudioPatch.Verify();
        new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
        ButtonSfx button = native.Fake<ButtonSfx>();
        GameObject sound = native.Fake<GameObject>();
        GameObject vibration = native.Fake<GameObject>();
        SetTimer("m_sfxTimer", -100);
        SetTimer("m_vibrationTimer", -100);
        using var ticket = ScopedOverride.TabAudioTicket(new TabAudioTicket(button, sound, Time.frameCount));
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
        TabAudioPatch.Prepare();
        TabAudioPatch.Verify();
        new Harmony(Fixture).Patch(instantiate, prefix: Hook(nameof(Instantiate)));
        ButtonSfx a = native.Fake<ButtonSfx>();
        ButtonSfx b = native.Fake<ButtonSfx>();
        GameObject sound = native.Fake<GameObject>();
        GameObject vibration = native.Fake<GameObject>();

        using (ScopedOverride.TabAudioTicket(new TabAudioTicket(a, sound, Time.frameCount)))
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
    public void SpawnedOverridesCannotQualifyAsClick()
    {
        ZSFX expected = native.Fake<ZSFX>();
        ZSFX actual = native.Fake<ZSFX>();
        AudioClip clip = native.Fake<AudioClip>();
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

        actual.m_audioClips = [native.Fake<AudioClip>()];
        Assert.That(!Match(), "different clip retained");
        actual.m_audioClips = null!;
        Assert.That(!Match(), "missing clip retained");
    }

    [Test]
    [ClientOnly]
    public void FinalizerRestoresNestedScope()
    {
        TabAudioPatch.Prepare();
        TabAudioPatch.Verify();
        InventoryGui gui = native.Fake<InventoryGui>();
        gui.m_tabCraft = native.Fake<UnityEngine.UI.Button>();
        gui.m_tabUpgrade = native.Fake<UnityEngine.UI.Button>();
        TabAudioPatch.BeginCraft(gui, out _);
        TabAudioPatch.BeginUpgrade(gui, out TabAudioPatch.Scope? outer);
        var error = new InvalidOperationException("fixture");
        Exception? result = TabAudioPatch.End(error, outer);
        Assert.That(ReferenceEquals(result, error), "nested finalizer exception propagates");
        Assert.That(ReferenceEquals(TabAudioPatch.scope, outer), "outer craft scope restored");
    }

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

    private static void Cleanup()
    {
        new Harmony(Fixture).UnpatchSelf();

        foreach (string field in new[] { "scope", "ticket" })
            AccessTools.Field(typeof(TabAudioPatch), field).SetValue(null, null);

        TabAudioPatch.Group.Reset();

        native.Dispose();
        created.Clear();
    }
}
