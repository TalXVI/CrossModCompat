using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
public sealed class ChangedBuildTests
{
    private const string Fixture = "CrossModCompat.Tests.ChangedBuild";
    private const string Game = "assembly_valheim.dll";

    // Doesn't hook anything in the game, so it doesn't care which build that is
    private const string NoGameCheck = "PlanBuild.Chests";

    // Everything a fix was written against. The ones for players only never get this far on a server.
    private static readonly (string Fix, bool PlayersOnly, string[] Files)[] fixes =
    [
        ("Chests.Window", true, []),
        ("FarLands.Tiles", true, ["FarLands.dll"]),
        ("Grass.HearthBelow", true, ["HearthBelow.dll"]),
        ("ImpactfulSkills.Crew", true, ["ImpactfulSkills.dll"]),
        ("MagicRevamp.CycleKey", true, ["MagicRevamp.dll"]),
        ("MagicRevamp.SpellName", true, ["MagicRevamp.dll"]),
        ("MagicRevamp.Spells", true, ["MagicRevamp.dll"]),
        ("MagicRevamp.Summons", true, ["MagicRevamp.dll"]),
        ("MultiUserChest.LostItems", false, ["MultiUserChest.dll"]),
        ("MyLittleUI.Saplings", true, ["MyLittleUI.dll"]),
        ("Network.Takeovers", false, []),
        ("NoSmokeStayLit.Leaving", false, ["NoSmokeStayLit.dll"]),
        ("OdinArchitect.Elevators", true, ["OdinArchitect.dll"]),
        (NoGameCheck, true, ["PlanBuild.dll", "AzuCraftyBoxes.dll"]),
        ("QuickTeleport.BlockedPortals", true, ["QuickTeleport.dll"]),
        ("RuneMagic.IceCopies", false, ["RuneMagic.dll"]),
        ("StarLevelSystem.LovePotion", false, ["StarLevelSystem.dll", "ValheimCommunityPatch.dll"]),
        ("StarLevelSystem.Twins", false, ["StarLevelSystem.dll", "ValheimCommunityPatch.dll"]),
        ("TeleportBoats.Landing", true, ["TeleportBoats.dll"]),
        ("Terrain.Delivery", false, []),
        ("Terrain.SharedGround", false, ["TerrainTools.dll"]),
        ("VCP.TerrainSeams", false, ["ValheimCommunityPatch.dll"]),
        ("VCP.UnloadedBases", false, ["ValheimCommunityPatch.dll", "AzuWorkbenchTweaks.dll"]),
        ("VPO.Placement", true, ["ValheimPerformanceOptimizations.dll"]),
        ("VPO.TerrainBaking", false, ["ValheimPerformanceOptimizations.dll"]),
    ];

    private static readonly Dictionary<string, string> files = new Dictionary<string, string>
    {
        [Mods.ImpactfulSkills] = "ImpactfulSkills.dll",
        [Mods.FarLands] = "FarLands.dll",
        [Mods.HearthBelow] = "HearthBelow.dll",
        [Mods.MagicRevamp] = "MagicRevamp.dll",
        [Mods.MultiUserChest] = "MultiUserChest.dll",
        [Mods.MyLittleUi] = "MyLittleUI.dll",
        [Mods.NoSmokeStayLit] = "NoSmokeStayLit.dll",
        [Mods.OdinArchitect] = "OdinArchitect.dll",
        [Mods.PlanBuild] = "PlanBuild.dll",
        [Mods.CraftyBoxes] = "AzuCraftyBoxes.dll",
        [Mods.QuickTeleport] = "QuickTeleport.dll",
        [Mods.RuneMagic] = "RuneMagic.dll",
        [Mods.StarLevelSystem] = "StarLevelSystem.dll",
        [Mods.Vcp] = "ValheimCommunityPatch.dll",
        [Mods.TeleportBoats] = "TeleportBoats.dll",
        [Mods.TerrainTools] = "TerrainTools.dll",
        [Mods.WorkbenchTweaks] = "AzuWorkbenchTweaks.dll",
        [Mods.Vpo] = "ValheimPerformanceOptimizations.dll",
    };

    private static readonly string other = typeof(Program).Assembly.Location;
    private static string changed = "";

    private readonly Harmony fixture = new Harmony(Fixture);

    [SetUp]
    public void SetUp()
    {
        Program.ResetGroups();

        // Whoever asks where the changed file is gets a file with other contents
        fixture.Patch(
            AccessTools.PropertyGetter(typeof(Program).Assembly.GetType(), "Location"),
            postfix: new HarmonyMethod(typeof(ChangedBuildTests), nameof(Elsewhere))
        );
    }

    [TearDown]
    public void TearDown()
    {
        fixture.UnpatchSelf();
        Program.ResetGroups();
    }

    [TestCaseSource(nameof(Changes))]
    public void FixesStayOutOfABuildTheyDontKnow(string file)
    {
        changed = file;

        string[] expected = fixes
            .Where(fix =>
                (file == Game ? fix.Fix != NoGameCheck : fix.Files.Contains(file))
                && !(fix.PlayersOnly && Program.IsServer)
            )
            .Where(fix => fix.Files.All(needed => Program.FindPlugin(needed) != null))
            .Select(fix => fix.Fix)
            .ToArray();

        if (expected.Length == 0)
            Assert.Ignore($"nothing to check with {file} here");

        // Other mods stay out, so the only thing wrong is the one file
        var wanted = new HashSet<string>(fixes.Where(fix => expected.Contains(fix.Fix)).SelectMany(fix => fix.Files));
        var errors = new List<string>();
        using var _ = LogScope.Capture(error: _ => { });
        CompatibilityInstaller.Install(
            guid => files.TryGetValue(guid, out string? name) && wanted.Contains(name) ? Program.Load(name) : null,
            _ => { },
            _ => { },
            errors.Add
        );

        Assert.That(
            expected.Where(fix => !errors.Exists(error => Rejects(error, fix))),
            Is.Empty,
            "these didn't notice that the file changed"
        );
    }

    private static IEnumerable<string> Changes() => files.Values.Append(Game);

    private static bool Rejects(string error, string fix) =>
        error.StartsWith(fix + ": NOT APPLIED", StringComparison.Ordinal) && error.Contains("build changed");

    private static void Elsewhere(ref string __result)
    {
        if (Path.GetFileName(__result) == changed)
            __result = other;
    }
}
