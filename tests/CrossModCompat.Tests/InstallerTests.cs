using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using SysConsole = System.Console;

[TestFixture]
[ClientOnly]
public sealed class InstallerTests
{
    private Dictionary<string, Assembly> assemblies = [];
    private AaaCraftingFixture? aaaConfig;
    private Assembly? odin;
    private static bool deferring;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        // Stub StringToHash so Player's static ctor doesn't crash without a live Unity engine
        new Harmony("CrossModCompat.Tests.AnimationHash").Patch(
            AccessTools.Method(typeof(UnityEngine.Animator), "StringToHash"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(InstallerTests), nameof(AnimationHash)))
        );

        assemblies = new Dictionary<string, Assembly>
        {
            ["MidnightsFX.ImpactfulSkills"] = Assembly.LoadFrom(
                Path.Combine(
                    Program.Profile,
                    "BepInEx",
                    "plugins",
                    "MidnightMods-ImpactfulSkills",
                    "ImpactfulSkills.dll"
                )
            ),
            ["Azumatt.AzuCraftyBoxes"] = Assembly.LoadFrom(
                Path.Combine(Program.Profile, "BepInEx", "plugins", "Azumatt-AzuCraftyBoxes", "AzuCraftyBoxes.dll")
            ),
            ["Azumatt.AzuAntiArthriticCrafting"] = Assembly.LoadFrom(
                Path.Combine(
                    Program.Profile,
                    "BepInEx",
                    "plugins",
                    "Azumatt-AAA_Crafting",
                    "AzuAntiArthriticCrafting.dll"
                )
            ),
            ["marlthon.SeaAnimals"] = Assembly.LoadFrom(
                Path.Combine(Program.Profile, "BepInEx", "plugins", "Marlthon-SeaAnimals", "SeaAnimals.dll")
            ),
            ["marlthon.AirAnimals"] = Assembly.LoadFrom(
                Path.Combine(Program.Profile, "BepInEx", "plugins", "Marlthon-AirAnimals", "AirAnimals.dll")
            ),
        };

        aaaConfig = new AaaCraftingFixture(assemblies["Azumatt.AzuAntiArthriticCrafting"]);

        // There's no ShipConstruction prefab registered offline, so only load OdinShip for the deferral test
        string? odinPath =
            Environment.GetEnvironmentVariable("CROSSMODCOMPAT_ODINSHIP_PATH")
            ?? Directory
                .GetFiles(
                    Path.Combine(Program.Profile, "BepInEx", "plugins"),
                    "OdinShip.dll",
                    SearchOption.AllDirectories
                )
                .SingleOrDefault();

        odin = odinPath == null ? null : Assembly.LoadFrom(odinPath);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        Program.ResetGroups();
        aaaConfig?.Dispose();
        aaaConfig = null;
        new Harmony("CrossModCompat.Tests.AnimationHash").UnpatchSelf();
    }

    [SetUp]
    public void SetUp() => Program.ResetGroups();

    [TearDown]
    public void TearDown() => Program.ResetGroups();

    [Test]
    public void OptionalModsAbsentStartupRemainsSafe()
    {
        using var _ = LogScope.Capture();
        CompatibilityInstaller.Install(_ => null, _ => { }, _ => { }, error => throw new Exception(error));
        CompatibilityInstaller.Verify();
        string plugins = Path.GetFullPath(Path.Combine(Program.Profile, "BepInEx", "plugins"));
        Assert.That(
            !Harmony
                .GetAllPatchedMethods()
                .Any(method =>
                    Harmony
                        .GetPatchInfo(method)!
                        .Owners.Any(owner =>
                            owner.StartsWith("CrossModCompat.") && !owner.StartsWith("CrossModCompat.Tests.")
                        )
                    && Path.GetFullPath(method.DeclaringType!.Assembly.Location)
                        .StartsWith(plugins, StringComparison.OrdinalIgnoreCase)
                ),
            "an optional integration patched a mod that was not resolved"
        );
    }

    [Test]
    public void SkipsAllPatchesWhenDeepNorthCompatIsInstalled()
    {
        using var _ = LogScope.Capture();
        var errors = new List<string>();
        CompatibilityInstaller.Install(
            guid =>
            {
                if (guid == "DeepNorthCompat")
                    return typeof(Program).Assembly;

                return assemblies.TryGetValue(guid, out Assembly? mod) ? mod : null;
            },
            _ => { },
            _ => { },
            errors.Add
        );
        CompatibilityInstaller.Verify();

        Assert.That(
            errors.Count == 1 && errors[0].Contains("DeepNorthCompat"),
            "missing coexistence error: " + string.Join("; ", errors)
        );
        Assert.That(
            !Harmony
                .GetAllPatchedMethods()
                .Any(method =>
                    Harmony
                        .GetPatchInfo(method)!
                        .Owners.Any(owner =>
                            owner.StartsWith("CrossModCompat.") && !owner.StartsWith("CrossModCompat.Tests.")
                        )
                ),
            "installed patches even though DeepNorthCompat was present"
        );
    }

    [Test]
    public void ChangedImpactfulSkillsRejectsQualityHooks()
    {
        using var _ = LogScope.Capture();
        var errors = new List<string>();
        Assembly crafty = assemblies["Azumatt.AzuCraftyBoxes"];

        CompatibilityInstaller.Install(
            guid =>
                guid switch
                {
                    "MidnightsFX.ImpactfulSkills" => typeof(Program).Assembly,
                    "Azumatt.AzuCraftyBoxes" => crafty,
                    _ => null,
                },
            _ => { },
            _ => { },
            errors.Add
        );
        Assert.That(
            errors.Count == 2
                && errors.Exists(error => error.StartsWith("Quality: NOT APPLIED"))
                && errors.Exists(error => error.StartsWith("ImpactfulSkills.Crew: NOT APPLIED")),
            "changed build rejected by each fix that needs it"
        );
        Assert.That(
            !Harmony
                .GetAllPatchedMethods()
                .Any(method => Harmony.GetPatchInfo(method)!.Owners.Contains("CrossModCompat.Quality")),
            "rejected integration left hooks installed"
        );
    }

    [Test]
    public void BepInExPluginIdentityAndDependenciesAreValid()
    {
        using var _ = LogScope.Capture();
        var resolved = new HashSet<string>();
        CompatibilityInstaller.Install(
            guid =>
            {
                resolved.Add(guid);
                return null;
            },
            _ => { },
            _ => { },
            error => throw new Exception(error)
        );
        CompatibilityInstaller.Verify();

        BepInEx.BepInPlugin identity = typeof(Plugin).GetCustomAttribute<BepInEx.BepInPlugin>()!;
        Assert.That(
            identity.GUID == "CrossModCompat"
                && identity.Name == "CrossModCompat"
                && typeof(Plugin).Assembly.GetName().Name == "CrossModCompat",
            "plugin identity"
        );
        string manifest = File.ReadAllText(Path.Combine(Program.Repository(), "package", "manifest.json"));
        Assert.That(
            System
                .Text.RegularExpressions.Regex.Match(manifest, "\"version_number\"\\s*:\\s*\"([^\"]+)\"")
                .Groups[1]
                .Value == identity.Version.ToString(),
            "plugin version differs from the package manifest"
        );
        Assert.That(typeof(BepInEx.BaseUnityPlugin).IsAssignableFrom(typeof(Plugin)), "BepInEx entry point");

        BepInEx.BepInDependency[] dependencies = typeof(Plugin)
            .GetCustomAttributes<BepInEx.BepInDependency>()
            .ToArray();

        Assert.That(
            dependencies
                .Where(d => d.Flags == BepInEx.BepInDependency.DependencyFlags.HardDependency)
                .Select(d => d.DependencyGUID)
                .SequenceEqual(new[] { "_shudnal.ConditionalConfigSync" }),
            "hard dependencies"
        );

        // Missing a soft dependency means BepInEx could load us first and we'd think the mod isn't installed
        string[] unordered = resolved
            .Where(guid =>
                !Array.Exists(
                    dependencies,
                    d => d.DependencyGUID == guid && d.Flags == BepInEx.BepInDependency.DependencyFlags.SoftDependency
                )
            )
            .ToArray();

        Assert.That(
            resolved.Count > 0 && unordered.Length == 0,
            "resolved without a soft dependency: " + string.Join(", ", unordered)
        );
        Assert.That(
            !Array.Exists(
                typeof(Plugin).Assembly.GetReferencedAssemblies(),
                reference => assemblies.Values.Any(mod => reference.Name == mod.GetName().Name)
            ),
            "hard mod reference"
        );
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DeferredPatchingReportsParserTranspilerThatNeverRan(bool inspect)
    {
        using var _ = LogScope.Capture();
        // Mimics StartupAccelerator deferring wrapper builds until after Awake
        var defer = new Harmony("CrossModCompat.Tests.Defer");
        defer.Patch(
            AccessTools.Method(AccessTools.TypeByName("HarmonyLib.PatchFunctions"), "UpdateWrapper"),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(InstallerTests), nameof(SkipUpdate)))
        );
        var errors = new List<string>();
        try
        {
            deferring = true;
            CompatibilityInstaller.Install(
                guid =>
                {
                    if (guid == "marlthon.OdinShip")
                        return odin;

                    if (guid.StartsWith("marlthon.") && assemblies.TryGetValue(guid, out Assembly value))
                        return value;

                    return null;
                },
                _ => { },
                _ => { },
                errors.Add
            );
            deferring = false;

            if (inspect)
                ReadDropsInstructions();

            CompatibilityInstaller.Verify();
        }
        finally
        {
            deferring = false;
            defer.UnpatchSelf();
            DropRangePatch.SeaAnimals.Reset();
            DropRangePatch.AirAnimals.Reset();
        }

        string drops = inspect ? "HarmonyX did not build" : "did not run";
        Assert.That(
            errors.All(e => e.Contains(": NOT APPLIED"))
                && errors.Count(e => e.StartsWith("Drops.") && e.Contains(drops)) == 2
                && errors.Count(e => e.StartsWith("UI.TabAudio: NOT APPLIED")) == 1,
            string.Join(Environment.NewLine, errors)
        );

        // Even prefix-only groups have to fail Confirm when HarmonyX skipped rebuilding the wrapper
        string[] groups =
            odin == null
                ? ["UI.TabAudio"]
                : ["UI.TabAudio", "OdinShip.Core", "OdinShip.Input", "OdinShip.FishPress", "OdinShip.Construction"];

        Assert.That(
            groups.All(group => errors.Count(e => e.StartsWith(group + ": NOT APPLIED")) == 1)
                && (
                    odin == null
                    || errors.Count(e => e.StartsWith("OdinShip.Input") && e.Contains("HarmonyX did not build")) == 1
                ),
            string.Join(Environment.NewLine, errors)
        );
        Assert.That(
            !Harmony
                .GetAllPatchedMethods()
                .Any(m =>
                    Harmony
                        .GetPatchInfo(m)!
                        .Owners.Any(o => Array.Exists(groups, group => o == "CrossModCompat." + group))
                ),
            "unverified groups roll back after deferred wrappers were skipped"
        );
    }

    [Test]
    public void InstalledBepInExHarmonyLoadAndPatchesInstall()
    {
        using var _ = LogScope.Capture();
        var errors = new List<string>();
        var statuses = new List<string>();
        CompatibilityInstaller.Install(
            guid => assemblies.TryGetValue(guid, out Assembly assembly) ? assembly : null,
            message =>
            {
                SysConsole.WriteLine(message);

                if (message.Contains(": APPLIED"))
                    statuses.Add(message);
            },
            SysConsole.WriteLine,
            error => errors.Add(error)
        );
        CompatibilityInstaller.Verify();
        Assert.That(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.That(
            statuses.Count(m => m.StartsWith("Crafting.ForgeOfPotential: APPLIED")) == 1,
            "ForgeOfPotential confirms once"
        );
        Assert.That(statuses.Count(m => m.StartsWith("UI.AAARecipeRows: APPLIED")) == 1, "AAARecipeRows confirms once");
        Assert.That(
            statuses.Count(m => m.StartsWith("Chests.Registry: APPLIED")) == 1,
            "Chests.Registry confirms once"
        );
        Assert.That(statuses.Count(m => m.StartsWith("ChestCraft: APPLIED")) == 1, "ChestCraft confirms once");
        Assert.That(statuses.Count(m => m.StartsWith("Chests: APPLIED")) == 1, "Chests confirms once");
        Assert.That(
            statuses.Count(m => m.StartsWith("Drops.SeaAnimals: APPLIED")) == 1,
            "SeaAnimals parser confirms once"
        );
        Assert.That(
            statuses.Count(m => m.StartsWith("Drops.AirAnimals: APPLIED")) == 1,
            "AirAnimals parser confirms once"
        );
    }

    [TestCase("marlthon.SeaAnimals")]
    [TestCase("marlthon.AirAnimals")]
    public void ParserRangesSinglesAndFlags(string guid)
    {
        Assembly assembly = assemblies[guid];
        using var _ = LogScope.Capture(info: _ => { }, error: error => throw new Exception(error));

        if (guid == "marlthon.SeaAnimals")
        {
            DropRangePatch.PrepareSeaAnimals(assembly);
            DropRangePatch.VerifySeaAnimals();
        }
        else
        {
            DropRangePatch.PrepareAirAnimals(assembly);
            DropRangePatch.VerifyAirAnimals();
        }

        Type serialized = assembly.GetType("CreatureManager.Creature+DropList+SerializedDrops", true)!;

        object Parsed(string range) =>
            Activator.CreateInstance(serialized, ["test:" + range + ":75:onePerPlayer:multiplyByLevel"]);

        (string Text, float Min, float Max)[] ranges =
        [
            ("5-9", 5f, 9f),
            ("2-4", 2f, 4f),
            ("7", 7f, 7f),
            ("1-1", 1f, 1f),
            ("5-invalid", 5f, 5f),
        ];

        foreach ((string Text, float Min, float Max) range in ranges)
        {
            var list = (System.Collections.IList)serialized.GetField("Drops")!.GetValue(Parsed(range.Text));
            object pair = list[0];
            object drop = pair.GetType().GetProperty("Value")!.GetValue(pair);
            object amount = drop.GetType().GetField("Amount")!.GetValue(drop);
            Assert.That((float)amount.GetType().GetField("min")!.GetValue(amount) == range.Min, "min");
            Assert.That((float)amount.GetType().GetField("max")!.GetValue(amount) == range.Max, "max");
            Assert.That((bool)drop.GetType().GetField("MultiplyDropByLevel")!.GetValue(drop), "level flag");
            Assert.That((bool)drop.GetType().GetField("DropOnePerPlayer")!.GetValue(drop), "per-player flag");
            Assert.That((float)drop.GetType().GetField("DropChance")!.GetValue(drop) == 75, "chance");
        }

        Assert.That(
            serialized
                .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Where(c => c.GetParameters().Length != 1 || c.GetParameters()[0].ParameterType != typeof(string))
                .All(c => Harmony.GetPatchInfo(c) == null),
            "default constructors untouched"
        );
    }

    [Test]
    public void ImpactfulSkillsTierSelectionAgreesWithPlanner()
    {
        Assembly impact = assemblies["MidnightsFX.ImpactfulSkills"];
        Type ingredient = impact.GetType("ImpactfulSkills.IngredientQuality", true)!;

        MethodInfo select = ingredient.GetMethod(
            "SelectTier",
            BindingFlags.NonPublic | BindingFlags.Static,
            null,
            [typeof(Inventory), typeof(string), typeof(int), typeof(int)],
            null
        )!;

        var random = new Random(4421);
        for (int trial = 0; trial < 250; trial++)
        {
            var items = new List<ItemDrop.ItemData>();
            var stacks = new List<ResourceStack<object, string>>();
            for (int quality = 1; quality <= 5; quality++)
            {
                int count = random.Next(0, 16);
                var item = (ItemDrop.ItemData)FormatterServices.GetUninitializedObject(typeof(ItemDrop.ItemData));
                item.m_shared = (ItemDrop.ItemData.SharedData)
                    FormatterServices.GetUninitializedObject(typeof(ItemDrop.ItemData.SharedData));
                item.m_shared.m_name = "fish";
                item.m_shared.m_maxQuality = 5;
                item.m_quality = quality;
                item.m_stack = count;
                item.m_worldLevel = 0;
                items.Add(item);
                stacks.Add(new ResourceStack<object, string>(new object(), "player", "fish", quality, 0, count, false));
            }

            var inventory = (Inventory)FormatterServices.GetUninitializedObject(typeof(Inventory));
            AccessTools.Field(typeof(Inventory), "m_inventory").SetValue(inventory, items);
            int required = random.Next(1, 25);
            int impactTier = (int)select.Invoke(null, [inventory, "fish", 5, required]);

            int planned =
                IngredientSelector
                    .Select(
                        stacks.ToArray(),
                        new[] { new ResourceNeed<string>("fish", 5, required, _ => true) },
                        0,
                        false
                    )
                    ?.Ingredients.Single()
                    .Tier
                ?? 0;

            Assert.That(impactTier == planned, $"trial {trial}: ImpactfulSkills {impactTier} versus plan {planned}");
        }
    }

    [Test]
    public void AaaPreviewUsesOneCraft()
    {
        Assembly impact = assemblies["MidnightsFX.ImpactfulSkills"];
        using var _ = LogScope.Capture(info: _ => { }, error: error => throw new Exception(error));
        QualityPatch.Install(
            impact,
            assemblies["Azumatt.AzuCraftyBoxes"],
            assemblies["Azumatt.AzuAntiArthriticCrafting"]
        );
        QualityPatch.Verify();

        MethodInfo multiplier = impact
            .GetType("ImpactfulSkills.IngredientQuality", true)!
            .GetMethod("PanelCraftMultiplier", BindingFlags.Static | BindingFlags.NonPublic)!;

        var gui = (InventoryGui)FormatterServices.GetUninitializedObject(typeof(InventoryGui));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(gui, new IntPtr(1));
        gui.m_multiCraftAmount = 4;
        FieldInfo instance = AccessTools.Field(typeof(InventoryGui), "m_instance");
        var modifier = new Harmony("CrossModCompat.Tests.AltPlace");
        modifier.Patch(
            AccessTools.Method(typeof(ZInput), "GetButton", [typeof(string)]),
            prefix: new HarmonyMethod(AccessTools.Method(typeof(InstallerTests), nameof(AltPlaceHeld)))
        );

        try
        {
            instance.SetValue(null, gui);
            Assert.That((int)multiplier.Invoke(null, null) == 1, "AAA preview counted the native batch");
        }
        finally
        {
            instance.SetValue(null, null);
            modifier.UnpatchSelf();
        }
    }

    // Simulates another mod calling GetCurrentInstructions, which reruns transpilers on a copy without building
    private static void ReadDropsInstructions()
    {
        IEnumerable<MethodBase> rewritten = Harmony
            .GetAllPatchedMethods()
            .Where(method =>
                Harmony.GetPatchInfo(method) is { } info
                && info.Transpilers.Any(p => p.owner.StartsWith("CrossModCompat.Drops.", StringComparison.Ordinal))
            )
            .ToList();

        foreach (MethodBase method in rewritten)
            PatchProcessor.GetCurrentInstructions(method);
    }

    private static bool SkipUpdate(ref MethodInfo? __result)
    {
        if (!deferring)
            return true;

        __result = null;
        return false;
    }

    private static bool AltPlaceHeld(string __0, ref bool __result)
    {
        __result = __0 == "AltPlace";
        return false;
    }

    private static bool AnimationHash(string __0, ref int __result)
    {
        __result = __0.GetHashCode();
        return false;
    }
}
