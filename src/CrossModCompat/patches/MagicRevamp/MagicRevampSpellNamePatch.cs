using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // MagicRevamp only writes the spell name when it differs from the last one it wrote. That's a static, so it
    // survives logout while the HUD text doesn't, and the name stays empty until you switch spells.
    internal static class MagicRevampSpellNamePatch
    {
        internal static readonly PatchGroup<AccessTools.FieldRef<string>[]> Group =
            new PatchGroup<AccessTools.FieldRef<string>[]>(
                "MagicRevamp.SpellName",
                applied: "your spell's name shows up again after you rejoin."
            );

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Hud).Assembly, ExpectedBuilds.ValheimClient);
            Type display = Guard.Type(magic, "MagicRevamp.Patches.HudPatch");
            Group.State = new[] { "_lastSpellEquipped", "_lastNextSpell", "_lastPrevSpell" }
                .Select(name =>
                    AccessTools.StaticFieldRefAccess<string>(Guard.Field(display, name, typeof(string), isStatic: true))
                )
                .ToArray();

            Group.Postfix(Guard.Method(typeof(Hud), "Awake", typeof(void)), Forget);
        }

        private static void Forget()
        {
            if (!Group.Active(out AccessTools.FieldRef<string>[]? written))
                return;

            foreach (AccessTools.FieldRef<string> name in written)
                name() = "";
        }
    }
}
