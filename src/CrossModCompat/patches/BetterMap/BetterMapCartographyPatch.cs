using System;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class BetterMapCartographyPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Map.Cartography");

        internal sealed class Members
        {
            internal required MethodInfo BetterMapExplore { get; init; }
            internal required Func<object, bool> SkillEnabled { get; init; }
            internal required Func<object, float> BaseRadius { get; init; }
            internal required Func<object, float> RadiusStep { get; init; }
            internal required Action Calculate { get; init; }
            internal required AccessTools.FieldRef<object?> Config { get; init; }
        }

        private static float seenFactor;
        private static float seenBase;
        private static float seenStep;
        private static float seenRadius;

        internal static void Prepare(Assembly? betterMap, Assembly? cartography)
        {
            if (Group.Installed || Group.Absent(cartography, "CartographySkill"))
                return;

            if (BetterMapAccess.Prepare(betterMap, Group, true) is not { } api)
                return;

            Guard.Build(cartography, ExpectedBuilds.Cartography);
            Type type = Guard.Type(cartography, "Advize_CartographySkill.CartographySkill");
            Type settings = Guard.Type(cartography, "Advize_CartographySkill.ModConfig");
            seenRadius = float.NaN;

            var resolved = new Members
            {
                BetterMapExplore = api.Method(
                    "Map.MapPatches",
                    "Minimap_UpdateExplore_Prefix",
                    typeof(void),
                    typeof(Minimap)
                ),
                SkillEnabled = ModAccess.Call<Func<object, bool>>(Guard.Getter(settings, "EnableSkill", typeof(bool))),
                BaseRadius = ModAccess.Call<Func<object, float>>(
                    Guard.Getter(settings, "BaseExploreRadius", typeof(float))
                ),
                RadiusStep = ModAccess.Call<Func<object, float>>(
                    Guard.Getter(settings, "ExploreRadiusIncrease", typeof(float))
                ),
                Calculate = AccessTools.MethodDelegate<Action>(Guard.Method(type, "UpdateExploreRadius", typeof(void))),
                Config = AccessTools.StaticFieldRefAccess<object?>(
                    Guard.Field(type, "config", settings, isStatic: true)
                ),
            };

            Group.State = resolved;
            Group.Prefix(resolved.BetterMapExplore, Explore);
        }

        internal static void Verify() =>
            Group.Confirm(
                "BetterMap uses CartographySkill's explore radius.",
                () =>
                {
                    MethodInfo target = Guard.Method(
                        typeof(Minimap),
                        "UpdateExplore",
                        typeof(void),
                        typeof(float),
                        typeof(Player)
                    );

                    BetterMapAccess.Require(Group, target, Group.State.BetterMapExplore, HarmonyPatchType.Prefix);
                    BetterMapAccess.Rebuild(Group, target);
                }
            );

        private static bool Explore()
        {
            Player player = Player.m_localPlayer;
            Minimap map = Minimap.instance;
            if (!Group.Active(out Members? m) || player == null || map == null)
                return true;

            object? settings = m.Config();
            if (settings == null)
                return true;

            if (!m.SkillEnabled(settings))
                return true;

            // CartographySkill allocates and formats a debug string EVERY SINGLE TIME its UpdateExploreRadius runs
            // EVEN WHEN DEBUGGING IS DISABLED!!!
            // Only call it when something actually changed (seenRadius starts as NaN so the first tick still runs)
            float factor = player.GetSkillFactor((Skills.SkillType)1337);
            float radius = m.BaseRadius(settings);
            float step = m.RadiusStep(settings);
            if (factor != seenFactor || radius != seenBase || step != seenStep || map.m_exploreRadius != seenRadius)
            {
                m.Calculate();
                seenFactor = factor;
                seenBase = radius;
                seenStep = step;
                seenRadius = map.m_exploreRadius;
            }

            return false;
        }
    }
}
