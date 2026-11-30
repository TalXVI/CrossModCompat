using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class ClientShutdownPatch
    {
        internal static readonly PatchGroup<Assembly> Group = new PatchGroup<Assembly>(
            "Tune.Client",
            "required launch gate failed"
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "ValheimTune"))
                return;

            Guard.Build(assembly, ExpectedBuilds.ValheimTune);
            Group.State = assembly;
            Group.Await();
        }

        internal static void Verify()
        {
            if (!Group.Pending)
                return;

            Assembly assembly = Group.State;

            if (Guard.KnownServerBuild())
            {
                CompatibilityInstaller.Info("Tune.Client: dedicated build; server patches retained.");
                Group.Reset();
                return;
            }

            Group.Confirm(
                "server-only Tune component and its client hooks disabled.",
                () =>
                {
                    Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimClient);
                    Type type = Guard.Type(assembly, "ValheimTune.Plugin");
                    FieldInfo instance = Guard.Field(type, "Instance", type, isStatic: true);
                    BaseUnityPlugin? plugin = AccessTools.StaticFieldRefAccess<BaseUnityPlugin?>(instance)();
                    if (plugin == null)
                        throw new InvalidOperationException("ValheimTune instance missing after chainloading.");

                    // Disable the component too so Update stops firing on clients
                    plugin.enabled = false;
                    new Harmony(Mods.ValheimTune).UnpatchSelf();

                    if (
                        Harmony
                            .GetAllPatchedMethods()
                            .Any(m => Harmony.GetPatchInfo(m)?.Owners.Contains(Mods.ValheimTune) == true)
                    )
                        throw new InvalidOperationException("ValheimTune client hooks remain installed.");
                }
            );
        }
    }
}
