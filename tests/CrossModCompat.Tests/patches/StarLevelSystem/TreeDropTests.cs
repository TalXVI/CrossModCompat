using System;
using System.Collections.Generic;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public sealed class TreeDropTests
{
    private static readonly List<string> dropped = [];
    private static float health;

    [TestCase(true)]
    [TestCase(false)]
    public void FellingATreePaysTheWoodcuttingBonusOnce(bool starsFirst)
    {
        Assembly stars = Program.LoadOrIgnore("StarLevelSystem.dll");
        Assembly impact = Program.LoadOrIgnore("ImpactfulSkills.dll");
        Type loot = stars.GetType("StarLevelSystem.modules.Loot.LootPatches+DropItemsTreeBasePerformancePatch", true);
        Type wood = impact.GetType("ImpactfulSkills.patches.Woodcutting", true);
        Type bonus = AccessTools.Inner(wood, "IncreaseDropsFromStandingTree");
        MethodInfo damage = AccessTools.Method(typeof(TreeBase), "RPC_Damage");
        var mods = new Harmony("CrossModCompat.Tests.TreeDrops");

        void Stub(MethodBase target, string name) =>
            mods.Patch(target, prefix: new HarmonyMethod(typeof(TreeDropTests), name));

        using var statics = new SavedStatics();
        statics.Replace(
            impact.GetType("ImpactfulSkills.ImpactfulSkills", true),
            "Log",
            new BepInEx.Logging.ManualLogSource("ImpactfulSkills")
        );
        statics.Replace(typeof(DamageText), "m_instance", Fakes.Fake<DamageText>());
        statics.Replace(typeof(Player), "m_localPlayer", Fakes.Fake<Player>());

        try
        {
            mods.Patch(damage, transpiler: new HarmonyMethod(starsFirst ? loot : bonus, "Transpiler"));
            mods.Patch(damage, transpiler: new HarmonyMethod(starsFirst ? bonus : loot, "Transpiler"));
            TreeDropPatch.Prepare(stars, impact);
            Assert.That(TreeDropPatch.Group.Confirm(), Is.True);

            Stub(AccessTools.Method(loot, "TreebaseDropDestroyedItems"), nameof(DropWood));
            Stub(AccessTools.Method(wood, "IncreaseTreeDrops"), nameof(DropExtra));
            Stub(AccessTools.Method(typeof(ZNetView), "IsOwner"), nameof(Yes));
            Stub(AccessTools.Method(typeof(ZNetView), "Destroy"), nameof(Skip));
            Stub(AccessTools.Method(typeof(ZDO), "GetFloat", [typeof(int), typeof(float)]), nameof(ReadHealth));
            Stub(AccessTools.Method(typeof(ZDO), "Set", [typeof(int), typeof(float)]), nameof(WriteHealth));
            Stub(AccessTools.Method(typeof(TreeBase), "Shake"), nameof(Skip));
            Stub(AccessTools.Method(typeof(TreeBase), "SpawnLog"), nameof(Skip));
            Stub(AccessTools.Method(typeof(EffectList), "Create"), nameof(Skip));
            Stub(AccessTools.Method(typeof(Player), "GetClosestPlayer"), nameof(Skip));
            Stub(AccessTools.PropertyGetter(typeof(Component), "transform"), nameof(TransformOf));
            Stub(AccessTools.PropertyGetter(typeof(Component), "gameObject"), nameof(ObjectOf));

            foreach (MethodInfo text in AccessTools.GetDeclaredMethods(typeof(DamageText)))
            {
                if (text.Name == "ShowText")
                    Stub(text, nameof(Skip));
            }

            TreeBase tree = Fakes.Fake<TreeBase>();
            tree.m_hitEffect = new EffectList();
            tree.m_destroyedEffect = new EffectList();
            ZNetView view = Fakes.Fake<ZNetView>();
            AccessTools.Field(typeof(ZNetView), "m_zdo").SetValue(view, Fakes.Fake<ZDO>());
            AccessTools.Field(typeof(TreeBase), "m_nview").SetValue(tree, view);
            var hit = new HitData();
            hit.m_damage.m_chop = 6f;
            health = 10f;
            dropped.Clear();

            damage.Invoke(tree, [0L, hit]);
            Assert.That(dropped, Is.Empty, "the tree is still standing");

            damage.Invoke(tree, [0L, hit]);
            Assert.That(dropped, Is.EqualTo(new[] { "wood", "extra" }));
        }
        finally
        {
            TreeDropPatch.Group.Reset();
            mods.UnpatchSelf();
        }
    }

    private static bool DropWood()
    {
        dropped.Add("wood");
        return false;
    }

    private static bool DropExtra(TreeBase tree, HitData hit)
    {
        dropped.Add(tree && hit.m_damage.m_chop == 6f ? "extra" : "extra from the wrong hit");
        return false;
    }

    private static bool ReadHealth(ref float __result)
    {
        __result = health;
        return false;
    }

    private static bool WriteHealth(float __1)
    {
        health = __1;
        return false;
    }

    private static bool Yes(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static bool TransformOf(ref Transform __result)
    {
        __result = Fakes.Fake<Transform>();
        return false;
    }

    private static bool ObjectOf(ref GameObject __result)
    {
        __result = Fakes.Fake<GameObject>();
        return false;
    }

    private static bool Skip() => false;
}
