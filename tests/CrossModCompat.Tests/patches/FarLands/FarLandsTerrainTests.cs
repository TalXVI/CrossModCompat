using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using CrossModCompat;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using NUnit.Framework;
using CecilOpCodes = Mono.Cecil.Cil.OpCodes;
using EmitOpCodes = System.Reflection.Emit.OpCodes;

[TestFixture]
public sealed class FarLandsTerrainTests
{
    private const string Fixture = "CrossModCompat.Tests.FarLandsTerrain";
    private const string LimiterFixture = Fixture + ".Limits";
    private static Assembly? farLands;
    private static Assembly? unlimited;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        if (Program.IsServer)
            return;

        string farPath = Path.Combine(Program.Profile, "BepInEx", "plugins", "Ivvty-FarLands", "FarLands.dll");
        if (File.Exists(farPath))
            farLands = Assembly.LoadFrom(farPath);

        string limiterPath = Path.Combine(
            Program.Profile,
            "BepInEx",
            "plugins",
            "Digitalroot-Heightmap_Unlimited_JvL",
            "Digitalroot.HeightmapUnlimitedJvL.dll"
        );

        if (File.Exists(limiterPath))
            unlimited = Assembly.LoadFrom(limiterPath);
    }

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown() => Cleanup();

    [Test, ClientOnly]
    public void AbsentIntegrationIsInactive()
    {
        FarLandsTerrainPatch.Prepare(null, null);
        FarLandsTerrainPatch.Verify();
        Assert.That(!Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner), "no absent hooks");
    }

    [Test, ClientOnly]
    public void PreservesVanillaLimitsWithoutLimiter()
    {
        _ = RequireFarLands();
        Install(null);
        GameHeightApplication(-8f, 8f);
    }

    [Test, ClientOnly]
    public void ClampsSavedDeltasAndRetainsNonfiniteHandling() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                SavedDeltas(farLands!);
            }
        );

    [Test, ClientOnly]
    public void RetainsDecoderInputValidationAndOldPaintLayout() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);

                foreach (
                    byte[] bad in new[]
                    {
                        Saved(20f, 0f, 4224),
                        Saved(20f, 0f, 4225, 4226),
                        TruncatedSaved(),
                        [1, 2, 3],
                        [],
                    }
                )
                {
                    Throws<InvalidDataException>(() => Parse(farLands!, bad));
                }

                foreach (int paints in new[] { 0, 4096, 4225 })
                {
                    object edit = Parse(farLands!, Saved(15f, 5f, paints: paints));
                    Assert.That(((float[])Get(edit, "Delta"))[0] == 20f, "delta retained for paint layout " + paints);
                    Assert.That(
                        ((uint[])Get(edit, "Paint")).Length == 4225 && ((bool[])Get(edit, "Painted")).Length == 4225,
                        "paint dimensions retained"
                    );
                }
            }
        );

    [Test, ClientOnly]
    public void InvalidatesLegacyDerivedCachesAndReusesCorrectedCachesAfterRestart() =>
        WithLimits(-200f, 200f, CacheRoundTrips);

    [Test, ClientOnly]
    public void InvalidatesAllDerivedCachesWhenEitherLimitChangesAndReusesAfterRestart() =>
        WithLimits(-200f, 200f, CacheLimitChanges);

    // Caches built with DeepNorthCompat carry this tag, changing it would force everyone to rebuild them
    [Test, ClientOnly]
    public void CacheIdentityKeepsDeepNorthCompatTag() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                WithWorldIdentity(() =>
                    Assert.That(
                        WorldIdentity().Contains("|dnc-terrain2|"),
                        "cache identity lost the DeepNorthCompat tag"
                    )
                );
            }
        );

    [Test, ClientOnly]
    public void MatchesGameHeightApplicationBeforeAndAfterRuntimeLimitsShrink() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                GameHeightApplication(-200f, 200f);
                SetLimits(-12.5f, 33.25f);
                GameHeightApplication(-12.5f, 33.25f);
            }
        );

    [Test, ClientOnly]
    public void RejectsUnknownBuildBeforeInstallingHooks() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                FarLandsTerrainPatch.Group.Reset();
                Throws<NotSupportedException>(() => FarLandsTerrainPatch.Prepare(typeof(Plugin).Assembly, unlimited));
                Assert.That(
                    !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                    "unknown build left no group hooks"
                );
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored"
                );
            }
        );

    [Test, ClientOnly]
    public void RejectsUnknownLimiterBuildWithoutRetainingHooks() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                FarLandsTerrainPatch.Group.Reset();
                Throws<NotSupportedException>(() => FarLandsTerrainPatch.Prepare(farLands, typeof(Plugin).Assembly));
                Assert.That(
                    !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                    "unknown limiter left no group hooks"
                );
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored after unknown limiter"
                );
            }
        );

    [Test, ClientOnly]
    public void RejectsKnownLimiterWhoseGameHookIsMissing() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                FarLandsTerrainPatch.Prepare(farLands, unlimited);
                new Harmony(LimiterFixture).UnpatchSelf();
                FarLandsTerrainPatch.Verify();
                Assert.That(
                    !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                    "missing game limits rolled back the group"
                );
            }
        );

    [Test, ClientOnly]
    public void RejectsChangedEffectiveGameClamp() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                FarLandsTerrainPatch.Prepare(farLands, unlimited);

                new Harmony(Fixture).Patch(
                    AccessTools.Method(typeof(TerrainComp), "ApplyToHeightmap"),
                    transpiler: new HarmonyMethod(
                        AccessTools.Method(typeof(FarLandsTerrainTests), nameof(ChangedLimits))
                    )
                    {
                        priority = Priority.Last,
                    }
                );

                FarLandsTerrainPatch.Verify();
                Assert.That(
                    !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                    "changed game limits rolled back the group"
                );
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored after changed game limits"
                );
            }
        );

    [Test, ClientOnly]
    public void RollsBackDecoderWhenCacheVerificationFails() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                FarLandsTerrainPatch.Prepare(farLands, unlimited);
                new Harmony(FarLandsTerrainPatch.Group.Owner).Unpatch(
                    AccessTools.Method(Type("WorldIdentity"), "Of"),
                    HarmonyPatchType.Postfix,
                    FarLandsTerrainPatch.Group.Owner
                );
                FarLandsTerrainPatch.Verify();
                Assert.That(
                    !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                    "partial cache group rolled back"
                );
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored after failed verification"
                );
            }
        );

    [Test, ClientOnly]
    public void RejectsChangedDecoderLayoutAndDuplicatedSumSites() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                MethodInfo parse = AccessTools.Method(Type("TerrainCompData"), "Parse");

                string[] mutators =
                [
                    nameof(DuplicateLocal),
                    nameof(SplitStore),
                    nameof(DuplicateDelta),
                    nameof(BranchToStore),
                ];

                foreach (string mutator in mutators)
                {
                    var other = new Harmony(Fixture);

                    other.Patch(
                        parse,
                        ilmanipulator: new HarmonyMethod(AccessTools.Method(typeof(FarLandsTerrainTests), mutator))
                        {
                            priority = Priority.First,
                        }
                    );

                    try
                    {
                        FarLandsTerrainPatch.Prepare(farLands, unlimited);
                        FarLandsTerrainPatch.Verify();
                        Assert.That(
                            !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
                            "changed decoder rolled back for " + mutator
                        );
                    }
                    finally
                    {
                        other.UnpatchSelf();
                        FarLandsTerrainPatch.Group.Reset();
                    }
                }
            }
        );

    [Test, ClientOnly]
    public void StopsAllInjectedBehaviorAfterLaterParseChange() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                MethodInfo parse = AccessTools.Method(Type("TerrainCompData"), "Parse");

                new Harmony(Fixture).Patch(
                    parse,
                    ilmanipulator: new HarmonyMethod(
                        AccessTools.Method(typeof(FarLandsTerrainTests), nameof(SplitStore))
                    )
                    {
                        priority = Priority.First,
                    }
                );

                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored when Parse rewrite stops"
                );
                WithWorldIdentity(() =>
                    Assert.That(
                        !WorldIdentity().Contains("dnc-terrain"),
                        "cache version hook stopped after Parse rewrite broke"
                    )
                );
                new Harmony(Fixture).UnpatchSelf();
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "remains stopped until explicit reinstall"
                );
                FarLandsTerrainPatch.Group.Reset();
                Install(unlimited);
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 200f,
                    "explicit reinstall restores the group"
                );
            }
        );

    [Test, ClientOnly]
    public void CapturesLimitsOncePerParseInvocation() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                MethodInfo delta = AccessTools.Method(Type("TerrainCompData"), "Delta");
                midDecodeCalls = 0;

                new Harmony(Fixture).Patch(
                    delta,
                    postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(FarLandsTerrainTests), nameof(ShrinkLimitsAfterFirstVertex))
                    )
                );

                object edit = Parse(farLands!, SavedPair(300f, 300f));
                float[] values = (float[])Get(edit, "Delta");
                Assert.That(
                    values[0] == 200f && values[1] == 200f,
                    $"one Parse call used inconsistent bounds: {values[0]}, {values[1]}"
                );

                object next = Parse(farLands!, Saved(300f, 0f));
                Assert.That(
                    ((float[])Get(next, "Delta"))[0] == 50f,
                    "subsequent Parse call did not pick up updated limits"
                );
            }
        );

    [Test, ClientOnly]
    public void StopsAllInjectedBehaviorAfterLaterRewriteNoLongerMatches() =>
        WithLimits(
            -200f,
            200f,
            () =>
            {
                Install(unlimited);
                MethodInfo buildings = AccessTools.Method(Type("FarBuildings+<>c__DisplayClass85_1"), "<.ctor>b__4");

                new Harmony(Fixture).Patch(
                    buildings,
                    transpiler: new HarmonyMethod(
                        AccessTools.Method(typeof(FarLandsTerrainTests), nameof(ChangedCache))
                    )
                    {
                        priority = Priority.First,
                    }
                );

                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "FarLands decoder restored when cache rewrite stops"
                );
                WithWorldIdentity(() =>
                    Assert.That(!WorldIdentity().Contains("dnc-terrain"), "cache version hook stopped with the decoder")
                );
                new Harmony(Fixture).UnpatchSelf();
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 300f,
                    "remains stopped until explicit reinstall"
                );
                FarLandsTerrainPatch.Group.Reset();
                Install(unlimited);
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(300f, 0f)), "Delta"))[0] == 200f,
                    "explicit reinstall restores the group"
                );
            }
        );

    [Test, ServerOnly]
    public void DedicatedRoleIsInactive()
    {
        FarLandsTerrainPatch.Prepare(typeof(Plugin).Assembly, typeof(Plugin).Assembly);
        FarLandsTerrainPatch.Verify();
        Assert.That(
            !Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner),
            "dedicated role installed no terrain hooks"
        );
    }

    private static Assembly RequireFarLands()
    {
        if (farLands == null)
            Assert.Ignore("FarLands.dll is not installed in PROFILE_PATH.");

        return farLands!;
    }

    private static Assembly RequireLimiter()
    {
        if (unlimited == null)
            Assert.Ignore("Digitalroot.HeightmapUnlimitedJvL.dll is not installed in PROFILE_PATH.");

        return unlimited!;
    }

    private static void Install(Assembly? limiter)
    {
        FarLandsTerrainPatch.Prepare(RequireFarLands(), limiter);
        FarLandsTerrainPatch.Verify();
        Assert.That(Harmony.HasAnyPatches(FarLandsTerrainPatch.Group.Owner), "terrain group installed");
    }

    private static void Cleanup()
    {
        new Harmony(Fixture).UnpatchSelf();
        new Harmony(LimiterFixture).UnpatchSelf();
        FarLandsTerrainPatch.Group.Reset();
    }

    internal static void SavedDeltas(Assembly farLands)
    {
        foreach (
            (float level, float smooth, float expected) in new[]
            {
                (-300f, 0f, -200f),
                (-200f, 0f, -200f),
                (-15f, -5f, -20f),
                (-8f, 0f, -8f),
                (-3f, 0f, -3f),
                (0f, 0f, 0f),
                (3f, 0f, 3f),
                (8f, 0f, 8f),
                (15f, 5f, 20f),
                (200f, 0f, 200f),
                (300f, 0f, 200f),
                (200f, -180f, 20f),
                (-200f, 180f, -20f),
                (float.NaN, 0f, 0f),
                (7.5f, 0.75f, 8.25f),
                (float.PositiveInfinity, 0f, 0f),
                (float.NegativeInfinity, 0f, 0f),
            }
        )
        {
            byte[] saved = Saved(level, smooth);
            byte[] before = (byte[])saved.Clone();
            object edit = Parse(farLands, saved);
            float[] delta = (float[])edit.GetType().GetField("Delta")!.GetValue(edit)!;
            Assert.That(delta[0] == expected, $"saved {level} + {smooth}: expected {expected}, got {delta[0]}");
            Assert.That(delta[1] == 0f && delta.Length == 4225, "unmodified heights retained");
            Assert.That((int)edit.GetType().GetField("Operations")!.GetValue(edit)! == 17, "operation count retained");
            Assert.That(
                (uint)Get(edit, "Print") == (uint)Get(Parse(farLands, Saved(expected, 0f)), "Print"),
                "print describes the effective delta"
            );
            Assert.That(Convert.ToBase64String(saved) == Convert.ToBase64String(before), "saved bytes retained");
        }
    }

    private static object Parse(Assembly farLands, byte[] saved, int zoneX = 0, int zoneZ = 0) =>
        farLands.GetType("FarLands.TerrainCompData", true)!.GetMethod("Parse")!.Invoke(null, [zoneX, zoneZ, saved])!;

    private static void CacheRoundTrips() =>
        WithWorldIdentity(() =>
            Sandbox(directory =>
            {
                object key = Activator.CreateInstance(Type("TileKey"), 0, 0, 0)!;
                foreach (string kind in new[] { "buildings", "farlands", "forest" })
                {
                    FarLandsTerrainPatch.Group.Reset();
                    string otherPath = CachePath(directory, kind, 2);
                    using (IDisposable other = OpenCache(directory, kind, 2))
                        Call(other, "Write", Cell(kind, key, 3f));

                    byte[] unrelated = File.ReadAllBytes(otherPath);
                    using (IDisposable legacy = OpenCache(directory, kind, 1))
                        Call(legacy, "Write", Cell(kind, key, 300f));

                    using (IDisposable legacy = OpenCache(directory, kind, 1))
                        Assert.That(
                            Value(kind, Read(legacy, key)) == 300f,
                            "legacy unclamped cache survives restart for " + kind
                        );

                    byte[] oldBytes = File.ReadAllBytes(CachePath(directory, kind, 1));
                    Install(unlimited);

                    using (IDisposable corrected = OpenCache(directory, kind, 1))
                    {
                        Assert.That(
                            (int)corrected.GetType().GetProperty("Count")!.GetValue(corrected)! == 0,
                            "legacy derived cache rejected for " + kind
                        );
                        Call(corrected, "Write", Cell(kind, key, 300f));
                    }

                    Assert.That(
                        Array.Exists(
                            Directory.GetFiles(directory, Path.GetFileName(CachePath(directory, kind, 1)) + ".bad-*"),
                            file => File.ReadAllBytes(file).SequenceEqual(oldBytes)
                        ),
                        "FarLands set the legacy cache aside for " + kind
                    );

                    using (IDisposable reopened = OpenCache(directory, kind, 1))
                    {
                        Assert.That(
                            Value(kind, Read(reopened, key)) == 200f,
                            "corrected cache reused after restart for " + kind
                        );
                        Call(reopened, "Write", Cell(kind, key, -20f));
                    }

                    using (IDisposable updated = OpenCache(directory, kind, 1))
                        Assert.That(Value(kind, Read(updated, key)) == -20f, "later update persists for " + kind);

                    Assert.That(
                        File.ReadAllBytes(otherPath).SequenceEqual(unrelated),
                        "another world's cache retained for " + kind
                    );
                    FarLandsTerrainPatch.Group.Reset();
                    using (IDisposable restored = OpenCache(directory, kind, 1))
                        Assert.That(
                            (int)restored.GetType().GetProperty("Count")!.GetValue(restored)! == 0,
                            "FarLands identity rejects corrected caches after removal for " + kind
                        );
                }
            })
        );

    private static void CacheLimitChanges() =>
        WithWorldIdentity(() =>
            Sandbox(directory =>
            {
                object positive = Activator.CreateInstance(Type("TileKey"), 0, 0, 0)!;
                object negative = Activator.CreateInstance(Type("TileKey"), 0, 1, 0)!;
                foreach (string kind in new[] { "buildings", "farlands", "forest" })
                {
                    SetLimits(-200f, 200f);
                    Install(unlimited);
                    string otherPath = CachePath(directory, kind, 2);
                    using (IDisposable other = OpenCache(directory, kind, 2))
                        Call(other, "Write", Cell(kind, positive, 3f));

                    byte[] unrelated = File.ReadAllBytes(otherPath);
                    foreach (
                        (float lower, float upper) in new[]
                        {
                            (-200f, 200f),
                            (-20.5f, 200f),
                            (-20.5f, 33.25f),
                            (-200f, 200f),
                        }
                    )
                    {
                        FarLandsTerrainPatch.Group.Reset();
                        SetLimits(lower, upper);
                        Install(unlimited);

                        using (IDisposable changed = OpenCache(directory, kind, 1))
                        {
                            Assert.That(
                                (int)changed.GetType().GetProperty("Count")!.GetValue(changed)! == 0,
                                "changed limits reject stale " + kind
                            );
                            Call(changed, "Write", Cell(kind, positive, 300f));
                            Call(changed, "Write", Cell(kind, negative, -300f));
                        }

                        FarLandsTerrainPatch.Group.Reset();
                        Install(unlimited);

                        using (IDisposable reopened = OpenCache(directory, kind, 1))
                        {
                            Assert.That(
                                Value(kind, Read(reopened, positive)) == upper,
                                "reopened positive edit follows " + kind + " limit " + upper
                            );
                            Assert.That(
                                Value(kind, Read(reopened, negative)) == lower,
                                "reopened negative edit follows " + kind + " limit " + lower
                            );
                        }

                        Assert.That(
                            File.ReadAllBytes(otherPath).SequenceEqual(unrelated),
                            "changed limits retain another world's " + kind
                        );
                    }
                }
            })
        );

    private static string CachePath(string directory, string kind, long world)
    {
        MethodInfo name = AccessTools.Method(Type("TileStore"), kind == "buildings" ? "WorldFileName" : "FileName");
        object[] args = kind == "buildings" ? [world, kind] : [42, 1, "1.0.21", world, kind];
        return Path.Combine(directory, (string)name.Invoke(null, args)!);
    }

    private static IDisposable OpenCache(string directory, string kind, long world)
    {
        string parent = kind switch
        {
            "buildings" => "FarBuildings+<>c__DisplayClass85_1",
            "farlands" => "FarTerrain+<>c__DisplayClass69_0",
            _ => "FarForest+<>c__DisplayClass60_1",
        };

        object closure = Activator.CreateInstance(Type(parent))!;

        if (kind == "forest")
            Set(closure, "CS$<>8__locals1", Activator.CreateInstance(Type("FarForest+<>c__DisplayClass60_0"))!);

        Set(closure, "path", CachePath(directory, kind, world));
        Set(closure, "identity", kind + "|u" + world.ToString("x16"));
        Set(closure, "seed", 42);
        Set(closure, "uid", world);

        if (kind != "buildings")
        {
            Set(closure, "epoch", 17);
            Set(closure, "radius", 100f);
        }

        string ctorMethod = kind switch
        {
            "buildings" => "<.ctor>b__4",
            "farlands" => "<.ctor>b__1",
            _ => "<.ctor>b__3",
        };

        return (IDisposable)Call(closure, ctorMethod);
    }

    private static object Cell(string kind, object key, float saved)
    {
        int zoneX = (int)Get(key, "X") * 8;
        int zoneZ = (int)Get(key, "Z") * 8;
        object edit = Parse(farLands!, Saved(saved, 0f), zoneX, zoneZ);
        float value = ((float[])Get(edit, "Delta"))[0];

        if (kind == "buildings")
        {
            var pieces = Array.CreateInstance(Type("PlacedPiece"), 0);
            object zone = Activator.CreateInstance(Type("ZoneBuildings"), zoneX, zoneZ, 123u, pieces, edit)!;
            var zones = Array.CreateInstance(Type("ZoneBuildings"), 1);
            zones.SetValue(zone, 0);
            return Call(AccessTools.Method(Type("BuildingCell"), "Empty").Invoke(null, [key])!, "With", zones);
        }

        if (kind == "farlands")
        {
            float[] heights = new float[4225];
            heights[0] = value;
            return Activator.CreateInstance(
                Type("TerrainTile"),
                key,
                heights,
                new float[12675],
                new uint[4225],
                new uint[4225],
                0u
            )!;
        }

        object tree = Activator.CreateInstance(Type("TreeInstance"))!;
        Set(tree, "Y", value);
        var trees = Array.CreateInstance(Type("TreeInstance"), 1);
        trees.SetValue(tree, 0);
        return Activator.CreateInstance(Type("ForestCell"), key, trees, 1UL, 0u)!;
    }

    private static float Value(string kind, object cell)
    {
        if (kind == "farlands")
            return ((float[])Get(cell, "Heights"))[0];

        if (kind == "forest")
            return (float)Get(((Array)Get(cell, "Trees")).GetValue(0)!, "Y");

        object edit = ((IEnumerable)cell.GetType().GetProperty("Edits")!.GetValue(cell)!).Cast<object>().Single();
        return ((float[])Get(edit, "Delta"))[0];
    }

    private static object Read(IDisposable store, object key)
    {
        object?[] args = [key, null];
        Assert.That(
            (bool)AccessTools.Method(store.GetType(), "TryRead").Invoke(store, args)!,
            "stored record is readable"
        );
        return args[1]!;
    }

    private static void WithWorldIdentity(Action action)
    {
        Type world = Type("WorldIdentity");
        string[] names = ["s_epoch", "s_radius", "s_print"];
        object[] before = names.Select(name => AccessTools.Field(world, name).GetValue(null)!).ToArray();
        try
        {
            // Pre-seed sampler state so we don't need a real world generator
            AccessTools.Field(world, names[0]).SetValue(null, 17);
            AccessTools.Field(world, names[1]).SetValue(null, 100f);
            AccessTools.Field(world, names[2]).SetValue(null, 123u);
            action();
        }
        finally
        {
            for (int i = 0; i < names.Length; i++)
                AccessTools.Field(world, names[i]).SetValue(null, before[i]);
        }
    }

    private static string WorldIdentity() =>
        (string)AccessTools.Method(Type("WorldIdentity"), "Of").Invoke(null, [null, null, 17, 100f])!;

    private static void WithLimits(float lower, float upper, Action action)
    {
        _ = RequireFarLands();
        Assembly limiter = RequireLimiter();

        Sandbox(directory =>
        {
            Guard.Build(limiter, "F7C2C869CA3CAE30309D657984197B700C9E541C6C18D264AE8E422A9969D4A9");
            Type main = limiter.GetType("Digitalroot.HeightmapUnlimitedJvL.Main", true)!;
            FieldInfo min = AccessTools.Field(main, "MinHeight");
            FieldInfo max = AccessTools.Field(main, "MaxHeight");
            object? oldMin = min.GetValue(null);
            object? oldMax = max.GetValue(null);
            var config = new ConfigFile(Path.Combine(directory, "limits.cfg"), false);
            try
            {
                min.SetValue(null, config.Bind("General", "Min Height", lower));
                max.SetValue(null, config.Bind("General", "Max Height", upper));
                Type patch = limiter.GetType("Digitalroot.HeightmapUnlimitedJvL.Patch+PatchTerrainComp", true)!;
                new Harmony(LimiterFixture).Patch(
                    AccessTools.Method(typeof(TerrainComp), "ApplyToHeightmap"),
                    transpiler: new HarmonyMethod(AccessTools.Method(patch, "TerrainCompApplyToHeightmapTranspiler"))
                );
                action();
            }
            finally
            {
                new Harmony(LimiterFixture).UnpatchSelf();
                min.SetValue(null, oldMin);
                max.SetValue(null, oldMax);
            }
        });
    }

    private static void SetLimits(float lower, float upper)
    {
        Type main = RequireLimiter().GetType("Digitalroot.HeightmapUnlimitedJvL.Main", true)!;
        ((ConfigEntry<float>)AccessTools.Field(main, "MinHeight").GetValue(null)!).Value = lower;
        ((ConfigEntry<float>)AccessTools.Field(main, "MaxHeight").GetValue(null)!).Value = upper;
    }

    private static void GameHeightApplication(float lower, float upper)
    {
        foreach (
            (float level, float smooth) in new[]
            {
                (-300f, 0f),
                (-200f, 0f),
                (-20f, 0f),
                (-8f, 0f),
                (-3f, 0f),
                (0f, 0f),
                (3f, 0f),
                (8f, 0f),
                (7.5f, 0.75f),
                (20f, 0f),
                (200f, 0f),
                (300f, 0f),
                (200f, -180f),
                (-200f, 180f),
            }
        )
        {
            foreach (float basis in new[] { 0f, 64f })
            {
                object terrain = FormatterServices.GetUninitializedObject(typeof(TerrainComp));
                Set(terrain, "m_initialized", true);
                Set(terrain, "m_width", 64);
                float[] levels = new float[4225];
                float[] smoothing = new float[4225];
                levels[0] = level;
                smoothing[0] = smooth;
                Set(terrain, "m_levelDelta", levels);
                Set(terrain, "m_smoothDelta", smoothing);
                Set(terrain, "m_modifiedPaint", new bool[4225]);
                float[] baseline = Enumerable.Repeat(basis, 4225).ToArray();
                var heights = new List<float>(baseline);
                Call(terrain, "ApplyToHeightmap", null, heights, baseline, new float[4225], null);
                Assert.That(
                    heights[0] == basis + Math.Max(lower, Math.Min(upper, level + smooth)),
                    "game applies effective terrain limits " + level
                );
                Assert.That(
                    ((float[])Get(Parse(farLands!, Saved(level, smooth)), "Delta"))[0] == heights[0] - basis,
                    "decoder agrees with game for " + level
                );
                Assert.That(heights[1] == basis, "unmodified game height retained");
            }
        }
    }

    private static IEnumerable<CodeInstruction> ChangedLimits(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (
                instruction.operand is MethodInfo method
                && method.DeclaringType?.FullName == "Digitalroot.HeightmapUnlimitedJvL.Main"
                && method.Name == "Max"
            )
            {
                instruction.opcode = EmitOpCodes.Ldc_R4;
                instruction.operand = 7f;
            }

            yield return instruction;
        }
    }

    private static IEnumerable<CodeInstruction> ChangedCache(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Is(EmitOpCodes.Ldstr, "buildings"))
                instruction.operand = "changed";

            yield return instruction;
        }
    }

    private static int midDecodeCalls;

    private static void ShrinkLimitsAfterFirstVertex()
    {
        if (++midDecodeCalls == 1)
            SetLimits(-50f, 50f);
    }

    private static int DeltaCallIndex(ILContext il)
    {
        for (int i = 0; i < il.Instrs.Count; i++)
        {
            if (
                il.Instrs[i].OpCode == CecilOpCodes.Call
                && il.Instrs[i].Operand is MethodReference method
                && method.Name == "Delta"
            )
                return i;
        }

        return -1;
    }

    private static void DuplicateLocal(ILContext il)
    {
        int site = DeltaCallIndex(il);
        il.Instrs[site - 2].OpCode = il.Instrs[site - 1].OpCode;
        il.Instrs[site - 2].Operand = il.Instrs[site - 1].Operand;
    }

    private static void SplitStore(ILContext il)
    {
        int site = DeltaCallIndex(il);
        var cursor = new ILCursor(il);
        _ = cursor.Goto(site + 1, MoveType.Before);
        _ = cursor.Emit(CecilOpCodes.Nop);
    }

    private static void DuplicateDelta(ILContext il)
    {
        int site = DeltaCallIndex(il);
        var deltaRef = (MethodReference)il.Instrs[site].Operand;
        var cursor = new ILCursor(il);
        _ = cursor.Goto(0, MoveType.Before);
        _ = cursor.Emit(CecilOpCodes.Ldc_R4, 0f);
        _ = cursor.Emit(CecilOpCodes.Ldc_R4, 0f);
        _ = cursor.Emit(CecilOpCodes.Call, deltaRef);
        _ = cursor.Emit(CecilOpCodes.Pop);
    }

    private static void BranchToStore(ILContext il)
    {
        int site = DeltaCallIndex(il);
        Instruction store = il.Instrs[site + 1];
        var cursor = new ILCursor(il);
        _ = cursor.Goto(store, MoveType.Before);
        _ = cursor.Emit(CecilOpCodes.Br, store);
    }

    private static Type Type(string name) => RequireFarLands().GetType("FarLands." + name, true)!;

    private static object Get(object instance, string name) =>
        AccessTools.Field(instance.GetType(), name).GetValue(instance)!;

    private static void Set(object instance, string name, object value) =>
        AccessTools.Field(instance.GetType(), name).SetValue(instance, value);

    private static object Call(object instance, string method, params object?[] args) =>
        AccessTools.Method(instance.GetType(), method).Invoke(instance, args)!;

    private static void Sandbox(Action<string> action)
    {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox"));
        string directory = Path.GetFullPath(Path.Combine(root, "FarLands-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(directory);

        try
        {
            action(directory);
        }
        finally
        {
            Assert.That(
                directory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "isolated cache path"
            );
            Directory.Delete(directory, true);
        }
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (TargetInvocationException exception) when (exception.InnerException is T)
        {
            return;
        }
        catch (T)
        {
            return;
        }

        Assert.Fail("Expected " + typeof(T).Name);
    }

    private static byte[] Saved(float level, float smooth, int heights = 4225, int paints = 4225)
    {
        using (var bytes = new MemoryStream())
        {
            using (var gzip = new GZipStream(bytes, CompressionLevel.Optimal, true))
            using (var writer = new BinaryWriter(gzip))
            {
                writer.Write(1);
                writer.Write(17);

                for (int i = 0; i < 4; i++)
                    writer.Write(0f);

                writer.Write(heights);

                for (int i = 0; i < heights; i++)
                {
                    writer.Write(i == 0);

                    if (i == 0)
                    {
                        writer.Write(level);
                        writer.Write(smooth);
                    }
                }

                writer.Write(paints);

                for (int i = 0; i < paints; i++)
                    writer.Write(false);
            }

            return bytes.ToArray();
        }
    }

    private static byte[] SavedPair(float first, float second)
    {
        using (var bytes = new MemoryStream())
        {
            using (var gzip = new GZipStream(bytes, CompressionLevel.Optimal, true))
            using (var writer = new BinaryWriter(gzip))
            {
                writer.Write(1);
                writer.Write(17);

                for (int i = 0; i < 4; i++)
                    writer.Write(0f);

                writer.Write(4225);

                for (int i = 0; i < 4225; i++)
                {
                    bool present = i is 0 or 1;
                    writer.Write(present);

                    if (present)
                    {
                        writer.Write(i == 0 ? first : second);
                        writer.Write(0f);
                    }
                }

                writer.Write(4225);

                for (int i = 0; i < 4225; i++)
                    writer.Write(false);
            }

            return bytes.ToArray();
        }
    }

    private static byte[] TruncatedSaved()
    {
        using (var bytes = new MemoryStream())
        {
            using (var gzip = new GZipStream(bytes, CompressionLevel.Optimal, true))
            using (var writer = new BinaryWriter(gzip))
            {
                writer.Write(1);
                writer.Write(17);

                for (int i = 0; i < 4; i++)
                    writer.Write(0f);

                writer.Write(4225);
                writer.Write(true);
            }

            return bytes.ToArray();
        }
    }
}
