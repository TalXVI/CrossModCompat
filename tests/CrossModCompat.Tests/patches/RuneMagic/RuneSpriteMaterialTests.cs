using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

[TestFixture]
public sealed class RuneSpriteMaterialTests
{
    private const string Owner = "CrossModCompat.RuneMagic.SpriteMaterials";
    private const string Fixture = "Tests.RuneSpriteMaterials";
    private static readonly FieldInfo pointer = AccessTools.Field(typeof(Object), "m_CachedPtr");

    private static readonly Type textMesh = Type.GetType(
        "UnityEngine.TextMesh, UnityEngine.TextRenderingModule",
        true
    )!;

    private static readonly Dictionary<Component, GameObject> objects = [];
    private static readonly Dictionary<GameObject, List<Component>> attached = [];
    private static readonly Dictionary<GameObject, GameObject> parents = [];
    private static readonly Dictionary<Renderer, Material> assigned = [];
    private static readonly HashSet<Renderer> owning = [];
    private static readonly Dictionary<Material, Dictionary<string, Color>> colors = [];
    private static readonly Dictionary<Material, Dictionary<string, float>> floats = [];
    private static readonly Dictionary<Component, Color> textColors = [];

    private static readonly Dictionary<string, float> config = new Dictionary<string, float>
    {
        ["SpriteFadeInOutMaxOpacity"] = 0.8f,
        ["SpriteFadeInOutMinIntensity"] = -3f,
    };

    private static readonly List<Object> destroyed = [];
    private static readonly List<(Object Target, string Name, Color Value)> writes = [];
    private static int clones;
    private static int id = 70000;
    private RuneLab? lab;

    private sealed class Rune
    {
        internal GameObject Root = null!;
        internal MonoBehaviour Fade = null!;
        internal Renderer? Renderer;
        internal Material? Prefab;
        internal Component? Text;
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        string? path = Directory
            .GetFiles(Path.Combine(Program.Profile, "BepInEx/plugins"), "RuneMagic.dll", SearchOption.AllDirectories)
            .SingleOrDefault();

        if (path == null)
            return;

        lab = new RuneLab(path);
        Hook(
            lab.fixture,
            AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject)),
            nameof(GameObjectOf)
        );
        Hook(lab.fixture, AccessTools.Method(typeof(GameObject), "GetComponentsInternal"), nameof(Components));
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(GameObject), nameof(GameObject.AddComponent), [typeof(Type)]),
            nameof(Add)
        );
        Hook(lab.fixture, lab.getMaterial, nameof(MaterialOf));
        Hook(
            lab.fixture,
            AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.sharedMaterial)),
            nameof(SharedOf)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(Material), nameof(Material.GetColor), [typeof(string)]),
            nameof(GetColor)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(Material), nameof(Material.SetColor), [typeof(string), typeof(Color)]),
            nameof(SetColor)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(Material), nameof(Material.GetFloat), [typeof(string)]),
            nameof(GetFloat)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(
                lab.fade.Assembly.GetType("ValheimMod.Setup.ConfigLoader", true),
                "getFloat",
                [typeof(string), typeof(bool)]
            ),
            nameof(Config)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(Object), nameof(Object.Destroy), [typeof(Object)]),
            nameof(Destroy)
        );
        Hook(
            lab.fixture,
            AccessTools.Method(typeof(Object), nameof(Object.Destroy), [typeof(Object), typeof(float)]),
            nameof(Destroy)
        );
        Hook(lab.fixture, AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime)), nameof(Delta));
        Hook(lab.fixture, AccessTools.PropertyGetter(textMesh, "color"), nameof(TextColor));
        Hook(lab.fixture, AccessTools.PropertySetter(textMesh, "color"), nameof(SetTextColor));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        lab?.fixture.UnpatchSelf();
        Reset();
        Cleanup();
    }

    [SetUp]
    public void SetUp() => Cleanup();

    [TearDown]
    public void TearDown()
    {
        Cleanup();
        Reset();
    }

    [Test]
    public void InactiveWithoutRuneMagicAndRejectsUnsupportedBuild()
    {
        var messages = new List<string>();
        var errors = new List<string>();
        Install(null, messages, errors);
        Assert.That(
            errors.Count == 0
                && messages.Contains("RuneMagic.SpriteMaterials: RuneMagic absent; inactive.")
                && !Harmony.HasAnyPatches(Owner),
            "absent RuneMagic: " + string.Join("\n", errors)
        );
        Install(typeof(RuneSpriteMaterialTests).Assembly, messages, errors);
        Assert.That(
            errors.Count(e =>
                e.StartsWith("RuneMagic.SpriteMaterials: NOT APPLIED") && e.Contains("Re-audit required.")
            ) == 1,
            "unknown RuneMagic build was not rejected: " + string.Join("\n", errors)
        );
        Assert.That(!Harmony.HasAnyPatches(Owner), "unsupported build installed a sprite material hook");
    }

    [Test]
    public void ApplyOnceOnEachSupportedRole() => RequireLab().ApplyOnceOnEachSupportedRole();

    [Test]
    public void RewritePassesOnlySpriteOwnerToMaterialRead() =>
        RequireLab().RewritePassesOnlySpriteOwnerToMaterialRead();

    [Test]
    public void RejectsChangedAwakeAndReportsLostOnce() => RequireLab().RejectsChangedAwakeAndReportsLostOnce();

    [TestCase(1f)]
    [TestCase(2f)]
    public void PatchedSpritesDestroyOnlyOwnInstance(float mode) =>
        RequireLab().PatchedSpritesDestroyOnlyOwnInstance(mode);

    [Test]
    public void ReleasedWhenSpriteDestroyedEarly() => RequireLab().ReleasedWhenSpriteDestroyedEarly();

    [Test]
    public void LeavesTextRunesAndOwnedMaterialsAlone() => RequireLab().LeavesTextRunesAndOwnedMaterialsAlone();

    private RuneLab RequireLab()
    {
        if (lab == null)
            Assert.Ignore("RuneMagic.dll is not installed in PROFILE_PATH.");

        return lab!;
    }

    private static void Install(Assembly? runeMagic, List<string> messages, List<string> errors)
    {
        CompatibilityInstaller.Install(
            g => g == "hyleanlegend.RuneMagic" ? runeMagic : null,
            messages.Add,
            _ => { },
            errors.Add
        );
        CompatibilityInstaller.Verify();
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
        textColors.Clear();
        destroyed.Clear();
        writes.Clear();
        clones = 0;
    }

    private static object Fake(Type type)
    {
        object value = FormatterServices.GetUninitializedObject(type);
        pointer.SetValue(value, new IntPtr(++id));
        return value;
    }

    private static T Fake<T>()
        where T : Object => (T)Fake(typeof(T));

    private static bool Alive(Object value) => (IntPtr)pointer.GetValue(value) != IntPtr.Zero;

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

    private static bool TextColor(Component __instance, ref Color __result)
    {
        __result = textColors[__instance];
        return false;
    }

    private static bool SetTextColor(Component __instance, Color value)
    {
        writes.Add((__instance, "color", value));
        textColors[__instance] = value;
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
                    pointer.SetValue(component, IntPtr.Zero);

                pointer.SetValue(target, IntPtr.Zero);
            }
        }
        else
        {
            pointer.SetValue(obj, IntPtr.Zero);
        }

        return false;
    }

    private sealed class RuneLab
    {
        internal readonly Assembly runeMagic;
        internal readonly Type fade;
        internal readonly MethodInfo awake;
        internal readonly MethodInfo update;
        internal readonly MethodInfo getMaterial;
        internal readonly MethodInfo hook;
        internal readonly FieldInfo spriteField;
        internal readonly FieldInfo textField;
        internal readonly Harmony fixture = new Harmony(Fixture);

        internal RuneLab(string path)
        {
            runeMagic = Assembly.LoadFrom(path);
            fade = runeMagic.GetType("ValheimMod.Monobehaviours.SpriteFadeInOut", true)!;
            awake = AccessTools.DeclaredMethod(fade, "Awake");
            update = AccessTools.DeclaredMethod(fade, "Update");
            getMaterial = AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.material));
            hook = AccessTools.DeclaredMethod(typeof(RuneSpritePatch), "Instance");
            spriteField = AccessTools.DeclaredField(fade, "sprite");
            textField = AccessTools.DeclaredField(fade, "text");
        }

        private Rune Spawn(float mode, bool child = false, bool text = false)
        {
            var rune = new Rune { Root = Fake<GameObject>() };
            attached[rune.Root] = [];

            if (text)
            {
                rune.Text = (Component)Fake(textMesh);
                Attach(rune.Text, rune.Root);
                textColors[rune.Text] = new Color(0.2f, 0.4f, 0.6f, 1f);
            }
            else
            {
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

                floats[prefab] = new Dictionary<string, float> { ["_Mode"] = mode };
                assigned[renderer] = prefab;
                rune.Renderer = renderer;
                rune.Prefab = prefab;
            }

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

        private (string, string, Color)[] Writes(Rune rune) =>
            writes
                .Select(w =>
                    (
                        w.Target == rune.Prefab
                            ? "prefab"
                            : w.Target switch
                            {
                                Material => "instance",
                                _ => "text",
                            },
                        w.Name,
                        w.Value
                    )
                )
                .ToArray();

        private (string, string, Color)[] RuneMagic(float mode, bool text = false)
        {
            Rune sprite = Spawn(mode, text: text);
            Emit(sprite);
            Live(sprite);
            (string, string, Color)[] result = Writes(sprite);
            Reset();
            return result;
        }

        internal void ApplyOnceOnEachSupportedRole()
        {
            var messages = new List<string>();
            var errors = new List<string>();
            Install(runeMagic, messages, errors);
            Assert.That(errors.Count == 0, string.Join("\n", errors));
            Assert.That(
                Harmony.GetPatchInfo(awake)?.Transpilers.Count(p => p.owner == Owner) == 1,
                "sprite material transpiler missing"
            );
            Assert.That(
                messages.Count(m => m.StartsWith("RuneMagic.SpriteMaterials: APPLIED")) == 1,
                "sprite material verification missing"
            );
            CompatibilityInstaller.Verify();
            Assert.That(
                messages.Count(m => m.StartsWith("RuneMagic.SpriteMaterials: APPLIED")) == 1,
                "verification repeated the sprite material result"
            );
        }

        private List<CodeInstruction> Rewrite(List<CodeInstruction> code)
        {
            RuneSpritePatch.Group.State = spriteField;
            return RuneSpritePatch.Rewrite(code, awake).ToList();
        }

        internal void RewritePassesOnlySpriteOwnerToMaterialRead()
        {
            List<CodeInstruction> original = PatchProcessor.GetOriginalInstructions(awake);
            List<CodeInstruction> result = Rewrite(original);
            int site = original.FindIndex(i => i.Calls(getMaterial));
            Assert.That(site > 0 && result.Count == original.Count + 1, "exactly one instruction added");
            Assert.That(
                ILMatch.Sequence(result, site, ILMatch.Plain(ILMatch.Is(OpCodes.Ldarg_0)), ILMatch.Calls(hook)),
                "material read redirected with its owner"
            );

            for (int i = 0; i < original.Count; i++)
            {
                CodeInstruction before = original[i];
                CodeInstruction after = result[i < site ? i : i + 1];
                Assert.That(
                    before.labels.SequenceEqual(after.labels) && before.blocks.SequenceEqual(after.blocks),
                    "branch and exception targets retained"
                );

                if (i == site)
                    continue;

                Assert.That(
                    before.opcode == after.opcode && Equals(before.operand, after.operand),
                    "instruction " + i + " unchanged"
                );
            }

            Assert.That(original[site].Calls(getMaterial), "incoming IL left unmodified");
        }

        internal void RejectsChangedAwakeAndReportsLostOnce()
        {
            var messages = new List<string>();
            var errors = new List<string>();
            Install(runeMagic, messages, errors);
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
                List<CodeInstruction> result = Rewrite(changed);
                Assert.That(
                    result.Count == changed.Count
                        && result
                            .Zip(changed, (a, b) => a.opcode == b.opcode && Equals(a.operand, b.operand))
                            .All(x => x),
                    "a changed Awake keeps the incoming IL"
                );
            }

            Assert.That(
                errors.Count(e => e.StartsWith("RuneMagic.SpriteMaterials: NO LONGER APPLIED")) == 1,
                "lost rewrite reported once: " + string.Join("\n", errors)
            );
        }

        internal void PatchedSpritesDestroyOnlyOwnInstance(float mode)
        {
            Reset();
            (string, string, Color)[] expected = RuneMagic(mode);
            Install(runeMagic, [], []);
            Reset();
            Rune sprite = Spawn(mode, child: true);
            Emit(sprite);
            Material instance = assigned[sprite.Renderer!];
            Live(sprite);
            Assert.That(clones == 1, "the sprite creates one material instance");
            Assert.That(
                destroyed.Count(o => o == instance) == 1 && !Alive(instance),
                "the sprite's instance is destroyed exactly once"
            );
            Assert.That(!destroyed.Contains(sprite.Prefab!) && Alive(sprite.Prefab!), "the prefab material survives");
            Assert.That(
                Writes(sprite).SequenceEqual(expected),
                "colors, emission, and fading match RuneMagic's writes"
            );
        }

        internal void ReleasedWhenSpriteDestroyedEarly()
        {
            Install(runeMagic, [], []);
            Reset();
            Rune sprite = Spawn(1f);
            Emit(sprite);
            Material instance = assigned[sprite.Renderer!];
            update.Invoke(sprite.Fade, null);
            Object.Destroy(sprite.Root);
            Assert.That(
                clones == 1 && destroyed.Count(o => o == instance) == 1 && Alive(sprite.Prefab!),
                "early destruction releases the instance and keeps the prefab material"
            );
        }

        internal void LeavesTextRunesAndOwnedMaterialsAlone()
        {
            Reset();
            (string, string, Color)[] expected = RuneMagic(0f, text: true);
            Install(runeMagic, [], []);
            Reset();
            Rune label = Spawn(0f, text: true);
            Emit(label);
            Live(label);
            Assert.That(clones == 0 && !destroyed.OfType<Material>().Any(), "a text rune takes no material");
            Assert.That(Writes(label).SequenceEqual(expected) && expected.Length > 0, "text fading matches RuneMagic");
            Reset();
            Rune owned = Spawn(1f);
            Material own = Fake<Material>();
            colors[own] = new Dictionary<string, Color>(colors[owned.Prefab!]);
            floats[own] = new Dictionary<string, float>(floats[owned.Prefab!]);
            assigned[owned.Renderer!] = own;
            owning.Add(owned.Renderer!);
            Emit(owned);
            Live(owned);
            Assert.That(
                clones == 0 && Alive(own) && !destroyed.Contains(own),
                "a material the renderer already owned is not taken"
            );
        }
    }
}
