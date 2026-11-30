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

[TestFixture]
public sealed class MagicRevampEitrTests
{
    private const string FixtureOwner = "CrossModCompat.Tests.MagicRevampEitr";
    private const string OtherOwner = "CrossModCompat.Tests.MagicRevampEitr.Other";
    private static readonly List<IntPtr> pointers = [];
    private static Assembly? magic;
    private static Assembly? backpacks;
    private static MethodInfo target = null!;
    private static MethodInfo magicRevampTranspiler = null!;
    private static MethodInfo magicRevampHelper = null!;
    private static Player local = null!;
    private static Player remote = null!;
    private static Inventory localInventory = null!;
    private static Inventory remoteInventory = null!;
    private static Inventory? book;
    private static ItemDrop.ItemData localWeapon = null!;
    private static ItemDrop.ItemData remoteWeapon = null!;
    private static float skill;
    private static float adjustment;

    private string? magicPath;
    private bool clientModsReady;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        magicPath = Find(Program.Profile, "MagicRevamp.dll");
        string? backpacksPath = Find(Program.Profile, "Backpacks.dll");
        if (Program.IsServer || magicPath == null || backpacksPath == null)
            return;

        magic = Assembly.LoadFrom(magicPath);
        backpacks = Assembly.LoadFrom(backpacksPath);
        Type patch = magic.GetType("MagicRevamp.Patches.AttackPatch", true)!;
        target = AccessTools.Method(typeof(Attack), "GetAttackEitr", [typeof(Character), typeof(ItemDrop.ItemData)]);
        magicRevampTranspiler = AccessTools.Method(patch, "EitrTranspiler");
        magicRevampHelper = AccessTools.Method(patch, "GetAttackEitr");
        clientModsReady = true;
    }

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown() => Cleanup();

    [Test]
    [ClientOnly]
    public void AbsentModKeepsEitrInactive()
    {
        MagicRevampEitrPatch.Group.Reset();
        MagicRevampEitrPatch.Prepare(null);
        MagicRevampEitrPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(MagicRevampEitrPatch.Group.Owner), "absent mod installed an eitr hook");
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedMagicRevampBuild()
    {
        bool rejected = false;
        try
        {
            MagicRevampEitrPatch.Prepare(typeof(MagicRevampEitrTests).Assembly);
        }
        catch (NotSupportedException exception)
        {
            rejected = exception.Message.Contains("CrossModCompat.Tests build changed");
        }

        Assert.That(
            rejected && !Harmony.HasAnyPatches(MagicRevampEitrPatch.Group.Owner),
            "unsupported MagicRevamp build installed an eitr hook"
        );
    }

    private void RequireClientMods()
    {
        if (!clientModsReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");
    }

    [Test]
    [ClientOnly]
    public void UsesSelectedScrollAndGameSkill()
    {
        RequireClientMods();
        Setup();
        Install();
        ItemDrop.ItemData staff = Item("$ammo_spells", 17, 0);
        ItemDrop.ItemData first = Item("$ammo_spells", 31, 0);
        ItemDrop.ItemData selected = Item("$ammo_spells", 73, 1);
        localWeapon = remoteWeapon = staff;
        localInventory.GetAllItems().Add(first);
        localInventory.GetAllItems().Add(selected);
        Equip(local, selected);
        Attack active = staff.m_shared.m_attack.Clone();
        AccessTools.Field(typeof(Attack), "m_character").SetValue(active, local);
        Cost(active, local, staff, 73, "equipped scroll, not first slot");
        Equip(local, null);
        Cost(active, local, staff, 31, "inventory scroll before auto-equip");
        first.m_shared.m_attack.m_attackEitr = 47;
        Cost(active, local, staff, 47, "updated item cost");
        Equip(local, Item("arrows", 99, 0));
        Cost(active, local, staff, 47, "wrong-type equipped item");
        Equip(local, Item("$ammo_spells", 88, 0));
        Cost(active, local, staff, 47, "stale equipped item");
        localInventory.GetAllItems().Clear();
        Equip(local, null);
        Cost(active, local, staff, 17, "no matching ammo");
        book = new Inventory(true);
        ItemDrop.ItemData bookScroll = Item("$ammo_spells", 61, 0);
        book.GetAllItems().Add(bookScroll);
        Cost(active, local, staff, 61, "unequipped book scroll");
        Equip(local, bookScroll);
        Cost(active, local, staff, 61, "equipped book scroll");
        ItemDrop.ItemData ordinary = Item("arrows", 23, 0);
        Cost(active, local, ordinary, 23, "non-spell weapon while a staff is equipped");
        localWeapon = ordinary;
        book = null;
        localInventory.GetAllItems().Add(selected);
        Equip(local, selected);
        Cost(active, local, staff, 73, "passed spell weapon while another weapon is equipped");
        localWeapon = staff;
        Attack secondary = Fake<Attack>();
        secondary.m_attackEitr = 103;
        Cost(secondary, local, staff, 73, "secondary receiver");
        AccessTools.Field(typeof(Attack), "m_character").SetValue(ordinary.m_shared.m_attack, local);
        Cost(ordinary.m_shared.m_attack, local, ordinary, 23, "initialized shared blocker");
        Assert.That(ordinary.m_shared.m_attack.m_attackEitr == 23, "shared blocker remains unchanged");
        book = new Inventory(true);
        book.GetAllItems().Add(bookScroll);
        Equip(local, bookScroll);
        skill = 0.5f;
        adjustment = 5;
        new Harmony(OtherOwner).Patch(target, postfix: Hook(nameof(AdjustCost)));
        Cost(active, local, staff, 55.935f, "skill reduction and another postfix");
        skill = adjustment = 0;
        bookScroll.m_shared.m_attack.m_attackEitr = 0;
        Cost(active, local, staff, 0, "zero scroll cost");
        bookScroll.m_shared.m_attack.m_attackEitr = 61;
        ItemDrop.ItemData remoteScroll = Item("$ammo_spells", 79, 0);
        remoteInventory.GetAllItems().Add(remoteScroll);
        Cost(active, remote, staff, 79, "remote player uses their inventory");
        Cost(staff.m_shared.m_attack, local, staff, 61, "direct query without an active attack");
        Cost(active, Fake<Humanoid>(), staff, 17, "non-player attack");
        Assert.That(
            staff.m_shared.m_attack.m_attackEitr == 17
                && AccessTools.Field(typeof(Attack), "m_character").GetValue(staff.m_shared.m_attack) == null,
            "shared staff attack remains unchanged"
        );
    }

    [Test]
    [ClientOnly]
    public void RequiresInventoryRepairAndMagicRevampHook()
    {
        if (!clientModsReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        Setup();
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);
        MagicRevampEitrPatch.Prepare(magic);
        MagicRevampEitrPatch.Verify();
        Assert.That(
            errors.Exists(m => m.StartsWith("MagicRevamp.Eitr: NOT APPLIED")),
            "unready inventory repair is reported"
        );
        Assert.That(!Harmony.HasAnyPatches(MagicRevampEitrPatch.Group.Owner), "no dependent patch is installed");
        PrepareInventory();
        new Harmony(Mods.MagicRevamp).Unpatch(target, HarmonyPatchType.Transpiler, Mods.MagicRevamp);
        errors.Clear();
        MagicRevampEitrPatch.Prepare(magic);
        MagicRevampEitrPatch.Verify();
        Assert.That(
            errors.Exists(m => m.StartsWith("MagicRevamp.Eitr: NOT APPLIED")),
            "missing MagicRevamp hook is reported"
        );
        Assert.That(
            !Harmony.HasAnyPatches(MagicRevampEitrPatch.Group.Owner),
            "missing MagicRevamp hook leaves no dependent patch"
        );
    }

    [Test]
    [ClientOnly]
    public void RepatchingRetainsFixAndLossDisables()
    {
        if (!clientModsReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        Setup();
        Install();
        ItemDrop.ItemData staff = Item("$ammo_spells", 17, 0);
        ItemDrop.ItemData scroll = Item("$ammo_spells", 73, 0);
        localWeapon = remoteWeapon = staff;
        localInventory.GetAllItems().Add(scroll);
        Equip(local, scroll);
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);
        new Harmony(OtherOwner).Patch(target, postfix: Hook(nameof(AdjustCost)));
        adjustment = 5;
        Cost(staff.m_shared.m_attack, local, staff, 78, "another mod triggers a rebuild");
        adjustment = 0;
        new Harmony(Mods.MagicRevamp).Unpatch(target, HarmonyPatchType.Transpiler, Mods.MagicRevamp);
        Cost(staff.m_shared.m_attack, local, staff, 17, "MagicRevamp transpiler removed");
        Assert.That(
            errors.Count(m => m.StartsWith("MagicRevamp.Eitr: NO LONGER APPLIED")) == 1,
            "lost rewrite reported once"
        );
        Assert.That(Harmony.GetPatchInfo(target)!.Postfixes.Any(p => p.owner == OtherOwner), "foreign postfix remains");
    }

    [Test]
    [ClientOnly]
    public void QueryDependencyLossReturnsToMagicRevamp()
    {
        if (!clientModsReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        Setup();
        Install();
        ItemDrop.ItemData staff = Item("$ammo_spells", 17, 0);
        ItemDrop.ItemData scroll = Item("$ammo_spells", 73, 0);
        localWeapon = remoteWeapon = staff;
        localInventory.GetAllItems().Add(scroll);
        Equip(local, scroll);
        Cost(staff.m_shared.m_attack, local, staff, 73, "query group active");
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: errors.Add);
        MagicRevampInventoryPatch.Group.Reset();
        Cost(staff.m_shared.m_attack, local, staff, 17, "query group inactive");
        PrepareInventory();
        Cost(staff.m_shared.m_attack, local, staff, 17, "lost eitr group stays inactive");
        Assert.That(
            errors.Count(m => m.StartsWith("MagicRevamp.Eitr: NO LONGER APPLIED")) == 1,
            "dependency loss reported once"
        );
    }

    [TestCase("changed")]
    [TestCase("duplicate")]
    [TestCase("label")]
    [TestCase("block")]
    [ClientOnly]
    public void RejectsRewriteVariant(string variant)
    {
        if (!clientModsReady)
            Assert.Ignore("MagicRevamp.dll or Backpacks.dll is not installed in PROFILE_PATH.");

        Setup();
        Install();

        var input = (
            (IEnumerable<CodeInstruction>)
                magicRevampTranspiler.Invoke(null, [PatchProcessor.GetOriginalInstructions(target)])!
        )
            .Select(i => new CodeInstruction(i))
            .ToList();

        int site = input.FindIndex(i => i.Calls(magicRevampHelper));
        Assert.That(site >= 3, "MagicRevamp site exists");

        if (variant == "changed")
            input[site - 1].opcode = OpCodes.Nop;

        if (variant == "duplicate")
            input.Insert(site, new CodeInstruction(OpCodes.Call, magicRevampHelper));

        if (variant == "label")
            input[site]
                .labels.Add(new DynamicMethod("label", typeof(void), Type.EmptyTypes).GetILGenerator().DefineLabel());

        if (variant == "block")
            input[site].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));

        var before = input.Select(i => new CodeInstruction(i)).ToList();
        var output = MagicRevampEitrPatch.Rewrite(input, target).ToList();
        Assert.That(Same(before, input) && Same(before, output), "input and returned instructions retained");
    }

    [Test]
    [ServerOnly]
    public void DedicatedRoleRemainsInactive()
    {
        var infos = new List<string>();
        using var _ = LogScope.Capture(info: infos.Add);
        MagicRevampEitrPatch.Prepare(magicPath == null ? null : Assembly.LoadFrom(magicPath));
        MagicRevampEitrPatch.Verify();
        Assert.That(
            infos.Exists(m =>
                m.Contains(magicPath == null ? "MagicRevamp absent; inactive." : "inactive on dedicated server")
            ),
            "server inactivity reported"
        );
        Assert.That(!Harmony.HasAnyPatches(MagicRevampEitrPatch.Group.Owner), "server has no eitr hook");
    }

    private static void Setup()
    {
        Type inventory = magic!.GetType("MagicRevamp.Patches.InventoryPatch", true)!;
        Type cycle = magic.GetType("MagicRevamp.Functions.CycleSpells", true)!;
        var fixture = new Harmony(FixtureOwner);
        fixture.Patch(AccessTools.Method(typeof(Character), "GetSkillFactor"), prefix: Hook(nameof(Skill)));
        fixture.Patch(AccessTools.Method(typeof(Player), "GetSkillFactor"), prefix: Hook(nameof(Skill)));
        fixture.Patch(AccessTools.Method(typeof(Humanoid), "GetCurrentWeapon"), prefix: Hook(nameof(CurrentWeapon)));
        fixture.Patch(AccessTools.Method(cycle, "SpellBookContainer"), prefix: Hook(nameof(SpellBook)));
        var magicRevampHarmony = new Harmony(Mods.MagicRevamp);
        magicRevampHarmony.Patch(target, transpiler: new HarmonyMethod(magicRevampTranspiler));
        magicRevampHarmony.Patch(
            AccessTools.Method(typeof(Inventory), "ContainsItem"),
            postfix: new HarmonyMethod(AccessTools.Method(inventory, "ContainsItem_Postfix"))
        );
        magicRevampHarmony.Patch(
            AccessTools.Method(typeof(Inventory), "GetAmmoItem"),
            postfix: new HarmonyMethod(AccessTools.Method(inventory, "GetAmmoItem_Postfix"))
        );
        magicRevampHarmony.Patch(
            AccessTools.Method(typeof(Inventory), "RemoveItem", [typeof(ItemDrop.ItemData), typeof(int)]),
            postfix: new HarmonyMethod(AccessTools.Method(inventory, "RemoveItem_Postfix"))
        );
        local = CreatePlayer();
        remote = CreatePlayer();
        Player.m_localPlayer = local;
        localInventory = new Inventory(true);
        remoteInventory = new Inventory(true);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(local, localInventory);
        AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(remote, remoteInventory);
    }

    private static void PrepareInventory()
    {
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(MagicRevampInventoryPatch.Group.Enabled, "inventory group applied");
    }

    private static void Install()
    {
        PrepareInventory();
        MagicRevampEitrPatch.Prepare(magic);
        MagicRevampEitrPatch.Verify();
        Assert.That(
            Harmony.GetPatchInfo(target)!.Transpilers.Count(p => p.owner == MagicRevampEitrPatch.Group.Owner) == 1,
            "eitr group applied"
        );
    }

    private static Player CreatePlayer()
    {
        Player player = Fake<Player>();
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt32(pointer, pointers.Count);
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(player, pointer);
        return player;
    }

    private static ItemDrop.ItemData Item(string ammoType, float cost, int x)
    {
        Attack attack = Fake<Attack>();
        attack.m_attackEitr = cost;
        ItemDrop.ItemData.SharedData data = Fake<ItemDrop.ItemData.SharedData>();
        data.m_attack = attack;
        data.m_ammoType = ammoType;
        data.m_itemType = ItemDrop.ItemData.ItemType.Ammo;
        ItemDrop.ItemData item = Fake<ItemDrop.ItemData>();
        item.m_shared = data;
        item.m_gridPos = new Vector2i(x, 0);
        return item;
    }

    private static void Equip(Humanoid player, ItemDrop.ItemData? item) =>
        AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(player, item);

    private static bool Skill(ref float __result)
    {
        __result = skill;
        return false;
    }

    private static bool SpellBook(Player player, ref Inventory? __result)
    {
        __result = ReferenceEquals(player, local) ? book : null;
        return false;
    }

    private static bool CurrentWeapon(Humanoid __instance, ref ItemDrop.ItemData __result)
    {
        __result = ReferenceEquals(__instance, remote) ? remoteWeapon : localWeapon;
        return false;
    }

    private static void AdjustCost(ref float __result)
    {
        __result += adjustment;
    }

    private static T Fake<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampEitrTests), name));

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

    private static string? Find(string profile, string file) =>
        Directory
            .GetFiles(Path.Combine(profile, "BepInEx", "plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

    private static void Cost(
        Attack attack,
        Character character,
        ItemDrop.ItemData weapon,
        float expected,
        string name
    ) => Assert.That(Math.Abs(attack.GetAttackEitr(character, weapon) - expected) < 0.0001f, name);

    private static void Cleanup()
    {
        new Harmony(OtherOwner).UnpatchSelf();
        MagicRevampEitrPatch.Group.Reset();
        MagicRevampInventoryPatch.Group.Reset();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
        new Harmony(FixtureOwner).UnpatchSelf();
        Player.m_localPlayer = null;

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
        book = null;
        skill = adjustment = 0;
    }
}
