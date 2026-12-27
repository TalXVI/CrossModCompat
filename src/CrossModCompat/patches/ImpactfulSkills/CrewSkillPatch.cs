using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // Your PC only knows your own skills, so ImpactfulSkills thinks everybody else on the boat has Voyager 0.
    // It also uses the skill of whoever owns the boat, and that's not always the one steering.
    // So everybody writes their Voyager skill onto their character, and the boat's owner reads it from there.
    internal static class CrewSkillPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "ImpactfulSkills.Crew",
            clearState: End
        );

        internal static readonly int LevelKey = "CrossModCompat_VoyagerLevel".GetStableHashCode();
        internal static readonly int FactorKey = "CrossModCompat_VoyagerFactor".GetStableHashCode();

        private static readonly MethodInfo getLevel = Guard.Method(
            typeof(Character),
            "GetSkillLevel",
            typeof(float),
            typeof(Skills.SkillType)
        );

        private static readonly MethodInfo level = AccessTools.DeclaredMethod(typeof(CrewSkillPatch), nameof(Level));
        private static readonly MethodInfo factor = AccessTools.DeclaredMethod(typeof(CrewSkillPatch), nameof(Factor));

        private static MethodInfo? getFactor;
        private static Player? helmsman;
        private static bool aboard;

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<Skills.SkillType> Voyager { get; init; }
            internal required AccessTools.FieldRef<Ship, List<Player>> Crew { get; init; }
            internal required AccessTools.FieldRef<Character, ZNetView> View { get; init; }
            internal required Func<Character, Skills.SkillType, ConfigEntry<bool>, float> GetFactor { get; init; }
            internal required Func<float, ConfigEntry<bool>, float> Limit { get; init; }
        }

        internal static void Prepare(Assembly? impact)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(impact, "ImpactfulSkills") || Group.OnServer())
                return;

            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(typeof(Ship).Assembly, ExpectedBuilds.ValheimClient);
            Type caps = Guard.Type(impact, "ImpactfulSkills.SkillCaps");
            Type voyaging = Guard.Type(impact, "ImpactfulSkills.patches.Voyaging");

            getFactor = Guard.Method(
                caps,
                "GetBonusSkillFactor",
                typeof(float),
                typeof(Character),
                typeof(Skills.SkillType),
                typeof(ConfigEntry<bool>)
            );

            Group.State = new Members
            {
                Voyager = AccessTools.StaticFieldRefAccess<Skills.SkillType>(
                    Guard.Field(voyaging, "VoyagingSkill", typeof(Skills.SkillType), isStatic: true)
                ),
                Crew = AccessTools.FieldRefAccess<Ship, List<Player>>(
                    Guard.Field(typeof(Ship), "m_players", typeof(List<Player>))
                ),
                View = AccessTools.FieldRefAccess<Character, ZNetView>(
                    Guard.Field(typeof(Character), "m_nview", typeof(ZNetView))
                ),
                GetFactor = AccessTools.MethodDelegate<Func<Character, Skills.SkillType, ConfigEntry<bool>, float>>(
                    getFactor
                ),
                Limit = AccessTools.MethodDelegate<Func<float, ConfigEntry<bool>, float>>(
                    Guard.Method(caps, "BonusFactor", typeof(float), typeof(float), typeof(ConfigEntry<bool>))
                ),
            };

            MethodInfo move = Guard.Method(typeof(Ship), "CustomFixedUpdate", typeof(void), typeof(float));
            Group.Prefix(move, Begin);
            Group.Postfix(move, End);

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(impact, "ImpactfulSkills.patches.Voyaging+VoyagerSpeedPatch"),
                    "Postfix",
                    typeof(void),
                    typeof(Ship),
                    typeof(Vector3).MakeByRefType()
                ),
                RewriteSailing
            );

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(impact, "ImpactfulSkills.patches.Voyaging+VoyagerAnglePatch"),
                    "Postfix",
                    typeof(void),
                    typeof(Ship),
                    typeof(float).MakeByRefType()
                ),
                RewriteLevel
            );

            Group.Transpiler(
                Guard.Method(
                    Guard.Type(impact, "ImpactfulSkills.patches.Voyaging+PaddlingIsFasterPatch"),
                    "PaddleSpeedImprovement",
                    typeof(Vector3),
                    typeof(Vector3)
                ),
                RewriteLevel
            );
        }

        internal static void Verify() =>
            Group.Confirm("everybody's Voyager skill counts on a boat, and the one steering gets the main bonus.");

        private static IEnumerable<CodeInstruction> RewriteSailing(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ImpactfulSkills' sailing speed changed",
                code =>
                {
                    int calls = 0;
                    foreach (CodeInstruction instruction in code)
                    {
                        if (getFactor == null || !instruction.Calls(getFactor))
                            continue;

                        Redirect(instruction, factor);
                        calls++;
                    }

                    // One for you, one for the rest of the crew
                    return calls == 2;
                }
            );

        private static IEnumerable<CodeInstruction> RewriteLevel(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "ImpactfulSkills' boat handling changed",
                code =>
                {
                    int site = Unique(code, i => code[i].Calls(getLevel));
                    if (site < 0)
                        return false;

                    Redirect(code[site], level);
                    return true;
                }
            );

        private static void Redirect(CodeInstruction call, MethodInfo target)
        {
            call.opcode = OpCodes.Call;
            call.operand = target;
        }

        private static void Begin(Ship __instance)
        {
            End();

            if (!Group.Active(out Members? m))
                return;

            List<Player> crew = m.Crew(__instance);
            if (crew.Count == 0)
                return;

            long user = __instance.m_shipControlls.GetUser();

            foreach (Player player in crew)
            {
                if (player == Player.m_localPlayer)
                {
                    aboard = true;
                    Publish(m, player);
                }

                if (user != 0 && player.GetPlayerID() == user)
                    helmsman = player;
            }
        }

        private static void End()
        {
            helmsman = null;
            aboard = false;
        }

        private static void Publish(Members m, Player player)
        {
            if (Record(m, player) is not { } zdo)
                return;

            Skills.SkillType voyager = m.Voyager();
            zdo.Set(LevelKey, player.GetSkillLevel(voyager));
            zdo.Set(FactorKey, player.GetSkillFactor(voyager));
        }

        private static float Level(Character character, Skills.SkillType skill)
        {
            if (!Group.Active(out Members? m))
                return character.GetSkillLevel(skill);

            Character? counted = Counted(character);
            if (counted == null)
                return 0f;

            return counted == Player.m_localPlayer
                ? counted.GetSkillLevel(skill)
                : Record(m, counted)?.GetFloat(LevelKey) ?? 0f;
        }

        private static float Factor(Character character, Skills.SkillType skill, ConfigEntry<bool> pastLevel100)
        {
            Members m = Group.State;

            if (!Group.Enabled)
                return m.GetFactor(character, skill, pastLevel100);

            Character? counted = Counted(character);
            if (counted == null)
                return 0f;

            return counted == Player.m_localPlayer
                ? m.GetFactor(counted, skill, pastLevel100)
                : m.Limit(Record(m, counted)?.GetFloat(FactorKey) ?? 0f, pastLevel100);
        }

        // ImpactfulSkills gives you the main bonus and adds everybody else as crew, so trade places with whoever steers
        private static Character? Counted(Character character)
        {
            Player me = Player.m_localPlayer;
            if (helmsman == null || helmsman == me)
                return character;

            if (character == me)
                return helmsman;

            if (character != helmsman)
                return character;

            // The boat stays yours for a moment when you fall off, but you're no help from down there
            return aboard ? me : null;
        }

        private static ZDO? Record(Members m, Character character)
        {
            ZNetView view = m.View(character);
            return view == null ? null : view.GetZDO();
        }
    }
}
