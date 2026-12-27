using System;
using System.Collections;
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
using Object = UnityEngine.Object;

[TestFixture]
public sealed class PlantingTests
{
    private const string Fixture = "CrossModCompat.Tests.Planting";
    private const string CostOwner = "CrossModCompat.PlantEasily.GridCost";
    private const string DustOwner = "CrossModCompat.PlantEverything.Dust";
    private static readonly Dictionary<Object, string> names = [];
    private static readonly List<IntPtr> pointers = [];
    private static readonly List<(int Index, int[] Amounts)> cells = [];
    private static readonly List<Piece> added = [];
    private static int identifier;
    private static int throwAt = -1;
    private PlantingLab lab = null!;
    private EasilyLab? easilyLab;
    private DustLab? dustLab;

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
        var value = (T)FormatterServices.GetUninitializedObject(typeof(T));
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, ++identifier);
        AccessTools.Field(typeof(Object), "m_CachedPtr").SetValue(value, pointer);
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

    private static Assembly? Load(string profile, string file)
    {
        string? path = Directory
            .GetFiles(Path.Combine(profile, "BepInEx/plugins"), file, SearchOption.AllDirectories)
            .SingleOrDefault();

        return path == null ? null : Assembly.LoadFrom(path);
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        lab = new PlantingLab();

        if (Program.IsServer)
            return;

        Assembly? easily = Load(Program.Profile, "Advize_PlantEasily.dll");
        if (easily != null)
            easilyLab = new EasilyLab(lab, easily);

        Assembly? everything = Load(Program.Profile, "Advize_PlantEverything.dll");
        Assembly? cultivatorDust = Load(Program.Profile, "NoCultivatorDust.dll");
        Assembly? buildDust = Load(Program.Profile, "NoBuildDust.dll");
        if (everything != null && (cultivatorDust ?? buildDust) != null)
            dustLab = new DustLab(lab, everything, cultivatorDust, buildDust);
    }

    [SetUp]
    public void SetUp()
    {
        lab.info.Clear();
        lab.errors.Clear();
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

        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
        names.Clear();
    }

    [Test]
    [ServerOnly]
    public void ServerKeepsPlantingInactive() => lab.ServerKeepsPlantingInactive();

    [Test]
    [ClientOnly]
    public void GridScalesAndRestoresEveryIngredient() => RequireEasily().GridScalesAndRestoresEveryIngredient();

    [Test]
    [ClientOnly]
    public void GridPreservesSingleIngredientCosts() => RequireEasily().GridPreservesSingleIngredientCosts();

    [Test]
    [ClientOnly]
    public void GridRestoresIngredientsWhenGhostUpdateThrows() =>
        RequireEasily().GridRestoresIngredientsWhenGhostUpdateThrows();

    [Test]
    [ClientOnly]
    public void RebuiltGridWaitsForItsCheck() => RequireEasily().RebuiltGridWaitsForItsCheck();

    [Test]
    [ClientOnly]
    public void MissingGridHookRollsBackGroup() => RequireEasily().MissingGridHookRollsBackGroup();

    [Test]
    [ClientOnly]
    public void UnsupportedPlantEasilyRejectsItsGroup() => lab.UnsupportedPlantEasilyRejectsItsGroup();

    [Test]
    [ClientOnly]
    public void DustStaysRemovedAcrossInit() => RequireDust().DustStaysRemovedAcrossInit();

    [Test]
    [ClientOnly]
    public void DustGroupInactiveWithoutPlacementMod() => RequireDust().DustGroupInactiveWithoutPlacementMod();

    [Test]
    [ClientOnly]
    public void MissingDustHookRollsBackGroup() => RequireDust().MissingDustHookRollsBackGroup();

    [Test]
    [ClientOnly]
    public void UnsupportedDustModRejectsGroup() => RequireDust().UnsupportedDustModRejectsGroup();

    [Test]
    [ClientOnly]
    public void UnsupportedPlantEverythingRejectsGroup() => lab.UnsupportedPlantEverythingRejectsGroup();

    private EasilyLab RequireEasily()
    {
        if (easilyLab == null)
            Assert.Ignore("Advize_PlantEasily.dll is not installed in PROFILE_PATH.");

        return easilyLab!;
    }

    private DustLab RequireDust()
    {
        if (dustLab == null)
            Assert.Ignore("Advize_PlantEverything.dll or placement dust mod is not installed in PROFILE_PATH.");

        return dustLab!;
    }

    private sealed class PlantingLab
    {
        internal readonly Assembly self;
        internal readonly List<string> info = [];
        internal readonly List<string> errors = [];

        internal PlantingLab()
        {
            self = typeof(PlantingTests).Assembly;
        }

        internal void ServerKeepsPlantingInactive()
        {
            GridCostPatch.Prepare(self);
            PlacementDustPatch.Prepare(self, self, self);
            Assert.That(!Ours(CostOwner) && !Ours(DustOwner), "dedicated role leaves planting untouched");
        }

        internal void UnsupportedPlantEverythingRejectsGroup()
        {
            Install(guid => guid is "advize.PlantEverything" or "Azumatt.NoCultivatorDust" ? self : null);
            Assert.That(
                errors.Count == 1 && errors[0].StartsWith("PlantEverything.Dust: NOT APPLIED"),
                "unsupported PlantEverything build is visible"
            );
            Assert.That(!Ours(DustOwner), "rejected dust group leaves no hooks");
        }

        internal void Install(Func<string, Assembly?> resolve) =>
            CompatibilityInstaller.Install(resolve, info.Add, info.Add, errors.Add);

        internal void UnsupportedPlantEasilyRejectsItsGroup()
        {
            Install(guid => guid == "advize.PlantEasily" ? self : null);
            Assert.That(
                errors.Count == 1 && errors[0].StartsWith("PlantEasily.GridCost: NOT APPLIED"),
                "unsupported grid build is visible"
            );
            Assert.That(!Ours(CostOwner), "rejected grid group leaves no hooks");
        }
    }

    private sealed class EasilyLab
    {
        internal readonly PlantingLab lab;
        internal readonly Assembly easily;
        internal readonly Type grid;
        internal readonly Type state;
        internal readonly MethodInfo update;

        internal EasilyLab(PlantingLab lab, Assembly easily)
        {
            this.lab = lab;
            this.easily = easily;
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

        internal void Applied()
        {
            lab.Install(guid => guid == "advize.PlantEasily" ? easily : null);
            GridCostPatch.Verify();
            Assert.That(
                lab.errors.Count == 0 && lab.info.Exists(line => line.StartsWith("PlantEasily.GridCost: APPLIED")),
                "audited grid group installs: " + string.Join(Environment.NewLine, lab.errors)
            );
        }

        internal Piece.Requirement[] Grid(params int[] amounts)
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

        internal void GridScalesAndRestoresEveryIngredient()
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

        internal void GridPreservesSingleIngredientCosts()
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

        internal void GridRestoresIngredientsWhenGhostUpdateThrows()
        {
            Applied();
            Piece.Requirement[] recipe = Grid(2, 3);
            throwAt = 3;

            try
            {
                update.Invoke(null, [null]);
                throw new Exception("missing ghost failure");
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException) { }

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

        internal void RebuiltGridWaitsForItsCheck()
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

        internal void MissingGridHookRollsBackGroup()
        {
            lab.Install(guid => guid == "advize.PlantEasily" ? easily : null);
            new Harmony(CostOwner).Unpatch(AccessTools.Method(grid, "UpdateGhost"), HarmonyPatchType.Prefix, CostOwner);
            GridCostPatch.Verify();
            Assert.That(
                lab.errors.Count == 1 && lab.errors[0].StartsWith("PlantEasily.GridCost: NOT APPLIED"),
                "deferred hook omission is visible"
            );
            Assert.That(!Ours(CostOwner), "no partial grid hooks");
        }
    }

    private sealed class DustLab
    {
        internal readonly PlantingLab lab;
        internal readonly Assembly everything;
        internal readonly Assembly? cultivatorDust;
        internal readonly Assembly? buildDust;
        internal readonly Type entry;
        internal readonly IList refs;
        internal readonly MethodInfo init;

        internal DustLab(PlantingLab lab, Assembly everything, Assembly? cultivatorDust, Assembly? buildDust)
        {
            this.lab = lab;
            this.everything = everything;
            this.cultivatorDust = cultivatorDust;
            this.buildDust = buildDust;
            entry = everything.GetType("Advize_PlantEverything.PieceDB", true)!;
            refs = (IList)
                AccessTools
                    .Field(everything.GetType("Advize_PlantEverything.StaticMembers", true), "pieceRefs")
                    .GetValue(null);
            init = AccessTools.Method(everything.GetType("Advize_PlantEverything.PluginInitUtils", true), "InitPieces");
        }

        internal Piece[] Pieces()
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

        internal Assembly? Resolve(string guid, bool dust)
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

        internal void DustStaysRemovedAcrossInit()
        {
            try
            {
                Piece[] pieces = Pieces();
                Piece other = Placed("piece_workbench");
                lab.Install(guid => Resolve(guid, true));
                PlacementDustPatch.Verify();
                Assert.That(
                    lab.errors.Count == 0 && lab.info.Exists(line => line.StartsWith("PlantEverything.Dust: APPLIED")),
                    "audited dust group installs: " + string.Join(Environment.NewLine, lab.errors)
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

                Assert.That(lab.errors.Count == 0, "no initialization errors");
            }
            finally
            {
                refs.Clear();
            }
        }

        internal void DustGroupInactiveWithoutPlacementMod()
        {
            try
            {
                Piece[] pieces = Pieces();
                lab.Install(guid => Resolve(guid, false));
                PlacementDustPatch.Verify();
                init.Invoke(null, null);
                Assert.That(
                    lab.errors.Count == 0
                        && !Ours(DustOwner)
                        && lab.info.Contains("PlantEverything.Dust: no placement dust mod installed; inactive."),
                    "inactive"
                );
                Assert.That(
                    pieces.All(piece =>
                        EffectNames(piece).SequenceEqual(["vfx_Place_wood_pole", "sfx_build_cultivator"])
                    ),
                    "PlantEverything effects retained"
                );
            }
            finally
            {
                refs.Clear();
            }
        }

        internal void MissingDustHookRollsBackGroup()
        {
            lab.Install(guid => Resolve(guid, true));
            new Harmony(DustOwner).UnpatchSelf();
            PlacementDustPatch.Verify();
            Assert.That(
                lab.errors.Count == 1 && lab.errors[0].StartsWith("PlantEverything.Dust: NOT APPLIED"),
                "deferred hook omission is visible"
            );
        }

        internal void UnsupportedDustModRejectsGroup()
        {
            lab.Install(guid => guid == "Azumatt.NoBuildDust" ? lab.self : Resolve(guid, true));
            Assert.That(
                lab.errors.Count == 1 && lab.errors[0].StartsWith("PlantEverything.Dust: NOT APPLIED"),
                "unsupported dust build is visible"
            );
            Assert.That(!Ours(DustOwner), "rejected dust group leaves no hooks");
        }
    }
}
