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
public sealed class MagicRevampOwnerTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.Owner";
    private const long Me = 41;
    private const long Other = 42;

    private const long AliceId = 7001;
    private const long BobId = 7002;

    private static readonly List<(Skills.SkillType, float)> learned = [];
    private static Player caster = null!;
    private static short? sent;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private Assembly? magic;
    private uint next;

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

        sent = null;
        ZDOMan man = Fake<ZDOMan>();
        Set(typeof(ZDOMan), "m_sessionID", man, Me);
        Set(typeof(ZDOMan), "m_clientChangeQueue", man, new HashSet<ZDOID>());
        Set(typeof(ZDOMan), "s_instance", null, man);
        Set(typeof(ZNet), "m_instance", null, Fake<ZNet>());
        Hook(typeof(ZNet), "IsServer", nameof(No));
        Hook(typeof(ZDOMan), "SetDirtySector", nameof(Skip));
        Hook(typeof(ZNetView), "InvokeRPC", nameof(Sent), typeof(string), typeof(object[]));
        Hook(typeof(ZLog), "Log", nameof(Skip));
        Hook(typeof(HitData), "GetAttacker", nameof(Attacker));
        Hook(typeof(Player), "RaiseSkill", nameof(Learn));

        caster = WithView(Fake<Player>(), typeof(Character), Me);
        View(caster, typeof(Character)).GetZDO().Set(ZDOVars.s_playerID, AliceId);
        Set(typeof(Player), "m_localPlayer", null, caster);
    }

    [TearDown]
    public void TearDown()
    {
        MagicRevampSpellPatch.Group.Reset();
        MagicRevampSummonPatch.Group.Reset();
        fixture.UnpatchSelf();
        learned.Clear();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
    }

    [TestCase(typeof(TreeBase), "woodcutting", Skills.SkillType.WoodCutting, 1)]
    [TestCase(typeof(TreeLog), "woodcutting", Skills.SkillType.WoodCutting, 1)]
    [TestCase(typeof(Destructible), "mining", Skills.SkillType.Pickaxes, 1)]
    [TestCase(typeof(MineRock), "mining", Skills.SkillType.Pickaxes, 1)]
    [TestCase(typeof(MineRock5), "mining", Skills.SkillType.Pickaxes, 2)]
    public void SpellsReachTheOwnerWithTheirTier(Type type, string scroll, Skills.SkillType skill, int times)
    {
        Read(scroll);
        Install();

        Hit((IDestructible)Target(type, Other));
        Assert.That(sent, Is.EqualTo(3), "the tool tier");
        Assert.That(learned, Is.EqualTo(Enumerable.Repeat((skill, 0.2f), times)));
    }

    // MagicRevamp looks after your own things itself, and twice would be too much
    [TestCase("woodcutting", Me, TestName = "A tree of your own is left to MagicRevamp")]
    [TestCase("mining", Other, TestName = "A mining spell does nothing extra to a tree")]
    [TestCase("fireball", Other, TestName = "Other spells do nothing extra to a tree")]
    public void OtherHitsStayAsTheyAre(string scroll, long owner)
    {
        Read(scroll);
        Install();

        Hit((IDestructible)Target(typeof(TreeBase), owner));
        Assert.That(sent, Is.EqualTo(0), "the tool tier");
        Assert.That(learned, Is.Empty);
    }

    [TestCase("woodcutting", false)]
    [TestCase("mining", false)]
    [TestCase("fireball", true)]
    public void OnlyOtherSpellsHurtCreatures(string scroll, bool hurts)
    {
        Read(scroll);
        Install();

        Humanoid creature = WithView(Fake<Humanoid>(), typeof(Character), Other);
        creature.m_weakSpots = [];
        Hit(creature);
        Assert.That(sent.HasValue, Is.EqualTo(hurts));
    }

    [TestCase(AliceId, Other, Me, true, TestName = "Your summon stays yours when somebody else owns it")]
    [TestCase(AliceId, Other, Other, true, TestName = "Your summon stays yours after you rejoined")]
    [TestCase(BobId, Me, Me, false, TestName = "Somebody else's summon stays theirs when you own it")]
    [TestCase(0, Me, Other, true, TestName = "Old summons still belong to their owner")]
    [TestCase(0, Other, Me, false, TestName = "Old summons still don't belong to anybody else")]
    public void SummonsBelongToTheirCaster(long summoner, long owner, long creator, bool mine)
    {
        InstallSummons();
        (Humanoid ulv, Tameable tameable) = Summon(owner, creator);
        View(ulv, typeof(Character)).GetZDO().Set(MagicRevampSummonPatch.CasterKey, summoner);
        AssertMine(ulv, tameable, mine);
    }

    // Two players can have the same name, and a summon also follows others and stays where it's told to
    [Test]
    public void SummonRemembersWhoCalledItFirst()
    {
        InstallSummons();
        (Humanoid ulv, Tameable tameable) = Summon(Me, Me);
        ZDO zdo = View(ulv, typeof(Character)).GetZDO();
        tameable.Command(caster, message: false);
        zdo.SetOwnerInternal(Other);
        zdo.Set(ZDOVars.s_follow, "");
        AssertMine(ulv, tameable, mine: true);

        View(caster, typeof(Character)).GetZDO().Set(ZDOVars.s_playerID, BobId);
        zdo.SetOwnerInternal(Me);
        tameable.Command(caster);
        AssertMine(ulv, tameable, mine: false);

        (ulv, tameable) = Summon(Me, Other);
        tameable.Command(caster);
        Assert.That(
            View(ulv, typeof(Character)).GetZDO().GetLong(MagicRevampSummonPatch.CasterKey),
            Is.Zero,
            "calling somebody else's summon makes it yours"
        );
    }

    private void InstallSummons()
    {
        var file = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/unsaved.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        Type plugin = magic!.GetType("MagicRevamp.Plugin", true);
        Set(plugin, "_unSummonKey", null, file.Bind("2- General", "Unsummon Key", new KeyboardShortcut(KeyCode.F)));
        Set(typeof(Localization), "m_instance", null, Fake<Localization>());
        Hook(typeof(Localization), "Localize", nameof(Same), typeof(string));
        Hook(typeof(Component), "get_gameObject", nameof(Thing));
        Hook(typeof(UnityEngine.Object), "get_name", nameof(Name));
        Hook(typeof(Character), "IsTamed", nameof(Yes));
        Hook(typeof(Character), "IsTamed", nameof(Yes), typeof(float));

        MagicRevampSummonPatch.Prepare(magic);
        MagicRevampSummonPatch.Verify();
        Assert.That(MagicRevampSummonPatch.Group.Enabled, "the group did not install");
    }

    private (Humanoid, Tameable) Summon(long owner, long creator)
    {
        Humanoid ulv = WithView(Fake<Humanoid>(), typeof(Character), owner, creator);
        Tameable tameable = Fake<Tameable>();
        Set(typeof(Tameable), "m_character", tameable, ulv);
        Set(typeof(Tameable), "m_nview", tameable, View(ulv, typeof(Character)));
        return (ulv, tameable);
    }

    private void AssertMine(Humanoid ulv, Tameable tameable, bool mine)
    {
        object[] hint = [tameable, "Ulv"];
        AccessTools.Method(magic!.GetType("MagicRevamp.Patches.TameablePatch", true), "Postfix").Invoke(null, hint);
        Assert.That(((string)hint[1]).Contains("$bmr_unsummon"), Is.EqualTo(mine), "the hint on screen");

        Type lambdas = AccessTools.Inner(magic.GetType("MagicRevamp.Plugin", true), "<>c");
        object goes = AccessTools.Method(lambdas, "<Update>b__26_0").Invoke(Activator.CreateInstance(lambdas), [ulv]);
        Assert.That(goes, Is.EqualTo(mine), "the key");
    }

    private void Install()
    {
        MagicRevampSpellPatch.Prepare(magic);
        MagicRevampSpellPatch.Verify();
        Assert.That(MagicRevampSpellPatch.Group.Enabled, "the group did not install");
    }

    // A staff in hand and a scroll of tier 3 to go with it
    private void Read(string scroll)
    {
        Set(typeof(Humanoid), "m_rightItem", caster, Item("staff", ItemDrop.ItemData.ItemType.TwoHandedWeapon));
        ItemDrop.ItemData ammo = Item("$bmr_scroll_" + scroll, ItemDrop.ItemData.ItemType.Ammo);
        ammo.m_shared.m_toolTier = 3;
        Set(typeof(Humanoid), "m_ammoItem", caster, ammo);
    }

    private static ItemDrop.ItemData Item(string name, ItemDrop.ItemData.ItemType type) =>
        new ItemDrop.ItemData
        {
            m_shared = new ItemDrop.ItemData.SharedData
            {
                m_name = name,
                m_itemType = type,
                m_ammoType = "$ammo_spells",
            },
        };

    private Component Target(Type type, long owner)
    {
        var target = (Component)Fake(type);
        WithView(target, type, owner);

        if (type == typeof(MineRock) || type == typeof(MineRock5))
            Hook(type, "GetAreaIndex", nameof(FirstArea));

        if (target is MineRock5)
        {
            FieldInfo areas = AccessTools.Field(type, "m_hitAreas");
            areas.SetValue(target, Activator.CreateInstance(areas.FieldType));
        }

        return target;
    }

    private static void Hit(IDestructible target)
    {
        var hit = new HitData { m_hitCollider = Fake<BoxCollider>() };
        hit.m_damage.m_chop = 20f;
        hit.m_damage.m_pickaxe = 20f;
        target.Damage(hit);
    }

    private T WithView<T>(T target, Type type, long owner, long creator = Me)
        where T : Component
    {
        ZDO zdo = Fake<ZDO>();
        zdo.m_uid = new ZDOID(creator, ++next);
        zdo.SetOwnerInternal(owner);
        ZNetView view = Fake<ZNetView>();
        Set(typeof(ZNetView), "m_zdo", view, zdo);
        Set(type, "m_nview", target, view);
        return target;
    }

    private static ZNetView View(Component target, Type type) =>
        (ZNetView)AccessTools.Field(type, "m_nview").GetValue(target);

    private void Set(Type type, string name, object? target, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (field.IsStatic && !saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(target, value);
    }

    private void Hook(Type type, string method, string prefix, params Type[] parameters) =>
        fixture.Patch(
            AccessTools.Method(type, method, parameters.Length == 0 && method != "IsTamed" ? null : parameters),
            prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(MagicRevampOwnerTests), prefix))
        );

    private static T Fake<T>()
        where T : class => (T)Fake(typeof(T));

    private static object Fake(Type type)
    {
        object result = FormatterServices.GetUninitializedObject(type);

        if (typeof(UnityEngine.Object).IsAssignableFrom(type))
            AccessTools.Field(type, "m_CachedPtr").SetValue(result, new IntPtr(93003));

        return result;
    }

    private static bool Skip() => false;

    private static bool Sent(string __0, object[] parameters)
    {
        if (__0 != "Command")
            sent = ((HitData)parameters[0]).m_toolTier;

        return false;
    }

    private static bool Attacker(ref Character __result)
    {
        __result = caster;
        return false;
    }

    private static bool Learn(Skills.SkillType skill, float value)
    {
        learned.Add((skill, value));
        return false;
    }

    private static bool FirstArea(ref int __result)
    {
        __result = 0;
        return false;
    }

    private static bool Same(string text, ref string __result)
    {
        __result = text;
        return false;
    }

    private static bool Thing(ref GameObject? __result)
    {
        __result = Fake<GameObject>();
        return false;
    }

    private static bool Name(ref string __result)
    {
        __result = "BMR_SummonUlv(Clone)";
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }
}
