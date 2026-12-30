using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
public sealed class MagicRevampAmmoDisplayTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.AmmoDisplay";
    private const string Later = Fixture + ".Later";
    private static readonly List<string> Errors = [];
    private static readonly NativeFakes native = new();
    private static MethodInfo? currentAmmo;
    private static Inventory? book;
    private static ItemDrop.ItemData weapon = null!;
    private static int observed;
    private static int selectedCalls;
    private static int countCalls;
    private static int labelCalls;

    private readonly SavedStatics statics = new();
    private string? magicPath;
    private string? backpacksPath;
    private string? uiPath;
    private Assembly magic = null!;
    private Assembly backpacks = null!;
    private Assembly ui = null!;
    private bool modsReady;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        magicPath = Program.FindPlugin("MagicRevamp.dll");
        backpacksPath = Program.FindPlugin("Backpacks.dll");
        uiPath = Program.FindPlugin("MyLittleUI.dll");

        if (magicPath == null || backpacksPath == null || uiPath == null)
            return;

        magic = Assembly.LoadFrom(magicPath);
        backpacks = Assembly.LoadFrom(backpacksPath);
        ui = Assembly.LoadFrom(uiPath);
        modsReady = true;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => statics.Dispose();

    [SetUp]
    public void SetUp() => CleanState();

    [TearDown]
    public void TearDown() => CleanState();

    [Test]
    public void InactiveWithoutMods()
    {
        MagicRevampAmmoDisplayPatch.Prepare(null, null, null);
        MagicRevampAmmoDisplayPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner),
            "absent dependencies installed a patch"
        );
    }

    [Test]
    [ClientOnly]
    public void InactiveWhenDependencyAbsent()
    {
        RequireMods();

        foreach (int missing in new[] { 0, 1, 2 })
        {
            MagicRevampAmmoDisplayPatch.Prepare(
                missing == 0 ? null : magic,
                missing == 1 ? null : backpacks,
                missing == 2 ? null : ui
            );
            MagicRevampAmmoDisplayPatch.Verify();
            Assert.That(
                !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner),
                "missing dependency installed a patch"
            );
        }
    }

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedBuilds()
    {
        RequireMods();

        foreach (int wrong in new[] { 0, 1, 2 })
        {
            Assert.Throws<NotSupportedException>(() =>
                MagicRevampAmmoDisplayPatch.Prepare(
                    wrong == 0 ? typeof(Plugin).Assembly : magic,
                    wrong == 1 ? typeof(Plugin).Assembly : backpacks,
                    wrong == 2 ? typeof(Plugin).Assembly : ui
                )
            );

            Assert.That(!Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner), "unsupported build accepted");
        }
    }

    [Test]
    [ClientOnly]
    public void RequiresVerifiedInventoryHooks()
    {
        RequireMods();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(this);
        cases.RequiresVerifiedInventoryHooks();
    }

    [Test]
    [ClientOnly]
    public void RejectsAmbiguousOrUnsafeCountSites()
    {
        RequireMods();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(this);
        InitializeUi();
        cases.RejectsAmbiguousOrUnsafeCountSites();
    }

    [Test]
    [ClientOnly]
    public void FollowsSelectedInventory() =>
        RunWithActors(installed: false, (cases, actors) => cases.FollowsSelectedInventory(actors));

    [Test]
    [ClientOnly]
    public void ComposesWhenLabelOptimizationInstallsLater() =>
        RunWithActors(installed: false, (cases, actors) => cases.ComposesWhenLabelOptimizationInstallsLater(actors));

    [Test]
    [ClientOnly]
    public void DisablesWhenInventoryDependencyLost() =>
        RunWithActors(installed: true, (cases, actors) => cases.DisablesWhenInventoryDependencyLost(actors));

    [Test]
    [ClientOnly]
    public void RejectsLaterChangedIl() =>
        RunWithActors(installed: true, (cases, actors) => cases.RejectsLaterChangedIl(actors));

    [Test]
    [ServerOnly]
    public void InactiveOnDedicatedServer()
    {
        if (magicPath == null || backpacksPath == null || uiPath == null)
            Assert.Ignore("MagicRevamp.dll, Backpacks.dll, or MyLittleUI.dll is not installed in PROFILE_PATH.");

        MagicRevampAmmoDisplayPatch.Group.Reset();
        MagicRevampAmmoDisplayPatch.Prepare(
            Assembly.LoadFrom(magicPath!),
            Assembly.LoadFrom(backpacksPath!),
            Assembly.LoadFrom(uiPath!)
        );
        MagicRevampAmmoDisplayPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner),
            "server installed a client display patch"
        );
    }

    private void RequireMods()
    {
        if (!modsReady)
            Assert.Ignore("MagicRevamp.dll, Backpacks.dll, or MyLittleUI.dll is not installed in PROFILE_PATH.");
    }

    private void RunWithActors(bool installed, Action<AmmoCases, AmmoActors> body)
    {
        RequireMods();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(this);
        MagicRevampInventoryPatch.Prepare(magic, backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(MagicRevampInventoryPatch.Group.Enabled, "inventory fixture did not verify");
        InitializeUi();
        int previousWorld = Game.m_worldLevel;

        try
        {
            var actors = new AmmoActors(cases.cellType);

            if (installed)
            {
                ItemDrop.ItemData playerSpell = Item("$bmr_scroll_test", 5, "$ammo_spells");
                playerSpell.m_worldLevel = 2;
                actors.inventory.GetAllItems().Add(playerSpell);
            }

            // Grab the computed count right after stloc.2 and bail before all the UI drawing stuff
            cases.environment.Patch(
                cases.target,
                transpiler: new HarmonyMethod(
                    AccessTools.Method(typeof(MagicRevampAmmoDisplayTests), nameof(ObserveCount))
                )
                {
                    priority = Priority.Last,
                    after = [AmmoCountPatch.Group.Owner, MagicRevampAmmoDisplayPatch.Group.Owner],
                }
            );

            if (installed)
                InstallDisplayPatches();

            body(cases, actors);
        }
        finally
        {
            Game.m_worldLevel = previousWorld;
            Player.m_localPlayer = null;
            native.Dispose();
        }
    }

    private void InstallDisplayPatches()
    {
        Errors.Clear();
        AmmoCountPatch.Prepare(ui);
        AmmoCountPatch.Verify();
        MagicRevampAmmoDisplayPatch.Prepare(magic, backpacks, ui);
        MagicRevampAmmoDisplayPatch.Verify();
        Assert.That(Errors.Count == 0, string.Join(" | ", Errors));
    }

    private void InitializeUi()
    {
        statics.Replace(typeof(ConditionalConfigSync.ConditionalConfigSync), "runtimeInitialized", true);
        NativeStubs.ProfilerMarkers();
        NativeStubs.Layers();
    }

    private static void CleanState()
    {
        Reset();
        Player.m_localPlayer = null;
        book = null;
        Errors.Clear();
    }

    private sealed class AmmoCases
    {
        internal readonly MagicRevampAmmoDisplayTests outer;
        internal readonly Type cellType;
        internal readonly MethodInfo target;
        internal readonly Harmony environment;

        internal AmmoCases(MagicRevampAmmoDisplayTests outer)
        {
            this.outer = outer;
            cellType = outer.ui.GetType("MyLittleUI.AmmoCountIcon+ElementExtraData", true)!;
            target = AccessTools.Method(cellType, "UpdateState");
            currentAmmo = AccessTools.Method(cellType, "GetCurrentAmmo");
            Type cycle = outer.magic.GetType("MagicRevamp.Functions.CycleSpells", true)!;
            Type magicRevampPatch = outer.magic.GetType("MagicRevamp.Patches.InventoryPatch", true)!;
            environment = new Harmony(Fixture);
            var magicRevamp = new Harmony(Mods.MagicRevamp);
            environment.Patch(AccessTools.Method(cycle, "SpellBookContainer"), prefix: Hook(nameof(Book)));
            environment.Patch(AccessTools.Method(typeof(Humanoid), "GetCurrentWeapon"), prefix: Hook(nameof(Weapon)));
            environment.Patch(AccessTools.Method(typeof(ZLog), "Log", [typeof(object)]), prefix: Hook(nameof(Skip)));
            magicRevamp.Patch(
                AccessTools.Method(typeof(Inventory), "ContainsItem"),
                postfix: new HarmonyMethod(AccessTools.Method(magicRevampPatch, "ContainsItem_Postfix"))
            );
            magicRevamp.Patch(
                AccessTools.Method(typeof(Inventory), "GetAmmoItem"),
                postfix: new HarmonyMethod(AccessTools.Method(magicRevampPatch, "GetAmmoItem_Postfix"))
            );
            magicRevamp.Patch(
                AccessTools.Method(typeof(Inventory), "RemoveItem", [typeof(ItemDrop.ItemData), typeof(int)]),
                postfix: new HarmonyMethod(AccessTools.Method(magicRevampPatch, "RemoveItem_Postfix"))
            );
        }

        internal void RequiresVerifiedInventoryHooks()
        {
            MagicRevampAmmoDisplayPatch.Prepare(outer.magic, outer.backpacks, outer.ui);
            MagicRevampAmmoDisplayPatch.Verify();
            Assert.That(
                !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner)
                    && Errors.Exists(e => e.Contains("NOT APPLIED")),
                "unverified inventory dependency was accepted"
            );
        }

        internal void RejectsAmbiguousOrUnsafeCountSites()
        {
            MagicRevampAmmoDisplayPatch.Prepare(outer.magic, outer.backpacks, outer.ui);
            MethodInfo count = AccessTools.Method(typeof(Inventory), "CountItems");
            for (int variant = 0; variant < 3; variant++)
            {
                List<CodeInstruction> source = PatchProcessor.GetOriginalInstructions(target);
                int call = source.FindIndex(i => i.Calls(count));
                Assert.That(call >= 0, "MagicRevamp count missing");

                if (variant == 0)
                    source[call].labels.Add(default);
                else if (variant == 1)
                    source.Insert(call, new CodeInstruction(source[call]));
                else
                    source[call - 1] = new CodeInstruction(OpCodes.Nop);

                var result = MagicRevampAmmoDisplayPatch.Rewrite(source, target).ToList();
                Assert.That(
                    source.Count == result.Count
                        && source
                            .Zip(
                                result,
                                (a, b) =>
                                    a.opcode == b.opcode
                                    && Equals(a.operand, b.operand)
                                    && a.labels.SequenceEqual(b.labels)
                                    && a.blocks.SequenceEqual(b.blocks)
                            )
                            .All(v => v),
                    "unsafe or ambiguous input was modified for variant " + variant
                );
            }
        }

        internal void FollowsSelectedInventory(AmmoActors actors)
        {
            Update(actors.cell, actors.player);
            Assert.That(observed == 0, "book-only spell reproduces the original count");
            Errors.Clear();
            AmmoCountPatch.Prepare(outer.ui);
            AmmoCountPatch.Verify();
            MagicRevampAmmoDisplayPatch.Prepare(outer.magic, outer.backpacks, outer.ui);
            MagicRevampAmmoDisplayPatch.Verify();
            Assert.That(Errors.Count == 0, string.Join(" | ", Errors));
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 10 && selectedCalls == 1 && countCalls == 1 && labelCalls == 1,
                "book count did not preserve world-level filter or compose with the label rewrite"
            );
            ItemDrop.ItemData playerSpell = Item("$bmr_scroll_test", 5, "$ammo_spells");
            playerSpell.m_worldLevel = 2;
            actors.inventory.GetAllItems().Add(playerSpell);
            Update(actors.cell, actors.player);
            Assert.That(observed == 10, "book and player counts were combined");
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(actors.player, playerSpell);
            Update(actors.cell, actors.player);
            Assert.That(observed == 5, "player-owned spell used the book count");
            book = null;
            Update(actors.cell, actors.player);
            Assert.That(observed == 5, "missing book changed the player count");
            book = new Inventory("book", null, 6, 1);
            book.GetAllItems().AddRange([actors.spell, actors.another, actors.oldWorld]);
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(actors.player, null);
            Update(actors.cell, actors.player);
            Assert.That(observed == 10, "automatic spell selection did not use the book count");
            Player remote = native.Fake<Player>();
            var remoteInventory = new Inventory("remote", null, 8, 1);
            ItemDrop.ItemData remoteSpell = Item("$bmr_scroll_test", 4, "$ammo_spells");
            remoteSpell.m_worldLevel = 2;
            remoteInventory.GetAllItems().Add(remoteSpell);
            AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(remote, remoteInventory);
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(remote, remoteSpell);
            Update(actors.cell, remote);
            Assert.That(observed == 4, "remote player borrowed the local spellbook count");
            ItemDrop.ItemData arrow = Item("arrow", 11, "$ammo_arrows");
            arrow.m_worldLevel = 2;
            actors.inventory.GetAllItems().Add(arrow);
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(actors.player, arrow);
            AccessTools
                .Field(cellType, "m_item")
                .SetValue(actors.cell, Item("bow", 1, "$ammo_arrows", ItemDrop.ItemData.ItemType.Bow));
            Update(actors.cell, actors.player);
            Assert.That(observed == 11, "ordinary arrow count changed");
        }

        internal void ComposesWhenLabelOptimizationInstallsLater(AmmoActors actors)
        {
            MagicRevampAmmoDisplayPatch.Prepare(outer.magic, outer.backpacks, outer.ui);
            MagicRevampAmmoDisplayPatch.Verify();
            AmmoCountPatch.Prepare(outer.ui);
            AmmoCountPatch.Verify();
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 10 && selectedCalls == 1 && countCalls == 1 && labelCalls == 1,
                "opposite installation order changed the count or label rewrite"
            );
            var later = new Harmony(Later);
            later.Patch(target, prefix: Hook(nameof(Noop)));
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 10 && selectedCalls == 1 && countCalls == 1 && labelCalls == 1,
                "later patch lost a rewrite"
            );
            later.UnpatchSelf();
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 10 && selectedCalls == 1 && countCalls == 1 && labelCalls == 1,
                "later unpatch lost a rewrite"
            );
        }

        internal void DisablesWhenInventoryDependencyLost(AmmoActors actors)
        {
            Errors.Clear();
            MagicRevampInventoryPatch.Group.Reset();
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 5 && selectedCalls == 1 && Errors.Count(e => e.Contains("NO LONGER APPLIED")) == 1,
                "lost inventory dependency did not retain the original player count"
            );
            MagicRevampInventoryPatch.Prepare(outer.magic, outer.backpacks);
            MagicRevampInventoryPatch.Verify();
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 5 && Errors.Count(e => e.Contains("NO LONGER APPLIED")) == 1,
                "display silently reactivated after the dependency returned"
            );
            MagicRevampAmmoDisplayPatch.Group.Reset();
            MagicRevampAmmoDisplayPatch.Prepare(outer.magic, outer.backpacks, outer.ui);
            MagicRevampAmmoDisplayPatch.Verify();
            Update(actors.cell, actors.player);
            Assert.That(observed == 10, "display did not return after explicit reinstallation");
        }

        internal void RejectsLaterChangedIl(AmmoActors actors)
        {
            Errors.Clear();
            var later = new Harmony(Later);

            later.Patch(
                target,
                transpiler: new HarmonyMethod(
                    AccessTools.Method(typeof(MagicRevampAmmoDisplayTests), nameof(ChangeBranch))
                )
                {
                    priority = Priority.First,
                    before = [AmmoCountPatch.Group.Owner, MagicRevampAmmoDisplayPatch.Group.Owner],
                }
            );

            Update(actors.cell, actors.player);
            Assert.That(
                observed == 5 && selectedCalls == 0 && Errors.Count(e => e.Contains("NO LONGER APPLIED")) == 1,
                $"changed IL did not disable the repair and retain MyLittleUI's count: {observed}, {selectedCalls}, {string.Join(" | ", Errors)}"
            );
            later.UnpatchSelf();
            Update(actors.cell, actors.player);
            Assert.That(
                observed == 5 && selectedCalls == 0 && Errors.Count(e => e.Contains("NO LONGER APPLIED")) == 1,
                "lost rewrite silently reactivated"
            );
        }

        internal void Update(object cell, Player player) => target.Invoke(cell, [null, player]);
    }

    private sealed class AmmoActors
    {
        internal readonly Player player;
        internal readonly Inventory inventory;
        internal readonly object cell;
        internal readonly ItemDrop.ItemData spell;
        internal readonly ItemDrop.ItemData another;
        internal readonly ItemDrop.ItemData oldWorld;

        internal AmmoActors(Type cellType)
        {
            player = native.Fake<Player>();
            Player.m_localPlayer = player;
            inventory = new Inventory("player", null, 8, 1);
            book = new Inventory("book", null, 6, 1);
            AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(player, inventory);
            weapon = Item("staff", 1, "$ammo_spells", ItemDrop.ItemData.ItemType.OneHandedWeapon);
            cell = FormatterServices.GetUninitializedObject(cellType);
            AccessTools.Field(cellType, "m_item").SetValue(cell, weapon);
            spell = Item("$bmr_scroll_test", 7, "$ammo_spells");
            another = Item("$bmr_scroll_test", 3, "$ammo_spells");
            oldWorld = Item("$bmr_scroll_test", 9, "$ammo_spells");
            spell.m_worldLevel = another.m_worldLevel = 2;
            oldWorld.m_worldLevel = 1;
            spell.m_quality = 1;
            another.m_quality = 2;
            book.GetAllItems().AddRange([spell, another, oldWorld]);
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(player, spell);
            Game.m_worldLevel = 2;
        }
    }

    private static IEnumerable<CodeInstruction> ObserveCount(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.Select(i => new CodeInstruction(i)).ToList();

        MethodInfo selected = (
            (Func<Inventory, string, int, bool, Player, ItemDrop.ItemData, int>)
                MagicRevampAmmoDisplayPatch.SelectedCount
        ).Method;

        MethodInfo count = AccessTools.Method(typeof(Inventory), "CountItems");
        selectedCalls = code.Count(i => i.Calls(selected));
        countCalls = code.Count(i => i.Calls(count));
        labelCalls = code.Count(i => i.operand is MethodInfo method && method.DeclaringType == typeof(AmmoCountPatch));
        int call = code.FindIndex(i => i.Calls(currentAmmo!));
        int store = code.FindIndex(call, i => i.opcode == OpCodes.Stloc_2);
        if (call < 5 || store < call)
            throw new InvalidOperationException("MyLittleUI count fixture shape changed");

        List<CodeInstruction> slice = code.GetRange(call - 5, store - call + 6);
        slice.Add(new CodeInstruction(OpCodes.Ldloc_2));
        slice.Add(
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MagicRevampAmmoDisplayTests), nameof(Record)))
        );
        slice.Add(new CodeInstruction(OpCodes.Ret));
        return slice;
    }

    private static IEnumerable<CodeInstruction> ChangeBranch(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.Select(i => new CodeInstruction(i)).ToList();
        int call = code.FindIndex(i => i.Calls(currentAmmo!));
        if (call < 0 || code[call + 1].opcode != OpCodes.Stloc_1)
            throw new InvalidOperationException("branch fixture changed");

        code.Insert(call + 2, new CodeInstruction(OpCodes.Nop));
        return code;
    }

    private static void Record(int count) => observed = count;

    private static bool Book(ref Inventory? __result)
    {
        __result = book;
        return false;
    }

    private static bool Weapon(ref ItemDrop.ItemData __result)
    {
        __result = weapon;
        return false;
    }

    private static bool Skip() => false;

    private static void Noop() { }

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(MagicRevampAmmoDisplayTests), name));

    private static ItemDrop.ItemData Item(
        string name,
        int count,
        string ammo,
        ItemDrop.ItemData.ItemType type = ItemDrop.ItemData.ItemType.Ammo
    ) =>
        new ItemDrop.ItemData
        {
            m_stack = count,
            m_shared = new ItemDrop.ItemData.SharedData
            {
                m_name = name,
                m_ammoType = ammo,
                m_itemType = type,
            },
        };

    private static void ResetUi() => AmmoCountPatch.Group.Reset();

    private static void Reset()
    {
        new Harmony(Later).UnpatchSelf();
        new Harmony(Fixture).UnpatchSelf();
        MagicRevampAmmoDisplayPatch.Group.Reset();
        ResetUi();
        MagicRevampInventoryPatch.Group.Reset();
        new Harmony(Mods.MagicRevamp).UnpatchSelf();
    }
}
