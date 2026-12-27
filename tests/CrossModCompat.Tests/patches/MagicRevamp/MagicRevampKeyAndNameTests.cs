using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
[ClientOnly]
public sealed class MagicRevampKeyAndNameTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.KeyAndName";
    private static readonly Harmony fixture = new Harmony(Fixture);

    private static KeyCode held;
    private static string? pressed;
    private static string? bound;
    private static bool staff;
    private static bool handled;

    private Assembly? magic;
    private Player? previousPlayer;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "MagicRevamp.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path != null)
            magic = Assembly.LoadFrom(path);
    }

    [SetUp]
    public void SetUp()
    {
        if (magic == null)
            Assert.Ignore("MagicRevamp is not installed");

        previousPlayer = Player.m_localPlayer;
    }

    [TearDown]
    public void TearDown()
    {
        MagicRevampSpellNamePatch.Group.Reset();
        MagicRevampCycleKeyPatch.Group.Reset();
        fixture.UnpatchSelf();
        Player.m_localPlayer = previousPlayer!;
    }

    [Test]
    public void NameIsWrittenAgainInANewWorld()
    {
        MethodInfo awake = AccessTools.Method(typeof(Hud), "Awake");
        fixture.Patch(awake, prefix: Hook(nameof(Skip)));
        MagicRevampSpellNamePatch.Prepare(magic);
        MagicRevampSpellNamePatch.Verify();
        Assert.That(MagicRevampSpellNamePatch.Group.Enabled, "the group did not install");

        FieldInfo written = AccessTools.Field(
            magic!.GetType("MagicRevamp.Patches.HudPatch", true),
            "_lastSpellEquipped"
        );

        written.SetValue(null, "Fireball");
        awake.Invoke(FormatterServices.GetUninitializedObject(typeof(Hud)), null);
        Assert.That(written.GetValue(null), Is.Empty);
    }

    [TestCase(KeyCode.G, "G", "OpenRadial", true, false, TestName = "Next spell leaves the quick menu closed")]
    [TestCase(KeyCode.G, "G", "OpenRadial", false, true, TestName = "Quick menu opens without a staff")]
    [TestCase(KeyCode.H, "H", "OpenRadial", true, true, TestName = "Quick menu opens with a key of its own")]
    [TestCase(KeyCode.G, "H", "OpenRadial", true, true, TestName = "Quick menu opens while the spell key is held")]
    [TestCase(KeyCode.G, "G", "Sit", true, true, TestName = "Other keys still work with a staff")]
    public void OneKeyDoesOneThing(KeyCode key, string menuKey, string button, bool holdsStaff, bool expected)
    {
        (held, bound, pressed, staff, handled) = (key, "<Keyboard>/" + menuKey, button, holdsStaff, false);
        MethodInfo menu = AccessTools.Method(typeof(Player), "HandleRadialInput");
        Type cycle = magic!.GetType("MagicRevamp.Functions.CycleSpells", true);

        fixture.Patch(menu, prefix: new HarmonyMethod(Hook(nameof(Handle)).method) { priority = Priority.Last });
        fixture.Patch(AccessTools.Method(cycle, "StavesEquipped"), prefix: Hook(nameof(HoldsStaff)));
        fixture.Patch(AccessTools.Method(typeof(ZInput), "GetButtonDown"), prefix: Hook(nameof(IsPressed)));
        fixture.Patch(AccessTools.Method(typeof(ZInput.ButtonDef), "GetActionPath"), prefix: Hook(nameof(Binding)));
        fixture.Patch(AccessTools.Method(typeof(Input), "GetKey", [typeof(KeyCode)]), prefix: Hook(nameof(IsHeld)));
        fixture.Patch(AccessTools.Method(typeof(UnityEngine.Object), "op_Inequality"), prefix: Hook(nameof(IsOther)));

        var config = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/unsaved.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        FieldInfo setting = AccessTools.Field(magic.GetType("MagicRevamp.Plugin", true), "_cycleSpell");
        FieldInfo keys = AccessTools.Field(typeof(ZInput), "m_instance");
        object previousKeys = keys.GetValue(null);
        object previous = setting.GetValue(null);
        setting.SetValue(null, config.Bind("2- General", "Cycle Spell", KeyCode.G));
        object input = FormatterServices.GetUninitializedObject(typeof(ZInput));
        var menuButton = (ZInput.ButtonDef)FormatterServices.GetUninitializedObject(typeof(ZInput.ButtonDef));

        AccessTools
            .Field(typeof(ZInput), "m_buttons")
            .SetValue(input, new Dictionary<string, ZInput.ButtonDef> { ["OpenRadial"] = menuButton });

        keys.SetValue(null, input);

        try
        {
            MagicRevampCycleKeyPatch.Prepare(magic);
            MagicRevampCycleKeyPatch.Verify();
            Assert.That(MagicRevampCycleKeyPatch.Group.Enabled, "the group did not install");

            var player = (Player)FormatterServices.GetUninitializedObject(typeof(Player));
            Player.m_localPlayer = player;
            menu.Invoke(player, null);
            Assert.That(handled, Is.EqualTo(expected));
        }
        finally
        {
            setting.SetValue(null, previous);
            keys.SetValue(null, previousKeys);
        }
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.DeclaredMethod(typeof(MagicRevampKeyAndNameTests), name));

    private static bool Skip() => false;

    private static bool Handle(bool __runOriginal)
    {
        handled = __runOriginal;
        return false;
    }

    private static bool HoldsStaff(ref bool __result)
    {
        __result = staff;
        return false;
    }

    private static bool IsPressed(string __0, ref bool __result)
    {
        __result = __0 == pressed;
        return false;
    }

    private static bool Binding(ref string? __result)
    {
        __result = bound;
        return false;
    }

    private static bool IsHeld(KeyCode __0, ref bool __result)
    {
        __result = __0 == held;
        return false;
    }

    private static bool IsOther(object __0, object __1, ref bool __result)
    {
        __result = !ReferenceEquals(__0, __1);
        return false;
    }
}
