using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    // MagicRevamp only writes a spell's name when it's not the one it wrote last. It still remembers that one after
    // you leave the world, but the text is brand new, so it stays empty until you switch to another spell.
    internal static class MagicRevampSpellNamePatch
    {
        internal static readonly PatchGroup<AccessTools.FieldRef<string>[]> Group =
            new PatchGroup<AccessTools.FieldRef<string>[]>("MagicRevamp.SpellName");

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

        internal static void Verify() => Group.Confirm("your spell's name shows up again after you rejoin.");

        private static void Forget()
        {
            if (!Group.Active(out AccessTools.FieldRef<string>[]? written))
                return;

            foreach (AccessTools.FieldRef<string> name in written)
                name() = "";
        }
    }
}
