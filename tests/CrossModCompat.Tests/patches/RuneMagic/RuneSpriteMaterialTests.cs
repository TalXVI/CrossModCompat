using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using static Fakes;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class RuneSpriteMaterialTests
{
    private const string Owner = "CrossModCompat.RuneMagic.SpriteMaterials";
    private const string Fixture = "Tests.RuneSpriteMaterials";

    private static readonly MethodInfo getMaterial = AccessTools.PropertyGetter(
        typeof(Renderer),
        nameof(Renderer.material)
    );

    private static readonly Dictionary<Component, GameObject> objects = [];
    private static readonly Dictionary<GameObject, List<Component>> attached = [];
    private static readonly Dictionary<GameObject, GameObject> parents = [];
    private static readonly Dictionary<Renderer, Material> assigned = [];
    private static readonly HashSet<Renderer> owning = [];
    private static readonly Dictionary<Material, Dictionary<string, Color>> colors = [];
    private static readonly Dictionary<Material, Dictionary<string, float>> floats = [];

    private static readonly Dictionary<string, float> config = new Dictionary<string, float>
    {
        ["SpriteFadeInOutMaxOpacity"] = 0.8f,
        ["SpriteFadeInOutMinIntensity"] = -3f,
    };

    private static readonly List<Object> destroyed = [];
    private static readonly List<(Object Target, string Name, Color Value)> writes = [];
    private static int clones;
    private readonly Harmony fixture = new Harmony(Fixture);
    private Assembly? runeMagic;
    private Type fade = null!;
    private MethodInfo awake = null!;
    private MethodInfo update = null!;
    private FieldInfo spriteField = null!;
    private FieldInfo textField = null!;

    private sealed class Rune
    {
        internal GameObject Root = null!;
        internal MonoBehaviour Fade = null!;
        internal Renderer Renderer = null!;
        internal Material Prefab = null!;
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        runeMagic = Program.Load("RuneMagic.dll");
        if (runeMagic == null)
            return;

        fade = runeMagic.GetType("ValheimMod.Monobehaviours.SpriteFadeInOut", true)!;
        awake = AccessTools.DeclaredMethod(fade, "Awake");
        update = AccessTools.DeclaredMethod(fade, "Update");
        spriteField = AccessTools.DeclaredField(fade, "sprite");
        textField = AccessTools.DeclaredField(fade, "text");
        Hook(
            fixture,
            AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject)),
            nameof(GameObjectOf)
        );
        Hook(fixture, AccessTools.Method(typeof(GameObject), "GetComponentsInternal"), nameof(Components));
        Hook(
            fixture,
            AccessTools.Method(typeof(GameObject), nameof(GameObject.AddComponent), [typeof(Type)]),
            nameof(Add)
        );
        Hook(fixture, getMaterial, nameof(MaterialOf));
        Hook(fixture, AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.sharedMaterial)), nameof(SharedOf));
        Hook(
            fixture,
            AccessTools.Method(typeof(Material), nameof(Material.GetColor), [typeof(string)]),
            nameof(GetColor)
        );
        Hook(
            fixture,
            AccessTools.Method(typeof(Material), nameof(Material.SetColor), [typeof(string), typeof(Color)]),
            nameof(SetColor)
        );
        Hook(
            fixture,
            AccessTools.Method(typeof(Material), nameof(Material.GetFloat), [typeof(string)]),
            nameof(GetFloat)
        );
        Hook(
            fixture,
            AccessTools.Method(
                runeMagic.GetType("ValheimMod.Setup.ConfigLoader", true),
                "getFloat",
                [typeof(string), typeof(bool)]
            ),
            nameof(Config)
        );
        Hook(fixture, AccessTools.Method(typeof(Object), nameof(Object.Destroy), [typeof(Object)]), nameof(Destroy));
        Hook(fixture, AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime)), nameof(Delta));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => fixture.UnpatchSelf();

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown()
    {
        Cleanup();
        Reset();
    }

    [Test]
    public void RejectsUnsupportedBuild()
    {
        var errors = new List<string>();
        RuneIceInstallationTests.Install(typeof(RuneSpriteMaterialTests).Assembly, [], errors);
        Assert.That(
            errors.Count(e =>
                e.StartsWith("RuneMagic.SpriteMaterials: NOT APPLIED") && e.Contains("Re-audit required.")
            ) == 1,
            "unknown RuneMagic build was not rejected: " + string.Join("\n", errors)
        );
        Assert.That(!Harmony.HasAnyPatches(Owner), "unsupported build installed a sprite material hook");
    }

    [Test]
    public void RejectsChangedAwakeAndReportsLostOnce()
    {
        RequireRuneMagic();
        var errors = new List<string>();
        RuneIceInstallationTests.Install(runeMagic, [], errors);
        List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(awake);
        int site = original.FindIndex(i => i.Calls(getMaterial));
        var twice = original.ToList();

        twice.InsertRange(
            site + 1,
            new[]
            {
                new CodeInstruction(OpCodes.Pop),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, spriteField),
                new CodeInstruction(OpCodes.Callvirt, getMaterial),
            }
        );

        var receiver = original.Select(i => new CodeInstruction(i)).ToList();
        receiver[site - 1].operand = textField;

        foreach (List<CodeInstruction> changed in new[] { twice, receiver })
        {
            RuneSpritePatch.Group.State = spriteField;
            var result = RuneSpritePatch.Rewrite(changed, awake).ToList();
            Assert.That(
                result.Count == changed.Count
                    && result.Zip(changed, (a, b) => a.opcode == b.opcode && Equals(a.operand, b.operand)).All(x => x),
                "a changed Awake keeps the incoming IL"
            );
        }

        Assert.That(
            errors.Count(e => e.StartsWith("RuneMagic.SpriteMaterials: NO LONGER APPLIED")) == 1,
            "lost rewrite reported once: " + string.Join("\n", errors)
        );
    }

    [Test]
    public void PatchedSpritesDestroyOnlyOwnInstance()
    {
        RequireRuneMagic();
        (string, string, Color)[] expected = RuneMagic();
        RuneIceInstallationTests.Install(runeMagic, [], []);
        Rune sprite = Spawn(child: true);
        Emit(sprite);
        Material instance = assigned[sprite.Renderer];
        // An inactive child never gets OnDestroy
        Assert.That(
            attached[sprite.Root].OfType<RuneSpriteMaterial>().Count() == 1,
            "the cleanup sits on the object RuneMagic destroys"
        );
        Live(sprite);
        Assert.That(clones == 1, "the sprite creates one material instance");
        Assert.That(
            destroyed.Count(o => o == instance) == 1 && !Alive(instance),
            "the sprite's instance is destroyed exactly once"
        );
        Assert.That(!destroyed.Contains(sprite.Prefab) && Alive(sprite.Prefab), "the prefab material survives");
        Assert.That(Writes(sprite).SequenceEqual(expected), "colors, emission, and fading match RuneMagic's writes");
    }

    [Test]
    public void LeavesOwnedMaterialsAlone()
    {
        RequireRuneMagic();
        RuneIceInstallationTests.Install(runeMagic, [], []);
        Rune owned = Spawn();
        Material own = Fake<Material>();
        colors[own] = new Dictionary<string, Color>(colors[owned.Prefab]);
        floats[own] = new Dictionary<string, float>(floats[owned.Prefab]);
        assigned[owned.Renderer] = own;
        owning.Add(owned.Renderer);
        Emit(owned);
        Live(owned);
        Assert.That(
            clones == 0 && Alive(own) && !destroyed.Contains(own),
            "a material the renderer already owned is not taken"
        );
    }

    private static Rune Spawn(bool child = false)
    {
        var rune = new Rune { Root = Fake<GameObject>() };
        attached[rune.Root] = [];

        GameObject host = rune.Root;
        if (child)
        {
            host = Fake<GameObject>();
            attached[host] = [];
            parents[host] = rune.Root;
        }

        SpriteRenderer renderer = Fake<SpriteRenderer>();
        Attach(renderer, host);
        Material prefab = Fake<Material>();

        colors[prefab] = new Dictionary<string, Color>
        {
            ["_EmissionColor"] = new Color(0f, 0.5098f, 1f) * 4f,
            ["_Color"] = Color.black,
        };

        floats[prefab] = new Dictionary<string, float> { ["_Mode"] = 1f };
        assigned[renderer] = prefab;
        rune.Renderer = renderer;
        rune.Prefab = prefab;
        return rune;
    }

    private void Emit(Rune rune)
    {
        // HomingSpawner adds the component (running Awake) before setting its timing fields
        rune.Fade = (MonoBehaviour)Fake(fade);
        Attach(rune.Fade, rune.Root);
        awake.Invoke(rune.Fade, null);

        foreach ((string field, float value) in new[] { ("lifeTime", 2f), ("fadeInTime", 1f), ("fadeOutTime", 1f) })
            AccessTools.DeclaredField(fade, field).SetValue(rune.Fade, value);
    }

    private void Live(Rune rune)
    {
        for (int frame = 0; frame < 8 && Alive(rune.Root); frame++)
            update.Invoke(rune.Fade, null);

        Assert.That(!Alive(rune.Root), "RuneMagic destroys the sprite after its lifetime");
    }

    private static (string, string, Color)[] Writes(Rune rune) =>
        writes.Select(w => (w.Target == rune.Prefab ? "prefab" : "instance", w.Name, w.Value)).ToArray();

    private (string, string, Color)[] RuneMagic()
    {
        Rune sprite = Spawn();
        Emit(sprite);
        Live(sprite);
        (string, string, Color)[] result = Writes(sprite);
        Reset();
        return result;
    }

    private void RequireRuneMagic()
    {
        if (runeMagic == null)
            Assert.Ignore("RuneMagic.dll is not installed in PROFILE_PATH.");
    }

    private static void Cleanup() => Program.ResetGroups();

    private static void Reset()
    {
        objects.Clear();
        attached.Clear();
        parents.Clear();
        assigned.Clear();
        owning.Clear();
        colors.Clear();
        floats.Clear();
        destroyed.Clear();
        writes.Clear();
        clones = 0;
    }

    private static bool Alive(Object value) => (IntPtr)Fakes.Pointer.GetValue(value) != IntPtr.Zero;

    private static void Attach(Component component, GameObject target)
    {
        objects[component] = target;
        attached[target].Add(component);
    }

    private static bool Under(GameObject candidate, GameObject root)
    {
        for (
            GameObject? current = candidate;
            current != null;
            current = parents.TryGetValue(current, out GameObject? parent) ? parent : null
        )
        {
            if (ReferenceEquals(current, root))
                return true;
        }

        return false;
    }

    private static void Hook(Harmony harmony, MethodInfo target, string prefix) =>
        harmony.Patch(
            target,
            prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(RuneSpriteMaterialTests), prefix))
        );

    private static bool GameObjectOf(Component __instance, ref GameObject __result)
    {
        __result = objects[__instance];
        return false;
    }

    private static bool Components(GameObject __instance, Type type, bool recursive, ref Array __result)
    {
        Component[] found = attached
            .Where(p => recursive ? Under(p.Key, __instance) : ReferenceEquals(p.Key, __instance))
            .SelectMany(p => p.Value)
            .Where(type.IsInstanceOfType)
            .ToArray();

        __result = Array.CreateInstance(type, found.Length);
        Array.Copy(found, __result, found.Length);
        return false;
    }

    private static bool Add(GameObject __instance, Type componentType, ref Component __result)
    {
        __result = (Component)Fake(componentType);
        Attach(__result, __instance);
        return false;
    }

    // Mimics Unity: return existing instance, or clone sharedMaterial once
    private static bool MaterialOf(Renderer __instance, ref Material __result)
    {
        if (owning.Add(__instance))
        {
            Material shared = assigned[__instance];
            Material clone = Fake<Material>();
            colors[clone] = new Dictionary<string, Color>(colors[shared]);
            floats[clone] = new Dictionary<string, float>(floats[shared]);
            assigned[__instance] = clone;
            clones++;
        }

        __result = assigned[__instance];
        return false;
    }

    private static bool SharedOf(Renderer __instance, ref Material __result)
    {
        __result = assigned[__instance];
        return false;
    }

    private static bool GetColor(Material __instance, string name, ref Color __result)
    {
        __result = colors[__instance][name];
        return false;
    }

    private static bool SetColor(Material __instance, string name, Color value)
    {
        writes.Add((__instance, name, value));
        colors[__instance][name] = value;
        return false;
    }

    private static bool GetFloat(Material __instance, string name, ref float __result)
    {
        __result = floats[__instance][name];
        return false;
    }

    private static bool Config(string key, ref float __result)
    {
        __result = config[key];
        return false;
    }

    private static bool Delta(ref float __result)
    {
        __result = 0.5f;
        return false;
    }

    // Run OnDestroy on the whole hierarchy then mark everything dead
    private static bool Destroy(Object obj)
    {
        destroyed.Add(obj);

        if (obj is GameObject root)
        {
            GameObject[] hierarchy = attached.Keys.Where(g => Under(g, root)).ToArray();
            foreach (Component component in hierarchy.SelectMany(g => attached[g]).ToArray())
                AccessTools.DeclaredMethod(component.GetType(), "OnDestroy")?.Invoke(component, null);

            foreach (GameObject target in hierarchy)
            {
                foreach (Component component in attached[target])
                    Fakes.Pointer.SetValue(component, IntPtr.Zero);

                Fakes.Pointer.SetValue(target, IntPtr.Zero);
            }
        }
        else
        {
            Fakes.Pointer.SetValue(obj, IntPtr.Zero);
        }

        return false;
    }
}
