using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // ImpactfulSkills only changes ReforgedPotential's odds during DoCrafting.
    // Reading the config in UpdateRecipe gives you the old odds alongside the real ones.
    internal static class ForgeOddsPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Crafting.ForgeOdds");

        private static readonly MethodInfo format = Guard.Method(
            typeof(string),
            nameof(string.Format),
            typeof(string),
            typeof(string),
            typeof(object),
            typeof(object)
        );

        private static readonly MethodInfo concatNotes = Guard.Method(
            typeof(string),
            nameof(string.Concat),
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(string)
        );

        private static readonly MethodInfo concatOdds = Guard.Method(
            typeof(string),
            nameof(string.Concat),
            typeof(string),
            typeof(string[])
        );

        private static readonly MethodInfo header = AccessTools.DeclaredMethod(typeof(ForgeOddsPatch), nameof(Header));

        private static readonly MethodInfo notes = AccessTools.DeclaredMethod(typeof(ForgeOddsPatch), nameof(Notes));

        private static readonly MethodInfo description = AccessTools.DeclaredMethod(
            typeof(ForgeOddsPatch),
            nameof(Description)
        );

        internal sealed class Members
        {
            internal required MethodInfo UpdateRecipe { get; init; }
            internal required MethodInfo Reforged { get; init; }
            internal required MethodInfo Impact { get; init; }
            internal required FieldInfo Selected { get; init; }
            internal required MethodInfo Recipe { get; init; }
            internal required MethodInfo Item { get; init; }
            internal required Func<Recipe, ItemDrop.ItemData.SharedData?> Idol { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<bool>> Forging { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<bool>> Custom { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<bool>> KeepLevel { get; init; }
            internal required Type Chances { get; init; }
            internal required FieldInfo Success { get; init; }
            internal required FieldInfo Break { get; init; }
        }

        internal static void Prepare(Assembly? reforged, Assembly? impact)
        {
            if (
                Group.Installed
                || Group.Absent(reforged, "ReforgedPotential")
                || Group.Absent(impact, "ImpactfulSkills")
                || Group.OnServer()
            )
                return;

            Guard.Build(reforged, ExpectedBuilds.ReforgedPotential);
            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);
            Type plugin = Guard.Type(reforged, "ReforgedPotential.ReforgedPotential");
            Type config = Guard.Type(impact, "ImpactfulSkills.ValConfig");
            Type refinement = Guard.Type(impact, "ImpactfulSkills.patches.ForgingRefinement");
            Type chances = Guard.Type(impact, refinement.FullName + "+RefineChances");
            Type pair = Guard.Type(typeof(InventoryGui).Assembly, "InventoryGui+RecipeDataPair");

            Group.State = new Members
            {
                UpdateRecipe = Guard.Method(
                    typeof(InventoryGui),
                    "UpdateRecipe",
                    typeof(void),
                    typeof(Player),
                    typeof(float)
                ),
                Reforged = Guard.Method(
                    Guard.Type(reforged, plugin.FullName + "+InventoryGuiPatch"),
                    "UpdateRecipePostfix",
                    typeof(void),
                    typeof(InventoryGui),
                    typeof(Player)
                ),
                Impact = Guard.Method(
                    Guard.Type(impact, refinement.FullName + "+RefinementChanceDisplayPatch"),
                    "Postfix",
                    typeof(void),
                    typeof(InventoryGui),
                    typeof(Player)
                ),
                Selected = Guard.Field(typeof(InventoryGui), "m_selectedRecipe", pair),
                Recipe = Guard.Getter(pair, "Recipe", typeof(Recipe)),
                Item = Guard.Getter(pair, "ItemData", typeof(ItemDrop.ItemData)),
                Idol = ModAccess.Call<Func<Recipe, ItemDrop.ItemData.SharedData?>>(
                    Guard.Method(
                        refinement,
                        "FindUpgraderResource",
                        typeof(ItemDrop.ItemData.SharedData),
                        typeof(Recipe)
                    )
                ),
                Forging = Setting(config, "EnableForging"),
                Custom = Setting(plugin, "UseCustomChances"),
                KeepLevel = Setting(plugin, "ConsumeIdolsOnlyOnFailure"),
                Chances = chances,
                Success = Guard.Field(chances, "Success", typeof(float)),
                Break = Guard.Field(chances, "Break", typeof(float)),
            };

            Group.Await();
        }

        private static AccessTools.FieldRef<ConfigEntry<bool>> Setting(Type type, string name) =>
            AccessTools.StaticFieldRefAccess<ConfigEntry<bool>>(
                Guard.Field(type, name, typeof(ConfigEntry<bool>), isStatic: true)
            );

        internal static void Verify() =>
            Group.Confirm(
                "The Forge of Potential shows one set of upgrade chances.",
                () =>
                {
                    Members m = Group.State;

                    Guard.Sole(m.UpdateRecipe, m.Reforged, Mods.ReforgedPotential, HarmonyPatchType.Postfix);
                    Guard.Sole(m.UpdateRecipe, m.Impact, Mods.ImpactfulSkills, HarmonyPatchType.Postfix);
                    Group.Transpiler(m.Reforged, ReforgedOdds);
                    Group.Transpiler(m.Impact, ImpactOdds);
                    Group.Rebuild(m.UpdateRecipe, "ReforgedPotential and ImpactfulSkills");
                }
            );

        private static IEnumerable<CodeInstruction> ReforgedOdds(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ReforgedPotential's odds display changed",
                code =>
                {
                    Members m = Group.State;
                    int site = Site(code, i => code[i].Calls(format));
                    int notesSite = Site(code, i => code[i].Calls(concatNotes));
                    if (
                        notesSite <= site
                        || !Sequence(
                            code,
                            site - 5,
                            c =>
                                c.Is(
                                    OpCodes.Ldstr,
                                    "Upgrade Chance: <color=orange>{0}%</color>\nBreak Chance: <color=orange>{1}%</color>\n"
                                ),
                            Plain(IsLoad(3)),
                            Plain(c => c.Is(OpCodes.Box, typeof(float))),
                            Plain(IsLoad(4)),
                            Plain(c => c.Is(OpCodes.Box, typeof(float))),
                            Calls(format),
                            IsStore(5)
                        )
                        || !Locals(__originalMethod, 13, (3, typeof(float)), (4, typeof(float)), (5, typeof(string)))
                    )
                        return false;

                    code[notesSite].operand = notes;
                    code[site].operand = header;
                    code.InsertRange(
                        site,
                        [
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldflda, m.Selected),
                            new CodeInstruction(OpCodes.Call, m.Recipe),
                        ]
                    );
                    code.RemoveAt(site - 1);
                    code.RemoveAt(site - 3);
                    return true;
                }
            );

        private static string Header(string template, float upgrade, float broken, Recipe recipe) =>
            Group.Active(out Members? m) && m.Forging().Value && !m.Custom().Value && m.Idol(recipe) != null
                ? ""
                : string.Format(template, upgrade, broken);

        // With all the refund settings off, ReforgedPotential would still add a blank line.
        private static string Notes(string text, string gap, string original) =>
            Group.Enabled && text.Length == 0 ? original : string.Concat(text, gap, original);

        private static IEnumerable<CodeInstruction> ImpactOdds(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ImpactfulSkills' odds display changed",
                code =>
                {
                    Members m = Group.State;
                    int site = Site(code, i => code[i].Calls(concatOdds));
                    if (
                        !Locals(__originalMethod, 5, (2, m.Chances), (3, typeof(string)), (4, typeof(string)))
                        || !Sequence(code, site - 1, Is(OpCodes.Stelem_Ref), Calls(concatOdds), Is(OpCodes.Callvirt))
                        || !MatchesOddsLine(code, site)
                    )
                        return false;

                    code[site].operand = description;
                    code.InsertRange(
                        site,
                        [
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldflda, m.Selected),
                            new CodeInstruction(OpCodes.Call, m.Item),
                            new CodeInstruction(OpCodes.Ldloc_2),
                            new CodeInstruction(OpCodes.Ldfld, m.Success),
                            new CodeInstruction(OpCodes.Ldloc_2),
                            new CodeInstruction(OpCodes.Ldfld, m.Break),
                        ]
                    );
                    return true;
                }
            );

        private static bool MatchesOddsLine(List<CodeInstruction> code, int concatSite)
        {
            int arraySite = Site(code, i => code[i].Is(OpCodes.Newarr, typeof(string)));
            return arraySite < concatSite
                && Sequence(
                    code,
                    arraySite - 1,
                    Is(OpCodes.Ldc_I4_6),
                    c => c.Is(OpCodes.Newarr, typeof(string)),
                    Is(OpCodes.Dup),
                    Is(OpCodes.Ldc_I4_0),
                    c => c.Is(OpCodes.Ldstr, "<color=orange>"),
                    Is(OpCodes.Stelem_Ref),
                    Is(OpCodes.Dup),
                    Is(OpCodes.Ldc_I4_1),
                    IsLoad(3),
                    Is(OpCodes.Stelem_Ref),
                    Is(OpCodes.Dup),
                    Is(OpCodes.Ldc_I4_2),
                    c => c.Is(OpCodes.Ldstr, "</color>\n"),
                    Is(OpCodes.Stelem_Ref)
                );
        }

        private static string Description(string[] parts, ItemDrop.ItemData item, float success, float broken)
        {
            if (Group.Active(out Members? m))
            {
                // Custom chances bypass the skill's roll, but the material refund still gets its bonus.
                if (m.Custom().Value)
                    parts[0] = parts[1] = parts[2] = "";
                else if (m.KeepLevel().Value || item.m_quality == 1)
                    parts[1] = $"Upgrade Chance: {success * 100f:0.#}%  Break Chance: {broken * 100f:0.#}%";
            }

            return string.Concat(parts);
        }
    }
}
