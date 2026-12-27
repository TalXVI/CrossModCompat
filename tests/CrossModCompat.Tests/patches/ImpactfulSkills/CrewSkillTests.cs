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
public sealed class CrewSkillTests
{
    private const string Fixture = "CrossModCompat.Tests.CrewSkill";
    private const long Me = 41;

    private static readonly Dictionary<Player, float> skills = [];
    private static MethodInfo? sail;
    private static MethodInfo? paddle;
    private static float sailing;
    private static float paddling;

    private readonly Dictionary<FieldInfo, object?> saved = [];
    private readonly Harmony fixture = new Harmony(Fixture);
    private readonly List<Player> crew = [];
    private Assembly? impact;
    private Ship ship = null!;
    private uint next;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(
                Path.Combine(Program.Profile, "BepInEx/plugins"),
                "ImpactfulSkills.dll",
                SearchOption.AllDirectories
            )
            .SingleOrDefault();

        if (path != null)
            impact = Assembly.LoadFrom(path);
    }

    [SetUp]
    public void SetUp()
    {
        if (impact == null)
            Assert.Ignore("ImpactfulSkills is not installed");

        ZDOMan man = Fake<ZDOMan>();
        AccessTools.Field(typeof(ZDOMan), "m_clientChangeQueue").SetValue(man, new HashSet<ZDOID>());
        Replace(typeof(ZDOMan), "s_instance", man);
        Replace(typeof(ZNet), "m_instance", Fake<ZNet>());
        fixture.Patch(AccessTools.Method(typeof(ZNet), "IsServer"), prefix: Hook(nameof(No)));
        fixture.Patch(AccessTools.Method(typeof(ZDOMan), "SetDirtySector"), prefix: Hook(nameof(Skip)));

        var file = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/unsaved.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        Setting(file, "EnableVoyager", true);
        Setting(file, "VoyagerBonusesPastLevel100", false);
        Setting(file, "VoyagerSailingSpeedFactor", 1f);
        Setting(file, "EnableFriendsRowSpeedBonus", true);
        Setting(file, "MaxFriendsRowSpeedBonus", 0.5f);
        Setting(file, "VoyagerPaddleSpeedBonus", 1f);
        Setting(file, "VoyagerPaddleSpeedBonusLevel", 25f);

        Type voyaging = impact.GetType("ImpactfulSkills.patches.Voyaging", true);
        Replace(voyaging, "VoyagingSkill", (Skills.SkillType)4711);
        sail = AccessTools.Method(AccessTools.Inner(voyaging, "VoyagerSpeedPatch"), "Postfix");
        paddle = AccessTools.Method(AccessTools.Inner(voyaging, "PaddlingIsFasterPatch"), "PaddleSpeedImprovement");

        fixture.Patch(AccessTools.Method(typeof(Player), "GetSkillLevel"), prefix: Hook(nameof(OwnLevel)));
        fixture.Patch(AccessTools.Method(typeof(Player), "GetSkillFactor"), prefix: Hook(nameof(OwnFactor)));

        fixture.Patch(
            AccessTools.Method(typeof(Ship), "CustomFixedUpdate"),
            prefix: new HarmonyMethod(Hook(nameof(Move)).method) { priority = Priority.Last }
        );

        ship = Fake<Ship>();
        ship.m_shipControlls = Fake<ShipControlls>();
        SetView(typeof(ShipControlls), ship.m_shipControlls, NewRecord());
        AccessTools.Field(typeof(Ship), "m_players").SetValue(ship, crew);
    }

    [TearDown]
    public void TearDown()
    {
        CrewSkillPatch.Group.Reset();
        fixture.UnpatchSelf();
        crew.Clear();
        skills.Clear();

        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
    }

    // Half a bonus for each skilled crew member on top of the helmsman's, no matter whose PC moves the boat
    [TestCase(0, 0, 1f, 1f, TestName = "Nobody has the skill")]
    [TestCase(100, 0, 1.5f, 1f, TestName = "Owner helps the one steering")]
    [TestCase(0, 100, 2f, 2f, TestName = "The one steering has the skill")]
    [TestCase(100, 100, 3f, 2f, TestName = "Both have the skill")]
    public void EverybodyCountsForWhatTheyDo(int owner, int steering, float expectedSail, float expectedPaddle)
    {
        Player me = Aboard(owner);
        Player.m_localPlayer = me;
        Steers(Aboard(steering));
        Install();

        ship.CustomFixedUpdate(0.02f);
        Assert.That(sailing, Is.EqualTo(expectedSail).Within(0.001f), "the sail");
        Assert.That(paddling, Is.EqualTo(expectedPaddle).Within(0.001f), "the paddle");
    }

    [Test]
    public void CrewHelpsAnOwnerWhoSteers()
    {
        Player.m_localPlayer = Aboard(50);
        Steers(Player.m_localPlayer);
        Aboard(100);
        Aboard(40);
        Install();

        ship.CustomFixedUpdate(0.02f);
        Assert.That(sailing, Is.EqualTo(1.5f * 1.7f).Within(0.001f));
    }

    [Test]
    public void OwnerWhoFellOffDoesNotHelp()
    {
        Player.m_localPlayer = Aboard(100);
        Steers(Aboard(0));
        Aboard(40);
        Install();
        crew.Remove(Player.m_localPlayer);

        ship.CustomFixedUpdate(0.02f);
        Assert.That(sailing, Is.EqualTo(1.2f).Within(0.001f));
    }

    [Test]
    public void OwnersSkillCountsWhileNobodySteers()
    {
        Player.m_localPlayer = Aboard(50);
        Aboard(100);
        Install();

        ship.CustomFixedUpdate(0.02f);
        Assert.That(sailing, Is.EqualTo(1.5f * 1.5f).Within(0.001f));
    }

    private void Install()
    {
        CrewSkillPatch.Prepare(impact);
        CrewSkillPatch.Verify();
        Assert.That(CrewSkillPatch.Group.Enabled, "the group did not install");

        // Everybody aboard has the mod, so each PC writes its own player's skill
        Player owner = Player.m_localPlayer;

        foreach (Player player in crew)
        {
            Player.m_localPlayer = player;
            ship.CustomFixedUpdate(0.02f);
        }

        Player.m_localPlayer = owner;
    }

    private Player Aboard(float skill)
    {
        Replace(typeof(Player), "m_localPlayer", Player.m_localPlayer);
        Player player = Fake<Player>();
        ZDO record = NewRecord();
        record.Set(ZDOVars.s_playerID, 1000L + crew.Count);
        SetView(typeof(Character), player, record);
        skills[player] = skill;
        crew.Add(player);
        return player;
    }

    private void Steers(Player player) =>
        ((ZNetView)AccessTools.Field(typeof(ShipControlls), "m_nview").GetValue(ship.m_shipControlls))
            .GetZDO()
            .Set(ZDOVars.s_user, player.GetPlayerID());

    private ZDO NewRecord()
    {
        ZDO zdo = Fake<ZDO>();
        zdo.m_uid = new ZDOID(Me, ++next);
        zdo.SetOwnerInternal(Me);
        return zdo;
    }

    private static void SetView(Type type, object target, ZDO record)
    {
        ZNetView view = Fake<ZNetView>();
        AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, record);
        AccessTools.Field(type, "m_nview").SetValue(target, view);
    }

    private void Setting<T>(ConfigFile file, string name, T value) =>
        Replace(impact!.GetType("ImpactfulSkills.ValConfig", true), name, file.Bind("Voyager", name, value));

    private void Replace(Type type, string name, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    private static T Fake<T>()
        where T : class
    {
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));

        if (result is UnityEngine.Object)
            AccessTools.Field(typeof(T), "m_CachedPtr").SetValue(result, new IntPtr(93002));

        return result;
    }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.DeclaredMethod(typeof(CrewSkillTests), name));

    // What ImpactfulSkills does to a push of 1 while the boat moves
    private static bool Move(Ship __instance)
    {
        object[] force = [__instance, Vector3.forward];
        sail!.Invoke(null, force);
        sailing = ((Vector3)force[1]).z;
        paddling = ((Vector3)paddle!.Invoke(null, [Vector3.forward])).z;
        return false;
    }

    // Like the game, a PC only knows the skills of its own player
    private static bool OwnLevel(Player __instance, ref float __result)
    {
        __result = ReferenceEquals(__instance, Player.m_localPlayer) ? skills[__instance] : 0f;
        return false;
    }

    private static bool OwnFactor(Player __instance, ref float __result)
    {
        __result = ReferenceEquals(__instance, Player.m_localPlayer) ? skills[__instance] / 100f : 0f;
        return false;
    }

    private static bool No(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool Skip() => false;
}
