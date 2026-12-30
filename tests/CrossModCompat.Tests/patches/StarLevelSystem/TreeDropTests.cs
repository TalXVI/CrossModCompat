using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CrossModCompat;
using HarmonyLib;
using NUnit.Framework;

[TestFixture]
public sealed class TreeDropTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void StandingTreePaysTheWoodcuttingBonusOnce(bool starsFirst)
    {
        Assembly stars = Program.LoadOrIgnore("StarLevelSystem.dll");
        Assembly impact = Program.LoadOrIgnore("ImpactfulSkills.dll");
        Type loot = stars.GetType("StarLevelSystem.modules.Loot.LootPatches+DropItemsTreeBasePerformancePatch", true);
        Type wood = impact.GetType("ImpactfulSkills.patches.Woodcutting", true);
        Type bonus = AccessTools.Inner(wood, "IncreaseDropsFromStandingTree");
        MethodInfo damage = AccessTools.Method(typeof(TreeBase), "RPC_Damage");
        var mods = new Harmony("CrossModCompat.Tests.TreeDrops");

        using var statics = new SavedStatics();
        statics.Replace(
            impact.GetType("ImpactfulSkills.ImpactfulSkills", true),
            "Log",
            new BepInEx.Logging.ManualLogSource("ImpactfulSkills")
        );

        try
        {
            mods.Patch(damage, transpiler: new HarmonyMethod(starsFirst ? loot : bonus, "Transpiler"));
            mods.Patch(damage, transpiler: new HarmonyMethod(starsFirst ? bonus : loot, "Transpiler"));
            TreeDropPatch.Prepare(stars, impact);
            Assert.That(TreeDropPatch.Group.Confirm(), Is.True);

            List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(damage);
            MethodInfo extra = AccessTools.Method(typeof(TreeDropPatch), "Extra");
            Assert.That(
                code.Count(i => i.Calls(AccessTools.Method(loot, "TreebaseDropDestroyedItems"))),
                Is.EqualTo(1)
            );
            Assert.That(code.Count(i => i.Calls(extra)), Is.EqualTo(1));
            Assert.That(TreeDropPatch.Group.State.Method, Is.EqualTo(AccessTools.Method(wood, "IncreaseTreeDrops")));
            Assert.That(code.Exists(i => i.Calls(TreeDropPatch.Group.State.Method)), Is.False);
        }
        finally
        {
            TreeDropPatch.Group.Reset();
            mods.UnpatchSelf();
        }
    }
}
