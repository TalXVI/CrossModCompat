using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class PanelInputPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup("UI.TeleportEverything");

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "TeleportEverything"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.TeleportEverything);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            MethodInfo blockInput = Guard.Method(
                Guard.Type(assembly, "TeleportEverything.Patches.CharacterPatches"),
                "Postfix",
                typeof(void),
                typeof(Character),
                typeof(bool).MakeByRefType()
            );

            MethodInfo target = Guard.Method(typeof(Player), "TakeInput", typeof(bool));
            // TeleportEverything only patches Character.TakeInput,
            // which Player overrides without ever calling base.
            // Nice one.
            Group.Postfix(target, new HarmonyMethod(blockInput) { priority = Priority.Last });
        }

        internal static void Verify() => Group.Confirm("config panel blocks gameplay input.");
    }
}
