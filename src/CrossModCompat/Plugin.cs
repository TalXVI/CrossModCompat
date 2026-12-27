using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using ConditionalConfigSync;

namespace CrossModCompat
{
    [BepInPlugin(Guid, "CrossModCompat", "1.0.7")]
    [BepInDependency(Mods.ConditionalConfigSync, "1.0.11")]
    [BepInDependency(Mods.ImpactfulSkills, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.StarLevelSystem, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.TeleportBoats, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.CraftyBoxes, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.MagicRevamp, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.Backpacks, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.AaaCrafting, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.WorkbenchTweaks, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.ReforgedPotential, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.SeaAnimals, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.AirAnimals, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.AzuEpi, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.Vpo, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.ValheimVisuals, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.SteadyFrame, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.FarLands, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.ZenModLib, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.Network, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.Vcp, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.ValheimTune, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.ValPerfMonitor, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.MultiUserChest, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.QuickStack, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.QuickTeleport, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.OdinShip, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.OdinArchitect, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.BetterMap, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.Cartography, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.HearthBelow, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.RuneMagic, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.TerrainTools, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.HeightmapUnlimited, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.AdvancedHeightMap, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.UsefulPaths, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.TeleportEverything, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.MyLittleUi, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.PlanBuild, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.PlantEasily, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.NoSmokeStayLit, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.PlantEverything, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.NoCultivatorDust, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.NoBuildDust, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Mods.DeepNorthCompat, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "CrossModCompat";

        private void Awake()
        {
            static Assembly? Resolve(string guid)
            {
                if (!Chainloader.PluginInfos.TryGetValue(guid, out PluginInfo info) || info.Instance == null)
                    return null;

                return info.Instance.GetType().Assembly;
            }

            Action<string> info = message => Logger.LogInfo(message);
            Action<string> warning = message => Logger.LogWarning(message);
            Action<string> error = message => Logger.LogError(message);
            CompatibilityInstaller.Info = info;
            CompatibilityInstaller.Warning = warning;
            CompatibilityInstaller.Error = error;

            if (Chainloader.PluginInfos.ContainsKey(Mods.DeepNorthCompat))
            {
                error(CompatibilityInstaller.DeepNorthCompatConflict);
                return;
            }

            ConfigSync sync = CreateSync(Info.Metadata.Version.ToString());
            ForgeSpeedPatch.BindConfig(Config, sync);

            CompatibilityInstaller.Install(Resolve, info, warning, error);
        }

        internal static ConfigSync CreateSync(string version)
        {
            return new ConfigSync(Guid)
            {
                DisplayName = "CrossModCompat",
                CurrentVersion = version,
                MinimumRequiredVersion = version,
                ModRequired = true,
            };
        }

        // Runs after all plugins finish Awake (and after StartupAccelerator flushes deferred patches)
        private void Start() => CompatibilityInstaller.Verify();

        private void Update()
        {
            FarLandsRenderingPatch.Tick();
            OdinShipCorePatch.Tick();
            OdinShipFishPatch.Tick();
            BetterMapPersistencePatch.Tick();
        }
    }
}
