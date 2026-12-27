using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace CrossModCompat
{
    using ItemAllocation = Allocation<ItemDrop.ItemData, QualityPatch.Source>;
    using ItemIngredient = SelectedIngredient<ItemDrop.ItemData, QualityPatch.Source>;
    using ItemNeed = ResourceNeed<QualityPatch.Source>;
    using ItemPlan = IngredientPlan<ItemDrop.ItemData, QualityPatch.Source>;
    using ItemReservation = IngredientReservation<ItemDrop.ItemData, QualityPatch.Source>;
    using ItemStack = ResourceStack<ItemDrop.ItemData, QualityPatch.Source>;

    internal static class QualityPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Quality",
            clearState: () => preview = null
        );

        internal sealed class Source
        {
            internal readonly Inventory Inventory;
            internal readonly CraftyContainer Container;

            internal Source(Inventory inventory, CraftyContainer container)
            {
                Inventory = inventory;
                Container = container;
            }
        }

        private sealed class Craft
        {
            internal readonly Player Player;
            internal readonly Piece.Requirement[] Requirements;
            internal readonly int Quality;
            internal readonly int Multiplier;
            internal readonly string Prefab;
            internal readonly ItemPlan Plan;
            internal readonly ItemReservation Reservation;

            // Save player inv before DoCrafting because vanilla removes the upgrade item before adding the new one
            internal readonly List<ItemDrop.ItemData> PlayerItems;
            internal readonly Dictionary<ItemDrop.ItemData, int> PlayerCounts;

            internal Craft(
                Player player,
                Piece.Requirement[] requirements,
                int quality,
                int multiplier,
                string prefab,
                ItemPlan plan
            )
            {
                Player = player;
                Requirements = requirements;
                Quality = quality;
                Multiplier = multiplier;
                Prefab = prefab;
                Plan = plan;
                Reservation = new ItemReservation(plan);
                PlayerItems = [.. player.GetInventory().GetAllItems()];
                PlayerCounts = PlayerItems.ToDictionary(item => item, item => item.m_stack);
            }
        }

        private sealed class Scope
        {
            internal Craft? Previous;
            internal Craft? Created;
        }

        private static Craft? current;

        private static int crafting;

        // Cache nearby chest snapshots per frame
        // so the crafting UI isn't rescanning every chest for every single requirement
        private sealed class FrameSnapshot
        {
            internal readonly int Frame;
            internal readonly Player Player;
            internal readonly List<ItemStack> Stacks;

            internal FrameSnapshot(int frame, Player player, List<ItemStack> stacks)
            {
                Frame = frame;
                Player = player;
                Stacks = stacks;
            }
        }

        private static FrameSnapshot? preview;

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<ConfigEntry<bool>> AmountEnabled { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<bool>> EquipmentEnabled { get; init; }
            internal required CraftyAccess Crafty { get; init; }
            internal required Action<Inventory, bool, bool> InventoryChanged { get; init; }
            internal required AccessTools.FieldRef<Container, ZNetView> ChestView { get; init; }
        }

        private static bool previewFailed;

        internal static void Install(Assembly? impact, Assembly? crafty, Assembly? aaa)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(impact, "ImpactfulSkills") || Group.Absent(crafty, "AzuCraftyBoxes") || Group.OnServer())
                return;

            Guard.Build(impact, ExpectedBuilds.ImpactfulSkills);
            Guard.Build(crafty, ExpectedBuilds.CraftyBoxes);
            Guard.Build(typeof(InventoryGui).Assembly, ExpectedBuilds.ValheimClient);

            if (aaa != null)
                Guard.Build(aaa, ExpectedBuilds.AaaCrafting);

            CraftRequest.Resolve();
            Type config = Guard.Type(impact, "ImpactfulSkills.ValConfig");

            AccessTools.FieldRef<ConfigEntry<bool>> amountEnabled = AccessTools.StaticFieldRefAccess<ConfigEntry<bool>>(
                Guard.Field(config, "EnableQualityIngredientScaling", typeof(ConfigEntry<bool>), isStatic: true)
            );

            AccessTools.FieldRef<ConfigEntry<bool>> equipmentEnabled = AccessTools.StaticFieldRefAccess<
                ConfigEntry<bool>
            >(Guard.Field(config, "ScaleCraftedEquipmentQuality", typeof(ConfigEntry<bool>), isStatic: true));

            var access = CraftyAccess.Resolve(crafty);
            Type container = access.Container;

            MethodInfo process = Guard.Method(
                access.Functions,
                "ProcessRequirements",
                typeof(void),
                typeof(Piece.Requirement[]),
                typeof(int),
                typeof(Inventory),
                typeof(List<>).MakeGenericType(container),
                typeof(int),
                typeof(int),
                typeof(CraftingStation)
            );

            Type ingredient = Guard.Type(impact, "ImpactfulSkills.IngredientQuality");

            MethodInfo prototypeTier = Guard.Method(
                ingredient,
                "SelectTier",
                typeof(int),
                typeof(Inventory),
                typeof(ItemDrop.ItemData),
                typeof(int)
            );

            MethodInfo namedTier = Guard.Method(
                ingredient,
                "SelectTier",
                typeof(int),
                typeof(Inventory),
                typeof(string),
                typeof(int),
                typeof(int)
            );

            MethodInfo panelMultiplier = Guard.Method(ingredient, "PanelCraftMultiplier", typeof(int));
            MethodInfo crafting = Guard.Method(typeof(InventoryGui), "DoCrafting", typeof(void), typeof(Player));

            MethodInfo add = Guard.Method(
                typeof(Inventory),
                "AddItem",
                typeof(ItemDrop.ItemData),
                typeof(string),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(long),
                typeof(string),
                typeof(Vector2i),
                typeof(bool),
                typeof(bool),
                typeof(bool)
            );

            Group.State = new Members
            {
                AmountEnabled = amountEnabled,
                EquipmentEnabled = equipmentEnabled,
                Crafty = access,
                InventoryChanged = AccessTools.MethodDelegate<Action<Inventory, bool, bool>>(
                    Guard.Method(typeof(Inventory), "Changed", typeof(void), typeof(bool), typeof(bool))
                ),
                // Own handle instead of ContainerAccess, which would drag the handoff members in too
                ChestView = AccessTools.FieldRefAccess<Container, ZNetView>(
                    Guard.Field(typeof(Container), "m_nview", typeof(ZNetView))
                ),
            };

            var prepare = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(QualityPatch), nameof(Prepare)))
            {
                priority = Priority.First,
            };

            prepare.before = [Mods.ImpactfulSkills];
            Group.Prefix(crafting, prepare);
            Group.Finalizer(crafting, Finish);
            Group.Prefix(prototypeTier, PrototypeTier);
            Group.Prefix(namedTier, NamedTier);
            Group.Prefix(process, Consume);

            var reserve = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(QualityPatch), nameof(Reserve)))
            {
                priority = Priority.Last,
            };

            reserve.after = [Mods.ImpactfulSkills];
            Group.Prefix(add, reserve);
            Group.Postfix(add, Added);
            Group.Finalizer(add, AddFailed);

            if (aaa != null)
            {
                Group.Prefix(panelMultiplier, PanelMultiplier);
            }
        }

        internal static void Verify() => Group.Confirm("ImpactfulSkills quality checks include AzuCraftyBoxes chests.");

        private static bool QualitySelection =>
            Group.State.AmountEnabled().Value || Group.State.EquipmentEnabled().Value;

        private static bool Pulling => !Group.State.Crafty.ShouldPrevent();

        private static bool Allowed(Source source, string prefab) =>
            !source.Container.Present
            || (source.Container.Prefab is { } name && Group.State.Crafty.CanPull(name, prefab, ""));

        private static List<ItemStack> Snapshot(Player player)
        {
            var sources = new List<Source> { new Source(player.GetInventory(), default) };
            var seen = new HashSet<Inventory> { player.GetInventory() };
            CraftyAccess crafty = Group.State.Crafty;
            foreach (CraftyContainer container in crafty.Containers(player))
            {
                // Skip drawers, they don't have a real Inventory so we can't see item qualities
                if (container.Contents is Inventory inventory && seen.Add(inventory))
                {
                    sources.Add(new Source(inventory, container));
                }
            }

            var stacks = new List<ItemStack>();
            foreach (Source source in sources)
            {
                for (int index = 0; index < source.Inventory.GetAllItems().Count; index++)
                {
                    ItemDrop.ItemData item = source.Inventory.GetAllItems()[index];
                    if (item?.m_shared != null && item.m_stack > 0)
                    {
                        stacks.Add(
                            new ItemStack(
                                item,
                                source,
                                item.m_shared.m_name,
                                item.m_quality,
                                item.m_worldLevel,
                                item.m_stack,
                                source.Container.Present,
                                index
                            )
                        );
                    }
                }
            }

            return stacks;
        }

        private static List<ItemStack> PreviewStacks(Player player)
        {
            if (crafting > 0)
                return Snapshot(player);

            int frame = UnityEngine.Time.frameCount;
            if (preview == null || preview.Frame != frame || !ReferenceEquals(preview.Player, player))
                preview = new FrameSnapshot(frame, player, Snapshot(player));

            return preview.Stacks;
        }

        private static ItemNeed Need(Piece.Requirement requirement, int amount)
        {
            ItemDrop.ItemData item = requirement.m_resItem.m_itemData;
            string prefab = requirement.m_resItem.name;
            return new ItemNeed(
                item.m_shared.m_name,
                item.m_shared.m_maxQuality,
                amount,
                source => Allowed(source, prefab)
            );
        }

        // False when quality selection doesn't apply; a null plan means the ingredients don't cover the craft
        private static bool Plan(Player player, CraftRequest request, out ItemPlan? plan)
        {
            plan = null;

            if (request.Recipe.m_requireOnlyOneIngredient)
                return false;

            List<Piece.Requirement> requirements = request.Requirements();
            if (!requirements.Exists(r => r.m_resItem.m_itemData.m_shared.m_maxQuality > 1))
                return false;

            plan = IngredientSelector.Select(
                Snapshot(player),
                requirements.Select(r => Need(r, request.Amount(r))).ToList(),
                Game.m_worldLevel,
                CraftyAccess.LeavingOne
            );

            return true;
        }

        internal static List<Container>? CraftContainers(Player player, CraftRequest request)
        {
            if (!Group.Enabled || !QualitySelection || !Plan(player, request, out ItemPlan? plan))
                return null;

            return plan == null
                ? []
                : plan
                    .Allocations.Select(a => a.Stack.Source.Container.Vanilla)
                    .OfType<Container>()
                    .Distinct()
                    .ToList();
        }

        // Null when quality doesn't matter for the craft, empty when the ingredients don't cover it
        internal static string? CraftQualities(Player player, CraftRequest request)
        {
            if (!Group.Enabled || !QualitySelection || !Plan(player, request, out ItemPlan? plan))
                return null;

            return plan == null ? "" : string.Join(",", plan.Ingredients.Select(ingredient => ingredient.Tier));
        }

        private static bool Prepare(InventoryGui __instance, Player __0, out Scope __state)
        {
            __state = new Scope { Previous = current };
            current = null;
            crafting++;

            try
            {
                if (
                    !QualitySelection
                    || !Pulling
                    || __0 != Player.m_localPlayer
                    || CraftRequest.Free(__0)
                    || CraftRequest.From(__instance, __0) is not { } request
                    || !Plan(__0, request, out ItemPlan? plan)
                )
                {
                    return true;
                }

                // Not enough valid ingredients, abort before vanilla eats anything
                if (plan == null)
                    return false;

                if (
                    plan
                        .Ingredients.GroupBy(i => new { i.Need.Name, i.Need.Count })
                        .Any(group => group.Select(i => i.Tier).Distinct().Count() > 1)
                )
                {
                    CompatibilityInstaller.Error(
                        "Quality: craft cancelled before output; repeated identical recipe requirements need "
                            + "different tiers, and ImpactfulSkills' SelectTier cannot distinguish them."
                    );
                    return false;
                }

                Recipe recipe = request.Recipe;
                current = new Craft(
                    __0,
                    recipe.m_resources,
                    request.Quality,
                    request.Multiplier,
                    recipe.m_item.gameObject.name,
                    plan
                );
                __state.Created = current;
                return true;
            }
            catch (Exception exception)
            {
                CompatibilityInstaller.Error(
                    "Quality: craft cancelled before output; no safe ingredient plan. " + exception
                );
                return false;
            }
        }

        private static Exception? Finish(Exception? __exception, Scope __state)
        {
            try
            {
                Craft? craft = __state.Created;
                if (craft?.Reservation.State == ReservationState.Reserved)
                    Rollback(craft);
            }
            finally
            {
                current = __state.Previous;
                crafting--;
                preview = null;
            }

            return __exception;
        }

        private static bool FindTier(Inventory inventory, string name, int amount, out int tier)
        {
            tier = 0;

            // Vanilla refreshes the panel right after commit inside DoCrafting,
            // so fall through to live preview once committed
            if (
                current == null
                || inventory != current.Player.GetInventory()
                || current.Reservation.State == ReservationState.Committed
                || current.Reservation.State == ReservationState.RolledBack
            )
            {
                return false;
            }

            ItemIngredient? ingredient = current.Plan.Ingredients.FirstOrDefault(i =>
                i.Need.Name == name && i.Need.Count == amount
            );

            if (ingredient == null)
                return false;

            tier = ingredient.Tier;
            return true;
        }

        private static bool NamedTier(Inventory __0, string __1, int __3, ref int __result)
        {
            if (!FindTier(__0, __1, __3, out int tier))
                return true;

            __result = tier;
            return false;
        }

        private static bool PrototypeTier(Inventory __0, ItemDrop.ItemData __1, int __2, ref int __result)
        {
            if (__1 == null)
                return true;

            if (FindTier(__0, __1.m_shared.m_name, __2, out int tier))
            {
                __result = tier;
                return false;
            }

            if (
                !QualitySelection
                || !Pulling
                || Player.m_localPlayer == null
                || __0 != Player.m_localPlayer.GetInventory()
            )
            {
                return true;
            }

            try
            {
                // Crafty fills m_dropPrefab on recipes it has touched, fall back to ObjectDB otherwise
                UnityEngine.GameObject? dropPrefab = __1.m_dropPrefab;
                if (dropPrefab == null && ObjectDB.instance != null)
                    dropPrefab = ObjectDB.instance.GetItemPrefab(__1.m_shared);

                if (dropPrefab == null)
                    return true;

                string prefab = dropPrefab.name;

                var need = new ItemNeed(
                    __1.m_shared.m_name,
                    __1.m_shared.m_maxQuality,
                    __2,
                    source => Allowed(source, prefab)
                );

                ItemPlan? plan = IngredientSelector.Select(
                    PreviewStacks(Player.m_localPlayer),
                    new[] { need },
                    Game.m_worldLevel,
                    CraftyAccess.LeavingOne
                );

                __result = plan?.Ingredients.FirstOrDefault()?.Tier ?? 0;
                return false;
            }
            catch (Exception exception)
            {
                if (!previewFailed)
                {
                    CompatibilityInstaller.Warning(
                        "Quality preview failed; the crafting panel shows no quality bonus "
                            + "while this persists. Later preview failures are not logged. "
                            + exception
                    );
                }

                previewFailed = true;
                __result = 0;
                return false;
            }
        }

        private static int Count(ItemStack stack)
        {
            ItemDrop.ItemData item = stack.Id;
            Source source = stack.Source;
            Container? chest = source.Container.Vanilla;
            if (chest != null)
            {
                ZNetView view = Group.State.ChestView(chest);
                if (view == null || !view.IsOwner())
                    return 0;
            }

            return
                source.Inventory.ContainsItem(item)
                && item.m_quality == stack.Quality
                && item.m_worldLevel == stack.WorldLevel
                && item.m_shared.m_name == stack.Name
                ? item.m_stack
                : 0;
        }

        private static bool Remove(ItemAllocation allocation)
        {
            Source source = allocation.Stack.Source;
            ItemDrop.ItemData item = allocation.Stack.Id;
            int index = source.Inventory.GetAllItems().IndexOf(item);
            if (index < 0 || item.m_stack < allocation.Count)
                return false;

            if (item.m_stack == allocation.Count)
                return source.Inventory.RemoveItem(index);

            item.m_stack -= allocation.Count;
            return true;
        }

        private static bool Valid(Craft craft)
        {
            if (
                craft.Plan.Ingredients.Any(ingredient =>
                    ingredient.Allocations.Any(allocation => !ingredient.Need.AllowsSource(allocation.Stack.Source))
                )
            )
            {
                return false;
            }

            if (CraftyAccess.LeavingOne)
            {
                foreach (
                    var group in craft
                        .Plan.Allocations.Where(a => a.Stack.Container)
                        .GroupBy(a => new { a.Stack.Source, a.Stack.Name })
                )
                {
                    if (
                        group.Sum(a => a.Count)
                        > CraftyAccess.Pullable(group.Key.Source.Inventory.CountItems(group.Key.Name))
                    )
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void Restore(ItemStack stack, int count)
        {
            Source source = stack.Source;
            ItemDrop.ItemData item = stack.Id;
            if (!source.Inventory.ContainsItem(item))
            {
                source
                    .Inventory.GetAllItems()
                    .Insert(Math.Min(stack.Index, source.Inventory.GetAllItems().Count), item);
            }

            item.m_stack = count;
        }

        private static void Save(Craft craft)
        {
            Members m = Group.State;

            foreach (Source source in craft.Plan.Allocations.Select(a => a.Stack.Source).Distinct())
            {
                source.Container.Save();
            }

            m.InventoryChanged(craft.Player.GetInventory(), false, false);
        }

        private static void Rollback(Craft craft)
        {
            craft.Reservation.Rollback(Restore);
            // Wipes any partial crafted output and puts back an item that was mid-upgrade
            List<ItemDrop.ItemData> items = craft.Player.GetInventory().GetAllItems();
            items.Clear();
            items.AddRange(craft.PlayerItems);

            foreach (KeyValuePair<ItemDrop.ItemData, int> entry in craft.PlayerCounts)
                entry.Key.m_stack = entry.Value;

            Save(craft);
        }

        private static bool Reserve(
            Inventory __instance,
            string __0,
            ref bool __9,
            ref ItemDrop.ItemData? __result,
            out Craft? __state
        )
        {
            __state = null;
            Craft? craft = current;
            if (
                craft == null
                || __instance != craft.Player.GetInventory()
                || __0 != craft.Prefab
                || craft.Reservation.State != ReservationState.Planned
            )
            {
                return true;
            }

            __state = craft;

            try
            {
                if (!Pulling || !Valid(craft) || !craft.Reservation.Reserve(Count, Remove, Restore))
                {
                    Rollback(craft);
                    __result = null;
                    CompatibilityInstaller.Warning(
                        "Quality: ingredients changed; output cancelled without consumption."
                    );
                    return false;
                }

                // Disable ground drop so rollback can cleanly wipe partial output if AddItem fails halfway
                __9 = false;
                return true;
            }
            catch (Exception exception)
            {
                Rollback(craft);
                __result = null;
                CompatibilityInstaller.Error("Quality: ingredient reservation failed; output cancelled. " + exception);
                return false;
            }
        }

        private static void Added(ItemDrop.ItemData? __result, Craft? __state)
        {
            if (__state?.Reservation.State != ReservationState.Reserved)
                return;

            if (__result == null)
            {
                Rollback(__state);
                return;
            }

            __state.Reservation.Complete(true, Restore);
            Save(__state);
        }

        private static Exception? AddFailed(Exception? __exception, Craft? __state)
        {
            if (__exception != null && __state?.Reservation.State == ReservationState.Reserved)
                Rollback(__state);

            return __exception;
        }

        private static bool Consume(Piece.Requirement[] __0, int __1, Inventory __2, int __4, int __5)
        {
            if (current is not { } craft || __4 >= 0)
                return true;

            if (
                __0 != craft.Requirements
                || __1 != craft.Quality
                || __2 != craft.Player.GetInventory()
                || __5 != craft.Multiplier
            )
                return true;

            if (craft.Reservation.State == ReservationState.Committed)
                return false;

            // Upgrader stations can still eat mats on a failed upgrade without calling AddItem
            if (
                craft.Reservation.State == ReservationState.Planned
                && craft.Reservation.Reserve(Count, Remove, Restore)
            )
            {
                craft.Reservation.Complete(true, Restore);
                Save(craft);
                return false;
            }

            throw new InvalidOperationException(
                "Quality ingredient reservation was not committed; refusing a second consumption."
            );
        }

        private static bool PanelMultiplier(ref int __result)
        {
            // Only hooked when AAA Crafting is installed
            // (AAA turns off vanilla multicraft and queues crafts one by one)
            __result = 1;
            return false;
        }
    }
}
