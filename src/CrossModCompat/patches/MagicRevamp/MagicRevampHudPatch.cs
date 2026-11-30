using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class MagicRevampHudPatch
    {
        internal static readonly PatchGroup<Assembly> Group = new PatchGroup<Assembly>(
            "MagicRevamp.Hud",
            "MagicRevamp hook retained"
        );

        internal static void Prepare(Assembly? magic)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Hud).Assembly, ExpectedBuilds.ValheimClient);
            Group.State = magic;
            Group.Await();
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Assembly magic = Group.State;

            Group.Confirm(
                "keeping vanilla crosshair color feedback.",
                () =>
                {
                    MethodInfo target = Guard.Method(
                        typeof(Hud),
                        "UpdateCrosshair",
                        typeof(void),
                        typeof(Player),
                        typeof(float)
                    );

                    MethodInfo postfix = Guard.Method(
                        Guard.Type(magic, "MagicRevamp.Patches.HudPatch"),
                        "UpdateCrosshair_Postfix",
                        typeof(void),
                        typeof(Hud),
                        typeof(Player)
                    );

                    Group.Remove(target, postfix, Mods.MagicRevamp, HarmonyPatchType.Postfix);
                }
            );
        }
    }
}
