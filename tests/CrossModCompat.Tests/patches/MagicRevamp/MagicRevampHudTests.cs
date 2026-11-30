using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

[TestFixture]
public sealed class MagicRevampHudTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.Hud";
    private const string Failure = Fixture + ".Failure";
    private static readonly List<IntPtr> pointers = [];
    private static readonly List<string> errors = [];
    private static Assembly? magic;
    private static MethodInfo target = null!;
    private static MethodInfo magicRevampPostfix = null!;
    private static Hud hud = null!;
    private static Player player = null!;
    private static object toggle = null!;
    private static Type toggleType = null!;
    private static ConfigEntry<Color> spellColor = null!;
    private static Color observed;
    private static int writes;
    private static int otherCalls;
    private static bool rejectAfterRemoval;
    private static readonly Color DefaultColor = new Color(255, 255, 255, 1);

    private FieldInfo? helperField;
    private object? previousHelper;
    private Player? previousPlayer;
    private FieldInfo? enabledField;
    private FieldInfo? colorField;
    private object? previousEnabled;
    private object? previousColor;
    private LogScope? logScope;
    private bool clientReady;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string[] files = Directory.GetFiles(
            Path.Combine(Program.Profile, "BepInEx/plugins"),
            "MagicRevamp.dll",
            SearchOption.AllDirectories
        );

        if (files.Length == 0)
            return;

        magic = Assembly.LoadFrom(files.Single());

        if (Program.IsServer)
            return;

        Type patch = magic.GetType("MagicRevamp.Patches.HudPatch", true)!;
        target = AccessTools.Method(typeof(Hud), "UpdateCrosshair", [typeof(Player), typeof(float)]);
        magicRevampPostfix = AccessTools.Method(patch, "UpdateCrosshair_Postfix");
        var fixture = new Harmony(Fixture);
        helperField = AccessTools.Field(typeof(BepInEx.ThreadingHelper), "<Instance>k__BackingField");
        previousHelper = helperField.GetValue(null);
        previousPlayer = Player.m_localPlayer;

        var threading = (BepInEx.ThreadingHelper)
            FormatterServices.GetUninitializedObject(typeof(BepInEx.ThreadingHelper));

        AccessTools.Field(typeof(BepInEx.ThreadingHelper), "_invokeLock").SetValue(threading, new object());
        helperField.SetValue(null, threading);

        var config = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/magic-hud-unsaved.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        toggleType = magic.GetType("MagicRevamp.Functions.Toggle", true)!;

        MethodInfo bind = typeof(ConfigFile)
            .GetMethods()
            .Single(m =>
                m.Name == "Bind"
                && m.IsGenericMethodDefinition
                && m.GetParameters().Length == 4
                && m.GetParameters()[0].ParameterType == typeof(string)
                && m.GetParameters()[3].ParameterType == typeof(string)
            );

        toggle = bind.MakeGenericMethod(toggleType)
            .Invoke(config, ["2- General", "Spell Hud", Enum.Parse(toggleType, "On"), ""])!;
        spellColor = config.Bind("2- General", "Spell Crosshair Color", DefaultColor, "");
        Type plugin = magic.GetType("MagicRevamp.Plugin", true)!;
        enabledField = AccessTools.Field(plugin, "_enableSpellHud");
        colorField = AccessTools.Field(plugin, "_spellCrosshairColor");
        previousEnabled = enabledField.GetValue(null);
        previousColor = colorField.GetValue(null);
        enabledField.SetValue(null, toggle);
        colorField.SetValue(null, spellColor);
        fixture.Patch(AccessTools.PropertySetter(typeof(Graphic), "color"), prefix: Hook(nameof(CaptureColor)));
        fixture.Patch(AccessTools.Method(typeof(UnityEngine.Object), "op_Equality"), prefix: Hook(nameof(Equal)));
        fixture.Patch(AccessTools.Method(typeof(UnityEngine.Object), "op_Inequality"), prefix: Hook(nameof(NotEqual)));
        fixture.Patch(target, prefix: Hook(nameof(SkipOriginal)), postfix: Hook(nameof(OtherPostfix)));
        hud = (Hud)FormatterServices.GetUninitializedObject(typeof(Hud));
        player = (Player)FormatterServices.GetUninitializedObject(typeof(Player));
        hud.m_crosshair = Fake<Image>();
        Player.m_localPlayer = player;
        logScope = LogScope.Capture(info: _ => { }, error: errors.Add);
        clientReady = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        logScope?.Dispose();
        logScope = null;
        rejectAfterRemoval = false;
        new Harmony(Failure).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
        MagicRevampHudPatch.Group.Reset();

        if (clientReady)
        {
            enabledField?.SetValue(null, previousEnabled);
            colorField?.SetValue(null, previousColor);
            Player.m_localPlayer = previousPlayer!;
            helperField?.SetValue(null, previousHelper);
            clientReady = false;
        }

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }

    [SetUp]
    public void SetUp()
    {
        errors.Clear();
        rejectAfterRemoval = false;
        new Harmony(Failure).UnpatchSelf();
        MagicRevampHudPatch.Group.Reset();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();

        if (clientReady)
            Player.m_localPlayer = player;
    }

    [Test]
    public void InactiveWithoutMagicRevamp()
    {
        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampHudPatch.Prepare(null);
        MagicRevampHudPatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains(": MagicRevamp absent; inactive.")),
            "absent mod is reported inactive"
        );
    }

    [Test]
    [ServerOnly]
    public void InactiveOnDedicatedServers()
    {
        if (magic == null)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var messages = new List<string>();
        using var _ = LogScope.Capture(info: messages.Add);
        MagicRevampHudPatch.Prepare(magic);
        MagicRevampHudPatch.Verify();
        Assert.That(
            messages.Exists(m => m.Contains("client-only; inactive on dedicated server")),
            "server role is reported inactive"
        );
    }

    [Test]
    [ClientOnly]
    public void RejectUnexpectedHooks()
    {
        if (!clientReady)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        try
        {
            errors.Clear();
            Register(Fixture);
            MagicRevampHudPatch.Prepare(magic);
            MagicRevampHudPatch.Verify();
            Assert.That(errors.Count == 1 && Present(magicRevampPostfix), "wrong owner leaves the hook intact");
            new Harmony(Fixture).Unpatch(target, magicRevampPostfix);
            errors.Clear();
            Register(Mods.MagicRevamp);
            Register(Fixture);
            MagicRevampHudPatch.Prepare(magic);
            MagicRevampHudPatch.Verify();
            Assert.That(
                errors.Count == 1
                    && Harmony.GetPatchInfo(target).Postfixes.Count(p => p.PatchMethod == magicRevampPostfix) == 2,
                "duplicate registrations remain intact"
            );
        }
        finally
        {
            new Harmony(Fixture).Unpatch(target, magicRevampPostfix);
        }
    }

    [Test]
    [ClientOnly]
    public void RestoreAfterFailure()
    {
        if (!clientReady)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        var failure = new Harmony(Failure);

        try
        {
            errors.Clear();
            Register(Mods.MagicRevamp, priority: Priority.High);

            MethodInfo unpatch = AccessTools.Method(
                typeof(Harmony),
                "Unpatch",
                [typeof(MethodBase), typeof(MethodInfo)]
            );

            failure.Patch(unpatch, finalizer: Hook(nameof(FailAfterRemoval)));
            rejectAfterRemoval = true;
            MagicRevampHudPatch.Prepare(magic);
            MagicRevampHudPatch.Verify();
            rejectAfterRemoval = false;
            Patch restored = Harmony.GetPatchInfo(target).Postfixes.Single(p => p.PatchMethod == magicRevampPostfix);
            Assert.That(
                errors.Count == 1
                    && restored.owner == Mods.MagicRevamp
                    && restored.priority == Priority.High
                    && restored.before.SequenceEqual(["hud-before"])
                    && restored.after.SequenceEqual(["hud-after"]),
                "rollback restores MagicRevamp's owner and ordering metadata"
            );
        }
        finally
        {
            rejectAfterRemoval = false;
            failure.UnpatchSelf();
        }
    }

    [Test]
    [ClientOnly]
    public void UnsupportedBuild()
    {
        if (!clientReady)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        Register(Mods.MagicRevamp);

        try
        {
            MagicRevampHudPatch.Prepare(typeof(MagicRevampHudTests).Assembly);
            throw new Exception("unsupported build accepted");
        }
        catch (NotSupportedException) { }

        Assert.That(Present(magicRevampPostfix), "hash rejection leaves the MagicRevamp postfix intact");
    }

    [Test]
    [ClientOnly]
    public void ColorsAndRemoval()
    {
        if (!clientReady)
            Assert.Ignore("MagicRevamp.dll is not installed in PROFILE_PATH.");

        errors.Clear();
        Register(Mods.MagicRevamp);
        SetEnabled(true);
        spellColor.Value = DefaultColor;
        Invoke(player, Color.yellow);
        Assert.That(
            writes == 1 && Same(observed, DefaultColor),
            "MagicRevamp overwrites the native hover color even with its default setting"
        );
        Invoke((Player)FormatterServices.GetUninitializedObject(typeof(Player)), Color.yellow);
        Assert.That(writes == 0 && Same(observed, Color.yellow), "MagicRevamp ignores a nonlocal player");
        SetEnabled(false);
        Invoke(player, Color.yellow);
        Assert.That(
            writes == 1 && Same(observed, Color.white),
            "MagicRevamp overwrites hover when its spell HUD is disabled"
        );
        MagicRevampHudPatch.Prepare(magic);
        Assert.That(Present(magicRevampPostfix), "prepare waits for deferred MagicRevamp registrations");
        MagicRevampHudPatch.Verify();
        Assert.That(errors.Count == 0 && !Present(magicRevampPostfix), "the exact MagicRevamp postfix is removed");

        foreach (bool enabled in new[] { true, false })
        {
            SetEnabled(enabled);

            foreach (Color color in new[] { Color.white, Color.red })
            {
                spellColor.Value = color;

                foreach (Color native in new[] { Color.yellow, new Color(1, 1, 1, .5f) })
                {
                    Invoke(player, native);
                    Assert.That(
                        writes == 0 && Same(observed, native) && otherCalls == 1,
                        "native color and the unrelated postfix are retained"
                    );
                }
            }
        }

        Player.m_localPlayer = null;
        Invoke(null, Color.yellow);
        Assert.That(
            writes == 0 && Same(observed, Color.yellow) && otherCalls == 1,
            "no-player invocation leaves native state alone"
        );
        Player.m_localPlayer = player;
        MagicRevampHudPatch.Prepare(magic);
        MagicRevampHudPatch.Verify();
        Assert.That(errors.Count == 0 && !Present(magicRevampPostfix), "repeated installation is idempotent");
    }

    private static void Register(string owner, int priority = Priority.Normal) =>
        new Harmony(owner).Patch(
            target,
            postfix: new HarmonyMethod(magicRevampPostfix)
            {
                priority = priority,
                before = ["hud-before"],
                after = ["hud-after"],
            }
        );

    private static bool Present(MethodInfo method) =>
        Harmony.GetPatchInfo(target)?.Postfixes.Any(p => p.PatchMethod == method) == true;

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampHudTests), name));

    private static void SetEnabled(bool enabled) =>
        toggle.GetType().GetProperty("Value")!.SetValue(toggle, Enum.Parse(toggleType, enabled ? "On" : "Off"));

    private static void Invoke(Player? who, Color seed)
    {
        observed = seed;
        writes = 0;
        otherCalls = 0;
        target.Invoke(hud, [who, 0f]);
    }

    private static bool CaptureColor(Color __0)
    {
        observed = __0;
        writes++;
        return false;
    }

    private static bool Equal(UnityEngine.Object __0, UnityEngine.Object __1, ref bool __result)
    {
        __result = ReferenceEquals(__0, __1);
        return false;
    }

    private static bool NotEqual(UnityEngine.Object __0, UnityEngine.Object __1, ref bool __result)
    {
        __result = !ReferenceEquals(__0, __1);
        return false;
    }

    private static bool SkipOriginal() => false;

    private static void OtherPostfix() => otherCalls++;

    private static bool Same(Color a, Color b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

    private static Exception? FailAfterRemoval(Harmony __instance, MethodBase __0, Exception? __exception) =>
        rejectAfterRemoval && __instance.Id == MagicRevampHudPatch.Group.Owner && __0 == target
            ? new InvalidOperationException("Injected failure after removal")
            : __exception;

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
}
