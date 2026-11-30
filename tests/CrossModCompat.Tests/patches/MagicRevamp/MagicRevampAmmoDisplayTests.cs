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
public sealed class MagicRevampAmmoDisplayTests
{
    private const string Fixture = "CrossModCompat.Tests.MagicRevamp.AmmoDisplay";
    private const string Later = Fixture + ".Later";
    private static readonly List<string> Errors = [];
    private static MethodInfo? currentAmmo;
    private static Inventory? book;
    private static ItemDrop.ItemData weapon = null!;
    private static int observed;
    private static int selectedCalls;
    private static int countCalls;
    private static int labelCalls;
    private static IntPtr id;
    private static IntPtr remoteId;
    private static bool uiInitialized;

    private string? magicPath;
    private string? backpacksPath;
    private string? uiPath;
    private AmmoDisplayLab? lab;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        magicPath = Find(Program.Profile, "MagicRevamp.dll");
        backpacksPath = Find(Program.Profile, "Backpacks.dll");
        uiPath = Find(Program.Profile, "MyLittleUI.dll");

        if (magicPath != null && backpacksPath != null && uiPath != null)
            lab = new AmmoDisplayLab(magicPath, backpacksPath, uiPath);
    }

    [SetUp]
    public void SetUp() => CleanState();

    [TearDown]
    public void TearDown() => CleanState();

    [Test]
    [ClientOnly]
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
    public void InactiveWhenDependencyAbsent() => RequireLab().InactiveWhenDependencyAbsent();

    [Test]
    [ClientOnly]
    public void RejectsUnsupportedBuilds() => RequireLab().RejectsUnsupportedBuilds();

    [Test]
    [ClientOnly]
    public void RequiresVerifiedInventoryHooks()
    {
        AmmoDisplayLab active = RequireLab();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(active);
        cases.RequiresVerifiedInventoryHooks();
    }

    [Test]
    [ClientOnly]
    public void RejectsAmbiguousOrUnsafeCountSites()
    {
        AmmoDisplayLab active = RequireLab();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(active);
        MagicRevampInventoryPatch.Prepare(active.magic, active.backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(MagicRevampInventoryPatch.Group.Enabled, "inventory fixture did not verify");
        EnsureUiInitialized(cases);
        cases.RejectsAmbiguousOrUnsafeCountSites();
    }

    [Test]
    [ClientOnly]
    public void FollowsSelectedInventory() =>
        RunWithActors(
            installPatches: false,
            withPlayerSpell: false,
            (cases, actors) => cases.FollowsSelectedInventory(actors)
        );

    [Test]
    [ClientOnly]
    public void ComposesWhenLabelOptimizationInstallsLater() =>
        RunWithActors(
            installPatches: false,
            withPlayerSpell: false,
            (cases, actors) => cases.ComposesWhenLabelOptimizationInstallsLater(actors)
        );

    [Test]
    [ClientOnly]
    public void DisablesWhenInventoryDependencyLost() =>
        RunWithActors(
            installPatches: true,
            withPlayerSpell: true,
            (cases, actors) => cases.DisablesWhenInventoryDependencyLost(actors)
        );

    [Test]
    [ClientOnly]
    public void RejectsLaterChangedIl() =>
        RunWithActors(
            installPatches: true,
            withPlayerSpell: true,
            (cases, actors) => cases.RejectsLaterChangedIl(actors)
        );

    [Test]
    [ServerOnly]
    public void InactiveWithoutModsOnDedicatedServer()
    {
        MagicRevampAmmoDisplayPatch.Group.Reset();
        MagicRevampAmmoDisplayPatch.Prepare(null, null, null);
        MagicRevampAmmoDisplayPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner),
            "absent dependencies installed a server patch"
        );
    }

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

    private AmmoDisplayLab RequireLab()
    {
        if (lab == null)
            Assert.Ignore("MagicRevamp.dll, Backpacks.dll, or MyLittleUI.dll is not installed in PROFILE_PATH.");

        return lab!;
    }

    private void RunWithActors(bool installPatches, bool withPlayerSpell, Action<AmmoCases, AmmoActors> body)
    {
        AmmoDisplayLab active = RequireLab();
        using var _ = LogScope.Capture(error: Errors.Add);
        var cases = new AmmoCases(active);
        MagicRevampInventoryPatch.Prepare(active.magic, active.backpacks);
        MagicRevampInventoryPatch.Verify();
        Assert.That(MagicRevampInventoryPatch.Group.Enabled, "inventory fixture did not verify");
        EnsureUiInitialized(cases);
        id = Marshal.AllocHGlobal(sizeof(long));
        remoteId = Marshal.AllocHGlobal(sizeof(long));
        int previousWorld = Game.m_worldLevel;

        try
        {
            Marshal.WriteInt32(id, 1);
            Marshal.WriteInt32(remoteId, 2);
            var actors = new AmmoActors(cases.cellType);

            if (withPlayerSpell)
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

            if (installPatches)
                InstallDisplayPatches();

            body(cases, actors);
        }
        finally
        {
            Game.m_worldLevel = previousWorld;
            Player.m_localPlayer = null;
            Marshal.FreeHGlobal(id);
            Marshal.FreeHGlobal(remoteId);
        }
    }

    private void InstallDisplayPatches()
    {
        Errors.Clear();
        AmmoCountPatch.Prepare(lab!.ui);
        AmmoCountPatch.Verify();
        MagicRevampAmmoDisplayPatch.Prepare(lab.magic, lab.backpacks, lab.ui);
        MagicRevampAmmoDisplayPatch.Verify();
        Assert.That(Errors.Count == 0, string.Join(" | ", Errors));
    }

    private static void EnsureUiInitialized(AmmoCases cases)
    {
        if (uiInitialized)
            return;

        cases.InitializeUi(Program.Profile);
        uiInitialized = true;
    }

    private static void CleanState()
    {
        Reset();
        Player.m_localPlayer = null;
        book = null;
        Errors.Clear();
    }

    private sealed class AmmoDisplayLab
    {
        internal readonly Assembly magic;
        internal readonly Assembly backpacks;
        internal readonly Assembly ui;

        internal AmmoDisplayLab(string magicPath, string backpacksPath, string uiPath)
        {
            magic = Assembly.LoadFrom(magicPath);
            backpacks = Assembly.LoadFrom(backpacksPath);
            ui = Assembly.LoadFrom(uiPath);
        }

        internal void InactiveWhenDependencyAbsent()
        {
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

        internal void RejectsUnsupportedBuilds()
        {
            foreach (int wrong in new[] { 0, 1, 2 })
            {
                bool rejected = false;
                try
                {
                    MagicRevampAmmoDisplayPatch.Prepare(
                        wrong == 0 ? typeof(Plugin).Assembly : magic,
                        wrong == 1 ? typeof(Plugin).Assembly : backpacks,
                        wrong == 2 ? typeof(Plugin).Assembly : ui
                    );
                }
                catch (NotSupportedException)
                {
                    rejected = true;
                }

                Assert.That(
                    rejected && !Harmony.HasAnyPatches(MagicRevampAmmoDisplayPatch.Group.Owner),
                    "unsupported build accepted"
                );
            }
        }
    }

    private sealed class AmmoCases
    {
        internal readonly AmmoDisplayLab outer;
        internal readonly Type cellType;
        internal readonly MethodInfo target;
        internal readonly Harmony environment;

        internal AmmoCases(AmmoDisplayLab outer)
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
            Errors.Clear();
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

            MagicRevampAmmoDisplayPatch.Group.Reset();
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
            Player remote = Fake<Player>(remoteId);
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
            AccessTools.Field(cellType, "m_item").SetValue(actors.cell, weapon);
            AccessTools.Field(typeof(Humanoid), "m_ammoItem").SetValue(actors.player, actors.spell);
        }

        internal void ComposesWhenLabelOptimizationInstallsLater(AmmoActors actors)
        {
            ResetUi();
            MagicRevampAmmoDisplayPatch.Group.Reset();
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

        internal void InitializeUi(string profile)
        {
            AccessTools
                .Method(typeof(BepInEx.Paths), "SetExecutablePath")
                .Invoke(
                    null,
                    [
                        typeof(MagicRevampAmmoDisplayTests).Assembly.Location,
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/BepInEx"),
                        Program.Managed,
                        new[] { Path.Combine(profile, "BepInEx/core") },
                    ]
                );

            Type ccs =
                AppDomain
                    .CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("ConditionalConfigSync.ConditionalConfigSync"))
                    .FirstOrDefault(t => t != null)
                ?? Assembly
                    .LoadFrom(
                        Path.Combine(profile, "BepInEx/plugins/shudnal-ConditionalConfigSync/ConditionalConfigSync.dll")
                    )
                    .GetType("ConditionalConfigSync.ConditionalConfigSync", true)!;

            AccessTools.Field(ccs, "runtimeInitialized").SetValue(null, true);
            mono_add_internal_call(
                "Unity.Profiling.LowLevel.Unsafe.ProfilerUnsafeUtility::CreateMarker_Injected",
                Marshal.GetFunctionPointerForDelegate(markerStub)
            );
            mono_add_internal_call(
                "UnityEngine.LayerMask::NameToLayer_Injected",
                Marshal.GetFunctionPointerForDelegate(layerStub)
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
            player = Fake<Player>(id);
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

    private static string? Find(string profile, string name) =>
        Directory
            .EnumerateFiles(Path.Combine(profile, "BepInEx/plugins"), name, SearchOption.AllDirectories)
            .SingleOrDefault();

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

    private static T Fake<T>(IntPtr id)
        where T : UnityEngine.Object
    {
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(value, id);
        return value;
    }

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

    private static readonly NativeStub markerStub = Marker;
    private static readonly LayerStub layerStub = Layer;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NativeStub(IntPtr name, ushort category, int flags, int metadata);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LayerStub(IntPtr name);

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);

    private static IntPtr Marker(IntPtr name, ushort category, int flags, int metadata) => IntPtr.Zero;

    private static int Layer(IntPtr name) => 5;
}
