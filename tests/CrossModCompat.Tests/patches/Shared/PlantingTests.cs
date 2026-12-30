using System;
using System.Collections;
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
using Object = UnityEngine.Object;

[TestFixture]
public sealed class PlantingTests
{
    private const string Fixture = "CrossModCompat.Tests.Planting";
    private const string CostOwner = "CrossModCompat.PlantEasily.GridCost";
    private const string DustOwner = "CrossModCompat.PlantEverything.Dust";
    private static readonly Dictionary<Object, string> names = [];
    private static readonly NativeFakes native = new();
    private static readonly List<(int Index, int[] Amounts)> cells = [];
    private static readonly List<Piece> added = [];
    private static readonly Assembly self = typeof(PlantingTests).Assembly;
    private static readonly List<string> info = [];
    private static readonly List<string> errors = [];
    private static int throwAt = -1;
    private Assembly? easily;
    private Type grid = null!;
    private Type state = null!;
    private MethodInfo update = null!;
    private Assembly? everything;
    private Assembly? cultivatorDust;
    private Assembly? buildDust;
    private Type entry = null!;
    private IList refs = null!;
    private MethodInfo init = null!;

    private static bool Skip() => false;

    private static bool Name(Object __instance, ref string __result)
    {
        __result = names.TryGetValue(__instance, out string? value) ? value : "fixture";
        return false;
    }

    private static bool Ghost(Piece __1, int __4)
    {
        cells.Add((__4, __1.m_resources.Select(r => r.m_amount).ToArray()));

        if (__4 == throwAt)
            throw new InvalidOperationException("test ghost failure");

        return false;
    }

    // PlantEasily's own InitializeGhosts without the ghosts
    private static bool MarkHealthy(IList ___GhostPlacementStatus)
    {
        object healthy = Enum.ToObject(___GhostPlacementStatus.GetType().GetGenericArguments()[0], 0);

        for (int i = 0; i < 4; i++)
            ___GhostPlacementStatus.Add(healthy);

        return false;
    }

    // Fake PlantEverything InitPieces without needing a live ObjectDB
    private static bool Init()
    {
        foreach (Piece piece in added)
            piece.m_placeEffect.m_effectPrefabs = Effects();

        return false;
    }

    private static T Fake<T>(string name)
        where T : Object
    {
        T value = native.Fake<T>();
        names.Add(value, name);
        return value;
    }

    private static EffectList.EffectData[] Effects() =>
        [
            new EffectList.EffectData { m_prefab = Fake<GameObject>("vfx_Place_wood_pole") },
            new EffectList.EffectData { m_prefab = Fake<GameObject>("sfx_build_cultivator") },
        ];

    private static Piece Placed(string name)
    {
        Piece piece = Fake<Piece>(name);
        piece.m_placeEffect = new EffectList { m_effectPrefabs = Effects() };
        return piece;
    }

    private static string[] EffectNames(Piece piece) =>
        piece.m_placeEffect.m_effectPrefabs.Select(effect => names[effect.m_prefab]).ToArray();

    private static HarmonyMethod Hook(string name) =>
        new HarmonyMethod(AccessTools.Method(typeof(PlantingTests), name)) { priority = Priority.Last };

    private static bool Ours(string owner) =>
        Harmony.GetAllPatchedMethods().Any(method => Harmony.GetPatchInfo(method)!.Owners.Contains(owner));

    private static void Install(Func<string, Assembly?> resolve) =>
        CompatibilityInstaller.Install(resolve, info.Add, info.Add, errors.Add);

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        if (Program.IsServer)
            return;

        LoadEasily();
        LoadDust();
    }

    private void LoadEasily()
    {
        easily = Program.Load("Advize_PlantEasily.dll");
        if (easily == null)
            return;

        grid = easily.GetType("Advize_PlantEasily.GhostGrid", true)!;
        state = easily.GetType("Advize_PlantEasily.PlacementState", true)!;
        update = AccessTools.Method(grid, "Update");

        var file = new ConfigFile(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox/planteasily-never-written.cfg"),
            false
        )
        {
            SaveOnConfigSet = false,
        };

        Type settings = easily.GetType("Advize_PlantEasily.ModConfig", true)!;
        object config = FormatterServices.GetUninitializedObject(settings);
        AccessTools.Field(settings, "rows").SetValue(config, file.Bind("Grid", "Rows", 1));
        AccessTools.Field(settings, "columns").SetValue(config, file.Bind("Grid", "Columns", 501));
        AccessTools.Field(settings, "maxConcurrentPlacements").SetValue(config, file.Bind("Grid", "Maximum", 1000));
        AccessTools.Field(settings, "ghostUpdateBatchSize").SetValue(config, file.Bind("Grid", "Batch", 10000));
        AccessTools.Field(settings, "showGridDirections").SetValue(config, file.Bind("Grid", "Directions", false));
        AccessTools.Field(easily.GetType("Advize_PlantEasily.ModContext", true), "config").SetValue(null, config);
    }

    private void LoadDust()
    {
        everything = Program.Load("Advize_PlantEverything.dll");
        cultivatorDust = Program.Load("NoCultivatorDust.dll");
        buildDust = Program.Load("NoBuildDust.dll");

        if (everything == null)
            return;

        entry = everything.GetType("Advize_PlantEverything.PieceDB", true)!;
        refs = (IList)
            AccessTools
                .Field(everything.GetType("Advize_PlantEverything.StaticMembers", true), "pieceRefs")
                .GetValue(null);
        init = AccessTools.Method(everything.GetType("Advize_PlantEverything.PluginInitUtils", true), "InitPieces");
    }

    [SetUp]
    public void SetUp()
    {
        info.Clear();
        errors.Clear();
        cells.Clear();
        added.Clear();
        throwAt = -1;
    }

    [TearDown]
    public void TearDown()
    {
        new Harmony(Fixture).UnpatchSelf();
        GridCostPatch.Group.Reset();
        PlacementDustPatch.Group.Reset();

        native.Dispose();
        names.Clear();
    }

    [Test]
    [ServerOnly]
    public void ServerKeepsPlantingInactive()
    {
        GridCostPatch.Prepare(self);
        PlacementDustPatch.Prepare(self, self, self);
        Assert.That(!Ours(CostOwner) && !Ours(DustOwner), "dedicated role leaves planting untouched");
    }

    private void Applied()
    {
        if (easily == null)
            Assert.Ignore("Advize_PlantEasily.dll is not installed in PROFILE_PATH.");

        Install(guid => guid == "advize.PlantEasily" ? easily : null);
        GridCostPatch.Verify();
        Assert.That(
            errors.Count == 0 && info.Exists(line => line.StartsWith("PlantEasily.GridCost: APPLIED")),
            "audited grid group installs: " + string.Join(Environment.NewLine, errors)
        );
    }

    private Piece.Requirement[] Grid(params int[] amounts)
    {
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.Method(grid, "UpdateVisibility"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(grid, "UpdateGridVersion"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(grid, "UpdateGhost"), prefix: Hook(nameof(Ghost)));
        Piece piece = Fake<Piece>("Ashwood_Sapling");
        piece.m_resources = amounts.Select(amount => new Piece.Requirement { m_amount = amount }).ToArray();
        AccessTools.Field(state, "PlacementGhost").SetValue(null, Fake<GameObject>("ghost"));
        AccessTools.Field(state, "Piece").SetValue(null, piece);
        AccessTools.Field(grid, "_ghostUpdateIndex").SetValue(null, 0);
        return piece.m_resources;
    }

    [Test]
    [ClientOnly]
    public void GridScalesAndRestoresEveryIngredient()
    {
        Applied();
        Piece.Requirement[] recipe = Grid(2, 3, 0);
        for (int cycle = 0; cycle < 2; cycle++)
        {
            cells.Clear();
            AccessTools.Field(grid, "_ghostUpdateIndex").SetValue(null, 0);
            update.Invoke(null, [null]);
            Assert.That(cells.Count == 502, "every cell evaluated");
            Assert.That(
                cells.All(cell => cell.Amounts.SequenceEqual([2 * (cell.Index + 1), 3 * (cell.Index + 1), 0])),
                "per-cell cost"
            );
            Assert.That(
                cells.Single(cell => cell.Index == 500).Amounts.SequenceEqual([1002, 1503, 0]),
                "last cell cost"
            );
            Assert.That(recipe.Select(r => r.m_amount).SequenceEqual(new[] { 2, 3, 0 }), "recipe restored");
        }
    }

    [Test]
    [ClientOnly]
    public void GridPreservesSingleIngredientCosts()
    {
        Applied();
        Piece.Requirement[] recipe = Grid(2);
        update.Invoke(null, [null]);
        Assert.That(
            cells.Count == 502 && cells.All(cell => cell.Amounts[0] == 2 * (cell.Index + 1)),
            "single ingredient cost"
        );
        Assert.That(recipe[0].m_amount == 2, "single ingredient untouched");
    }

    [Test]
    [ClientOnly]
    public void GridRestoresIngredientsWhenGhostUpdateThrows()
    {
        Applied();
        Piece.Requirement[] recipe = Grid(2, 3);
        throwAt = 3;

        Assert.Throws<TargetInvocationException>(() => update.Invoke(null, [null]));

        Assert.That(cells.Last().Amounts.SequenceEqual([8, 12]), "failed cell cost");
        Assert.That(recipe[0].m_amount == 2 && recipe[1].m_amount == 3, "recipe restored after failure");
        throwAt = -1;
        cells.Clear();
        AccessTools.Field(grid, "_ghostUpdateIndex").SetValue(null, 0);
        update.Invoke(null, [null]);
        Assert.That(
            cells.All(cell => cell.Amounts.SequenceEqual([2 * (cell.Index + 1), 3 * (cell.Index + 1)])),
            "next frame cost"
        );
    }

    [Test]
    [ClientOnly]
    public void RebuiltGridWaitsForItsCheck()
    {
        Applied();
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.Method(grid, "GrowPoolIfNeeded"), prefix: Hook(nameof(Skip)));
        fixture.Patch(AccessTools.Method(grid, "InitializeGhosts"), prefix: Hook(nameof(MarkHealthy)));
        fixture.Patch(AccessTools.Method(grid, "DeactivateExcessGhosts"), prefix: Hook(nameof(Skip)));
        FieldInfo version = AccessTools.Field(grid, "_gridVersion");
        int before = (int)version.GetValue(null);

        AccessTools.Method(grid, "BuildGrid").Invoke(null, [null]);

        Assert.That((int)version.GetValue(null), Is.Not.EqualTo(before), "every cell gets checked again");
        var cells = (IEnumerable)AccessTools.Field(grid, "GhostPlacementStatus").GetValue(null);
        Assert.That(
            cells.Cast<object>().Select(cell => cell.ToString()),
            Is.EqualTo(new[] { "Healthy", "LackResources", "LackResources", "LackResources" }),
            "nothing gets planted in a cell before its check"
        );
    }

    [Test]
    [ClientOnly]
    public void UnsupportedPlantEasilyRejectsItsGroup()
    {
        Install(guid => guid == "advize.PlantEasily" ? self : null);
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("PlantEasily.GridCost: NOT APPLIED"),
            "unsupported grid build is visible"
        );
        Assert.That(!Ours(CostOwner), "rejected grid group leaves no hooks");
    }

    private void RequireDust()
    {
        if (everything == null || (cultivatorDust ?? buildDust) == null)
            Assert.Ignore("Advize_PlantEverything.dll or placement dust mod is not installed in PROFILE_PATH.");
    }

    private Piece[] Pieces()
    {
        var fixture = new Harmony(Fixture);
        fixture.Patch(AccessTools.PropertyGetter(typeof(Object), "name"), prefix: Hook(nameof(Name)));
        fixture.Patch(init, prefix: Hook(nameof(Init)));
        refs.Clear();

        foreach (string name in new[] { "RaspberryBush", "Pickable_Flint" })
        {
            object reference = FormatterServices.GetUninitializedObject(entry);
            Piece piece = Placed(name);
            added.Add(piece);
            AccessTools.Field(entry, "piece").SetValue(reference, piece);
            refs.Add(reference);
        }

        return added.ToArray();
    }

    private Assembly? Resolve(string guid, bool dust)
    {
        if (guid == "advize.PlantEverything")
            return everything;

        if (!dust)
            return null;

        if (guid == "Azumatt.NoCultivatorDust")
            return cultivatorDust;

        if (guid == "Azumatt.NoBuildDust")
            return buildDust;

        return null;
    }

    [Test]
    [ClientOnly]
    public void DustStaysRemovedAcrossInit()
    {
        RequireDust();

        try
        {
            Piece[] pieces = Pieces();
            Piece other = Placed("piece_workbench");
            Install(guid => Resolve(guid, true));
            PlacementDustPatch.Verify();
            Assert.That(
                errors.Count == 0 && info.Exists(line => line.StartsWith("PlantEverything.Dust: APPLIED")),
                "audited dust group installs: " + string.Join(Environment.NewLine, errors)
            );

            for (int join = 0; join < 3; join++)
            {
                init.Invoke(null, null);
                Assert.That(
                    pieces.All(piece => EffectNames(piece).SequenceEqual(["sfx_build_cultivator"])),
                    "dust removed, sound kept"
                );
                Assert.That(
                    EffectNames(other).SequenceEqual(["vfx_Place_wood_pole", "sfx_build_cultivator"]),
                    "unrelated piece untouched"
                );
            }

            Assert.That(errors.Count == 0, "no initialization errors");
        }
        finally
        {
            refs.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void DustGroupInactiveWithoutPlacementMod()
    {
        RequireDust();

        try
        {
            Piece[] pieces = Pieces();
            Install(guid => Resolve(guid, false));
            PlacementDustPatch.Verify();
            init.Invoke(null, null);
            Assert.That(
                errors.Count == 0
                    && !Ours(DustOwner)
                    && info.Contains("PlantEverything.Dust: no placement dust mod installed; inactive."),
                "inactive"
            );
            Assert.That(
                pieces.All(piece => EffectNames(piece).SequenceEqual(["vfx_Place_wood_pole", "sfx_build_cultivator"])),
                "PlantEverything effects retained"
            );
        }
        finally
        {
            refs.Clear();
        }
    }

    [Test]
    [ClientOnly]
    public void UnsupportedDustModRejectsGroup()
    {
        RequireDust();
        Install(guid => guid == "Azumatt.NoBuildDust" ? self : Resolve(guid, true));
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("PlantEverything.Dust: NOT APPLIED"),
            "unsupported dust build is visible"
        );
        Assert.That(!Ours(DustOwner), "rejected dust group leaves no hooks");
    }

    [Test]
    [ClientOnly]
    public void UnsupportedPlantEverythingRejectsGroup()
    {
        Install(guid => guid is "advize.PlantEverything" or "Azumatt.NoCultivatorDust" ? self : null);
        Assert.That(
            errors.Count == 1 && errors[0].StartsWith("PlantEverything.Dust: NOT APPLIED"),
            "unsupported PlantEverything build is visible"
        );
        Assert.That(!Ours(DustOwner), "rejected dust group leaves no hooks");
    }
}
