using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace CrossModCompat
{
    public static class CompatibilityInstaller
    {
        internal static Action<string> Info = _ => { };
        internal static Action<string> Warning = _ => { };
        internal static Action<string> Error = _ => { };

        internal const string DeepNorthCompatConflict =
            "CrossModCompat: DeepNorthCompat is also installed; skipping all patches so they don't run twice. Remove DeepNorthCompat and restart.";

        private static readonly List<(Action Verify, Action<Exception> Fail)> verifications = [];

        // Latest status per group, in report order (read by DiagLayer)
        private static readonly object outcomeGate = new object();
        private static readonly List<string> reported = [];
        private static readonly Dictionary<string, bool> failed = new Dictionary<string, bool>(StringComparer.Ordinal);

        internal static void Outcome(string group, bool applied)
        {
            lock (outcomeGate)
            {
                if (!failed.ContainsKey(group))
                    reported.Add(group);

                failed[group] = !applied;
            }
        }

        internal static string Outcomes()
        {
            lock (outcomeGate)
                return string.Join(", ", reported.Select(group => failed[group] ? "FAILED " + group : group));
        }

        public static void Install(
            Func<string, Assembly?> resolve,
            Action<string> info,
            Action<string> warning,
            Action<string> error
        )
        {
            Info = info;
            Warning = warning;
            Error = error;
            verifications.Clear();

            lock (outcomeGate)
            {
                reported.Clear();
                failed.Clear();
            }

            if (resolve(Mods.DeepNorthCompat) != null)
            {
                Error(DeepNorthCompatConflict);
                return;
            }

            Assembly? impact = resolve(Mods.ImpactfulSkills);
            Assembly? crafty = resolve(Mods.CraftyBoxes);
            Assembly? reforged = resolve(Mods.ReforgedPotential);
            Add(
                () => PlanterGrowthPatch.Group,
                () => PlanterGrowthPatch.Prepare(resolve(Mods.OdinArchitect), impact),
                PlanterGrowthPatch.Verify
            );
            Add(
                () => DropRangePatch.SeaAnimals,
                () => DropRangePatch.PrepareSeaAnimals(resolve(Mods.SeaAnimals)),
                DropRangePatch.VerifySeaAnimals
            );
            Add(
                () => DropRangePatch.AirAnimals,
                () => DropRangePatch.PrepareAirAnimals(resolve(Mods.AirAnimals)),
                DropRangePatch.VerifyAirAnimals
            );
            Add(
                () => QualityPatch.Group,
                () => QualityPatch.Install(impact, crafty, resolve(Mods.AaaCrafting)),
                QualityPatch.Verify
            );
            Add(() => CrewSkillPatch.Group, () => CrewSkillPatch.Prepare(impact), CrewSkillPatch.Verify);
            Add(
                () => ForgeSpeedPatch.Group,
                () => ForgeSpeedPatch.Prepare(resolve(Mods.AaaCrafting)),
                ForgeSpeedPatch.Verify
            );
            Add(
                () => RecipeRowsPatch.Group,
                () => RecipeRowsPatch.Prepare(resolve(Mods.AaaCrafting)),
                RecipeRowsPatch.Verify
            );
            Add(() => CraftWaitPatch.Group, () => CraftWaitPatch.Prepare(reforged), CraftWaitPatch.Verify);
            Add(() => ForgeOddsPatch.Group, () => ForgeOddsPatch.Prepare(reforged, impact), ForgeOddsPatch.Verify);
            Add(
                () => CharacterPreviewPatch.Group,
                () => CharacterPreviewPatch.Prepare(resolve(Mods.AzuEpi)),
                CharacterPreviewPatch.Verify
            );
            Add(
                () => VpoTerrainGrassPatch.Group,
                () => VpoTerrainGrassPatch.Prepare(resolve(Mods.Vpo)),
                VpoTerrainGrassPatch.Verify
            );
            Add(
                () => GoneObjectPatch.Elevators,
                () => GoneObjectPatch.PrepareElevators(resolve(Mods.OdinArchitect)),
                GoneObjectPatch.VerifyElevators
            );
            Add(
                () => GoneObjectPatch.Saplings,
                () => GoneObjectPatch.PrepareSaplings(resolve(Mods.MyLittleUi)),
                GoneObjectPatch.VerifySaplings
            );
            Add(
                () => GoneObjectPatch.Fires,
                () => GoneObjectPatch.PrepareFires(resolve(Mods.NoSmokeStayLit)),
                GoneObjectPatch.VerifyFires
            );
            Assembly? stars = resolve(Mods.StarLevelSystem);
            Add(() => TwinPatch.Group, () => TwinPatch.Prepare(stars, resolve(Mods.Vcp)), TwinPatch.Verify);
            Add(
                () => LovePotionPatch.Group,
                () => LovePotionPatch.Prepare(stars, resolve(Mods.Vcp)),
                LovePotionPatch.Verify
            );
            Add(
                () => BoatLandingPatch.Group,
                () => BoatLandingPatch.Prepare(resolve(Mods.TeleportBoats)),
                BoatLandingPatch.Verify
            );
            Add(
                () => UnloadedBasePatch.Group,
                () => UnloadedBasePatch.Prepare(resolve(Mods.Vcp), resolve(Mods.WorkbenchTweaks)),
                UnloadedBasePatch.Verify
            );
            Add(
                () => TerrainSeamPatch.Group,
                () => TerrainSeamPatch.Prepare(resolve(Mods.Vcp)),
                TerrainSeamPatch.Verify
            );
            Add(
                () => VpoTerrainBakePatch.Group,
                () => VpoTerrainBakePatch.Prepare(resolve(Mods.Vpo)),
                VpoTerrainBakePatch.Verify
            );
            Add(
                () => VpoPlacementPatch.Group,
                () => VpoPlacementPatch.Prepare(resolve(Mods.Vpo)),
                VpoPlacementPatch.Verify
            );
            Add(
                () => VpoMaterialsPatch.Group,
                () => VpoMaterialsPatch.Prepare(resolve(Mods.Vpo), resolve(Mods.ValheimVisuals)),
                VpoMaterialsPatch.Verify
            );
            Add(
                () => FarLandsRenderingPatch.Group,
                () => FarLandsRenderingPatch.Prepare(resolve(Mods.FarLands), resolve(Mods.Vpo)),
                FarLandsRenderingPatch.Verify
            );
            Add(
                () => FarLandsTilePatch.Group,
                () => FarLandsTilePatch.Prepare(resolve(Mods.FarLands)),
                FarLandsTilePatch.Verify
            );
            Add(
                () => StructureSupportPatch.Group,
                () => StructureSupportPatch.Prepare(resolve(Mods.SteadyFrame), resolve(Mods.Vpo)),
                StructureSupportPatch.Verify
            );
            Add(
                () => VpoAnimationPatch.Group,
                () => VpoAnimationPatch.Prepare(resolve(Mods.Vpo), resolve(Mods.ZenModLib)),
                VpoAnimationPatch.Verify
            );
            Add(
                () => SendLoopPatch.Group,
                () => SendLoopPatch.Prepare(resolve(Mods.Network), resolve(Mods.ZenModLib)),
                SendLoopPatch.Verify
            );
            Add(() => IdleSyncPatch.Group, IdleSyncPatch.Prepare, IdleSyncPatch.Verify);
            Add(() => TakeoverPatch.Group, TakeoverPatch.Prepare, TakeoverPatch.Verify);
            Add(
                () => OpenHoldPatch.Group,
                () => OpenHoldPatch.Prepare(resolve(Mods.MultiUserChest)),
                OpenHoldPatch.Verify
            );
            Add(() => GroundDeliveryPatch.Group, GroundDeliveryPatch.Prepare, GroundDeliveryPatch.Verify);
            Add(() => RuneIcePatch.Group, () => RuneIcePatch.Prepare(resolve(Mods.RuneMagic)), RuneIcePatch.Verify);
            Add(
                () => RuneIceCopiesPatch.Group,
                () => RuneIceCopiesPatch.Prepare(resolve(Mods.RuneMagic)),
                RuneIceCopiesPatch.Verify
            );
            Add(
                () => RuneSpritePatch.Group,
                () => RuneSpritePatch.Prepare(resolve(Mods.RuneMagic)),
                RuneSpritePatch.Verify
            );
            Add(
                () => RuneRequirementPatch.Group,
                () => RuneRequirementPatch.Prepare(resolve(Mods.RuneMagic)),
                RuneRequirementPatch.Verify
            );
            Add(
                () => VisibleLocalizationPatch.Group,
                VisibleLocalizationPatch.Prepare,
                VisibleLocalizationPatch.Verify
            );
            Add(() => TabAudioPatch.Group, TabAudioPatch.Prepare, TabAudioPatch.Verify);
            Add(
                () => PanelInputPatch.Group,
                () => PanelInputPatch.Prepare(resolve(Mods.TeleportEverything)),
                PanelInputPatch.Verify
            );
            Add(
                () => BlockedPortalPatch.Group,
                () => BlockedPortalPatch.Prepare(resolve(Mods.QuickTeleport)),
                BlockedPortalPatch.Verify
            );
            Add(
                () => AmmoCountPatch.Group,
                () => AmmoCountPatch.Prepare(resolve(Mods.MyLittleUi)),
                AmmoCountPatch.Verify
            );
            Assembly? magic = resolve(Mods.MagicRevamp);
            Assembly? backpacks = resolve(Mods.Backpacks);
            Add(
                () => MagicRevampInventoryPatch.Group,
                () => MagicRevampInventoryPatch.Prepare(magic, backpacks),
                MagicRevampInventoryPatch.Verify
            );
            Add(
                () => MagicRevampCraftingPatch.Group,
                () => MagicRevampCraftingPatch.Prepare(magic, backpacks),
                MagicRevampCraftingPatch.Verify
            );
            Add(
                () => MagicRevampEitrPatch.Group,
                () => MagicRevampEitrPatch.Prepare(magic),
                MagicRevampEitrPatch.Verify
            );
            Add(() => MagicRevampHudPatch.Group, () => MagicRevampHudPatch.Prepare(magic), MagicRevampHudPatch.Verify);
            Add(
                () => MagicRevampSpellNamePatch.Group,
                () => MagicRevampSpellNamePatch.Prepare(magic),
                MagicRevampSpellNamePatch.Verify
            );
            Add(
                () => MagicRevampCycleKeyPatch.Group,
                () => MagicRevampCycleKeyPatch.Prepare(magic),
                MagicRevampCycleKeyPatch.Verify
            );
            Add(
                () => MagicRevampSpellPatch.Group,
                () => MagicRevampSpellPatch.Prepare(magic),
                MagicRevampSpellPatch.Verify
            );
            Add(
                () => MagicRevampSummonPatch.Group,
                () => MagicRevampSummonPatch.Prepare(magic),
                MagicRevampSummonPatch.Verify
            );
            Add(
                () => MagicRevampCyclePatch.Group,
                () => MagicRevampCyclePatch.Prepare(magic, backpacks),
                MagicRevampCyclePatch.Verify
            );
            Add(
                () => MagicRevampPortalPatch.Group,
                () => MagicRevampPortalPatch.Prepare(magic),
                MagicRevampPortalPatch.Verify
            );
            Add(
                () => MagicRevampAmmoDisplayPatch.Group,
                () => MagicRevampAmmoDisplayPatch.Prepare(magic, backpacks, resolve(Mods.MyLittleUi)),
                MagicRevampAmmoDisplayPatch.Verify
            );
            Add(
                () => GridCostPatch.Group,
                () => GridCostPatch.Prepare(resolve(Mods.PlantEasily)),
                GridCostPatch.Verify
            );
            Add(
                () => FireplaceControlsPatch.Group,
                () => FireplaceControlsPatch.Prepare(resolve(Mods.NoSmokeStayLit)),
                FireplaceControlsPatch.Verify
            );
            Add(
                () => PlacementDustPatch.Group,
                () =>
                    PlacementDustPatch.Prepare(
                        resolve(Mods.PlantEverything),
                        resolve(Mods.NoCultivatorDust),
                        resolve(Mods.NoBuildDust)
                    ),
                PlacementDustPatch.Verify
            );
            Add(
                () => ClientShutdownPatch.Group,
                () => ClientShutdownPatch.Prepare(resolve(Mods.ValheimTune)),
                ClientShutdownPatch.Verify
            );
            Add(
                () => GenericHooksPatch.Group,
                () => GenericHooksPatch.Prepare(resolve(Mods.ValPerfMonitor)),
                GenericHooksPatch.Verify
            );
            Assembly? hearth = resolve(Mods.HearthBelow);
            Add(
                () => GpuGrassTerrainPatch.Group,
                () => GpuGrassTerrainPatch.Prepare(hearth, resolve(Mods.SteadyFrame), resolve(Mods.FarLands)),
                GpuGrassTerrainPatch.Verify
            );
            Add(() => HearthGrassPatch.Group, () => HearthGrassPatch.Prepare(hearth), HearthGrassPatch.Verify);
            Add(() => HearthReplayPatch.Group, () => HearthReplayPatch.Prepare(hearth), HearthReplayPatch.Verify);
            Add(
                () => HearthTerrainPatch.Group,
                () => HearthTerrainPatch.Prepare(hearth, resolve(Mods.RuneMagic)),
                HearthTerrainPatch.Verify
            );
            Add(
                () => PrecisionLimitsPatch.Group,
                () =>
                    PrecisionLimitsPatch.Prepare(
                        resolve(Mods.TerrainTools),
                        resolve(Mods.HeightmapUnlimited),
                        resolve(Mods.AdvancedHeightMap)
                    ),
                PrecisionLimitsPatch.Verify
            );
            Add(
                () => PrecisionTerrainPatch.Hearth,
                () => PrecisionTerrainPatch.PrepareHearth(resolve(Mods.TerrainTools), hearth),
                PrecisionTerrainPatch.Verify
            );
            Add(
                () => SharedGroundPatch.Group,
                () => SharedGroundPatch.Prepare(resolve(Mods.TerrainTools)),
                SharedGroundPatch.Verify
            );
            Add(
                () => FarLandsTerrainPatch.Group,
                () => FarLandsTerrainPatch.Prepare(resolve(Mods.FarLands), resolve(Mods.HeightmapUnlimited)),
                FarLandsTerrainPatch.Verify
            );
            Add(
                () => PathEffectsAndCartPatch.Effects,
                () => PathEffectsAndCartPatch.PrepareEffects(resolve(Mods.UsefulPaths)),
                PathEffectsAndCartPatch.VerifyEffects
            );
            Add(
                () => PathEffectsAndCartPatch.Cart,
                () => PathEffectsAndCartPatch.PrepareCart(resolve(Mods.UsefulPaths), impact),
                PathEffectsAndCartPatch.VerifyCart
            );
            Assembly? odin = resolve(Mods.OdinShip);
            Add(() => OdinShipCorePatch.Group, () => OdinShipCorePatch.Prepare(odin), OdinShipCorePatch.Verify);
            Add(() => OdinShipInputPatch.Group, () => OdinShipInputPatch.Prepare(odin), OdinShipInputPatch.Verify);
            Add(() => OdinShipFishPatch.Group, () => OdinShipFishPatch.Prepare(odin), OdinShipFishPatch.Verify);
            Add(
                () => OdinShipConstructionPatch.Group,
                () => OdinShipConstructionPatch.Prepare(odin),
                OdinShipConstructionPatch.Verify
            );
            Assembly? betterMap = resolve(Mods.BetterMap);
            Add(
                () => BetterMapCartographyPatch.Group,
                () => BetterMapCartographyPatch.Prepare(betterMap, resolve(Mods.Cartography)),
                BetterMapCartographyPatch.Verify
            );
            Add(
                () => BetterMapSessionPatch.Group,
                () => BetterMapSessionPatch.Prepare(betterMap),
                BetterMapSessionPatch.Verify
            );
            Add(
                () => BetterMapPersistencePatch.Group,
                () => BetterMapPersistencePatch.Prepare(betterMap),
                BetterMapPersistencePatch.Verify
            );
            Add(
                () => BetterMapPortalPatch.Group,
                () => BetterMapPortalPatch.Prepare(betterMap),
                BetterMapPortalPatch.Verify
            );
            Add(
                () => BetterMapVehiclePatch.Group,
                () => BetterMapVehiclePatch.Prepare(betterMap),
                BetterMapVehiclePatch.Verify
            );
            // Register this on every peer so chest owners still answer craft handoffs
            // even if their own crafting hooks are off
            Add(() => ChestRegistry.Group, () => ChestRegistry.Install(crafty), ChestRegistry.Verify);
            Add(() => ChestCraftPatch.Group, () => ChestCraftPatch.Install(crafty), ChestCraftPatch.Verify);
            Add(
                () => ChestSyncPatch.Group,
                () => ChestSyncPatch.Install(resolve(Mods.MultiUserChest), resolve(Mods.QuickStack)),
                ChestSyncPatch.Verify
            );
            Add(
                () => LostItemPatch.Group,
                () => LostItemPatch.Prepare(resolve(Mods.MultiUserChest)),
                LostItemPatch.Verify
            );
            Add(
                () => PlanChestPatch.Group,
                () => PlanChestPatch.Prepare(resolve(Mods.PlanBuild), crafty),
                PlanChestPatch.Verify
            );

            CompatEvents.ChestSettingsSummary = () =>
                "Crafty range "
                + CraftyAccess.Range.ToString(CultureInfo.InvariantCulture)
                + " m, leave one "
                + CraftyAccess.LeavingOne
                + "; crafting handoff "
                + (ChestCraftPatch.Group.Enabled ? "active" : "inactive")
                + "; Quick Stack range "
                + ChestSyncPatch.StackRange.ToString(CultureInfo.InvariantCulture)
                + " m, restock range "
                + ChestSyncPatch.RestockRange.ToString(CultureInfo.InvariantCulture)
                + " m";
            CompatEvents.IsIdleSettled = IdleSyncPatch.IsSettled;
            CompatEvents.IdleSyncStats = () =>
                (IdleSyncPatch.Active, IdleSyncPatch.Settled, IdleSyncPatch.Skipped, IdleSyncPatch.Checked);
        }

        // Harmony/StartupAccelerator can defer patches past Awake, so we have to verify in Start
        public static void Verify()
        {
            foreach ((Action verify, Action<Exception> fail) in verifications)
            {
                try
                {
                    verify();
                }
                catch (Exception exception)
                {
                    fail(exception);
                }
            }
        }

        // Read the group inside try so static ctor failures (renamed vanilla fields, etc.)
        // only kill this group instead of crashing startup
        private static void Add(Func<PatchGroup> owner, Action prepare, Action verify)
        {
            PatchGroup group;
            try
            {
                group = owner();
            }
            catch (TypeInitializationException exception)
            {
                string name = exception.TypeName.Substring(exception.TypeName.LastIndexOf('.') + 1);
                Error($"{name}: NOT APPLIED; its game members did not resolve; nothing was patched. " + exception);
                Outcome(name, applied: false);
                return;
            }

            verifications.Add((verify, group.Fail));

            try
            {
                prepare();
            }
            catch (Exception exception)
            {
                group.Fail(exception);
            }
        }
    }
}
