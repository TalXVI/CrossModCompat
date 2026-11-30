using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class MagicRevampCraftingPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "MagicRevamp.Crafting",
            clearState: Clear
        );

        private static readonly MethodInfo capture = AccessTools.DeclaredMethod(
            typeof(MagicRevampCraftingPatch),
            nameof(Capture)
        );

        internal delegate bool AddAt(
            Inventory inventory,
            ItemDrop.ItemData item,
            int amount,
            int x,
            int y,
            bool skipValidPositionCheck
        );

        internal sealed class Members
        {
            internal required MethodInfo Add { get; init; }
            internal required MethodInfo MagicRevampAdd { get; init; }
            internal required MethodInfo Database { get; init; }
            internal required MethodInfo Prefab { get; init; }
            internal required AddAt AddAt { get; init; }
            internal required Action<Inventory, bool, bool> Changed { get; init; }
            internal required Func<Player, Inventory> SpellBook { get; init; }
        }

        private static Scope? current;

        private sealed class Scope
        {
            internal Scope? Previous;
            internal Inventory? Source;
            internal Inventory? Destination;
            internal string Name = "";
            internal int Requested;
            internal Dictionary<ItemDrop.ItemData, int>? Before;
        }

        internal static void Prepare(Assembly? magic, Assembly? backpacks)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(magic, "MagicRevamp") || Group.Absent(backpacks, "Backpacks"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(magic, ExpectedBuilds.MagicRevamp);
            Guard.Build(backpacks, ExpectedBuilds.Backpacks);
            Guard.Build(typeof(Inventory).Assembly, ExpectedBuilds.ValheimClient);
            Type item = typeof(ItemDrop.ItemData);

            MethodInfo add = Guard.Method(
                typeof(Inventory),
                "AddItem",
                item,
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

            MethodInfo magicRevampAdd = Guard.Method(
                Guard.Type(magic, "MagicRevamp.Patches.InventoryPatch"),
                "AddItem_Postfix",
                typeof(void),
                typeof(Inventory),
                item.MakeByRefType()
            );

            AddAt addAt = AccessTools.MethodDelegate<AddAt>(
                Guard.Method(
                    typeof(Inventory),
                    "AddItem",
                    typeof(bool),
                    item,
                    typeof(int),
                    typeof(int),
                    typeof(int),
                    typeof(bool)
                )
            );

            Action<Inventory, bool, bool> changed = AccessTools.MethodDelegate<Action<Inventory, bool, bool>>(
                Guard.Method(typeof(Inventory), "Changed", typeof(void), typeof(bool), typeof(bool))
            );

            MethodInfo database = Guard.Getter(typeof(ObjectDB), nameof(ObjectDB.instance), typeof(ObjectDB));

            MethodInfo prefab = Guard.Method(
                typeof(ObjectDB),
                "GetItemPrefab",
                typeof(UnityEngine.GameObject),
                typeof(string)
            );

            MethodInfo book = Guard.Method(
                Guard.Type(magic, "MagicRevamp.Functions.CycleSpells"),
                "SpellBookContainer",
                typeof(Inventory),
                typeof(Player)
            );

            Group.State = new Members
            {
                Add = add,
                MagicRevampAdd = magicRevampAdd,
                Database = database,
                Prefab = prefab,
                AddAt = addAt,
                Changed = changed,
                SpellBook = AccessTools.MethodDelegate<Func<Player, Inventory>>(book),
            };

            Group.Await();
        }

        internal static void Verify() =>
            Group.Confirm(
                "moving crafted scrolls into the spellbook cleanly.",
                () =>
                {
                    Members m = Group.State;
                    Guard.Sole(m.Add, m.MagicRevampAdd, Mods.MagicRevamp, HarmonyPatchType.Postfix);
                    Group.Prefix(m.Add, Open, Priority.First);
                    Group.Transpiler(m.Add, Rewrite);
                    Group.Finalizer(m.Add, Finish, Priority.Last);
                    Group.Prefix(m.MagicRevampAdd, Suppress);
                }
            );

        private static void Clear()
        {
            current = null;
        }

        private static bool Suppress() => !Group.Enabled;

        private static void Open(out Scope? __state)
        {
            __state = null;

            if (!Group.Enabled)
                return;

            __state = new Scope { Previous = current };
            current = __state;
        }

        private static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            return Group.Transpile(original, instructions, "the output method entry no longer matches", Edit);
        }

        private static bool Edit(List<CodeInstruction> code)
        {
            Members m = Group.State;
            // Inserting at index 0, so make sure nothing branches to instruction 0
            if (!Sequence(code, 0, Plain(Calls(m.Database)), Is(OpCodes.Ldarg_1), Calls(m.Prefab)))
                return false;

            code.InsertRange(
                0,
                new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Call, capture),
                }
            );

            return true;
        }

        private static void Capture(Inventory inventory, string name, int requested)
        {
            Scope? scope = current;
            Player player = Player.m_localPlayer;
            if (!Group.Enabled || scope == null || !player || inventory != player.GetInventory())
                return;

            if (requested <= 0 || name == null || !(name.StartsWith("BMR_") || name.Contains("Scroll")))
                return;

            Members m = Group.State;
            Inventory? book = m.SpellBook(player);
            if (book == null || ReferenceEquals(book, inventory))
                return;

            scope.Source = inventory;
            scope.Destination = book;
            scope.Name = name;
            scope.Requested = requested;
            scope.Before = inventory.GetAllItems().ToDictionary(item => item, item => item.m_stack);
        }

        private static bool Scroll(Scope scope, ItemDrop.ItemData result) =>
            result.m_shared.m_name.StartsWith(MagicRevampInventoryPatch.ScrollPrefix)
            && scope.Destination?.HaveEmptySlot() == true;

        private static Exception? Finish(Exception? __exception, ItemDrop.ItemData? __result, Scope? __state)
        {
            try
            {
                if (
                    __exception == null
                    && Group.Enabled
                    && __state?.Before != null
                    && __result != null
                    && Scroll(__state, __result)
                )
                    Transfer(__state, __result);
            }
            finally
            {
                if (__state != null)
                    current = __state.Previous;
            }

            return __exception;
        }

        private static void Transfer(Scope scope, ItemDrop.ItemData result)
        {
            Members m = Group.State;

            if (scope.Source is not { } source || scope.Destination is not { } book || scope.Before is not { } before)
                return;

            List<ItemDrop.ItemData> after = source.GetAllItems();
            var afterSet = new HashSet<ItemDrop.ItemData>(after);
            if (before.Any(pair => !afterSet.Contains(pair.Key) || pair.Key.m_stack < pair.Value))
            {
                CompatibilityInstaller.Error(
                    $"{Group.Name}: inventory changed while adding {scope.Name}; spellbook transfer skipped."
                );
                return;
            }

            var credits = after
                .Select(item =>
                    (Item: item, Count: item.m_stack - (before.TryGetValue(item, out int count) ? count : 0))
                )
                .Where(pair => pair.Count > 0)
                .ToList();

            bool Ambiguous((ItemDrop.ItemData Item, int Count) pair) =>
                pair.Item.m_shared.m_name != result.m_shared.m_name
                || pair.Item.m_quality != result.m_quality
                || pair.Item.m_worldLevel != result.m_worldLevel
                || (ReferenceEquals(pair.Item, result) && pair.Count != result.m_stack);

            if (credits.Exists(Ambiguous) || credits.Sum(pair => pair.Count) > scope.Requested)
            {
                CompatibilityInstaller.Error(
                    $"{Group.Name}: output credits for {scope.Name} are ambiguous; spellbook transfer skipped."
                );
                return;
            }

            int returnedCount = result.m_stack;
            try
            {
                foreach (
                    (ItemDrop.ItemData Item, int Count) credit in credits.OrderByDescending(pair =>
                        ReferenceEquals(pair.Item, result)
                    )
                )
                    TransferCredit(m, source, book, after, result, credit.Item, credit.Count, returnedCount);
            }
            catch (Exception exception)
            {
                CompatibilityInstaller.Error(
                    $"{Group.Name}: spell output transfer interrupted; inspect the inventory and error. {exception}"
                );
            }
        }

        private static Vector2i EmptySlot(Inventory inventory)
        {
            for (int y = 0; y < inventory.GetHeight(); y++)
            for (int x = 0; x < inventory.GetWidth(); x++)
                if (inventory.GetItemAt(x, y) == null)
                    return new Vector2i(x, y);

            return new Vector2i(-1, -1);
        }

        private static void TransferCredit(
            Members m,
            Inventory source,
            Inventory book,
            List<ItemDrop.ItemData> after,
            ItemDrop.ItemData result,
            ItemDrop.ItemData item,
            int count,
            int returnedCount
        )
        {
            bool returned = ReferenceEquals(item, result);
            int remaining = count;
            try
            {
                remaining = MergeIntoStacks(m, source, book, item, remaining);
                PlaceRemaining(m, source, book, item, remaining);
            }
            finally
            {
                if (returned && result.m_stack != returnedCount)
                {
                    int index = after.IndexOf(result);
                    if (index >= 0)
                        after[index] = result.Clone();

                    result.m_stack = returnedCount;

                    if (index >= 0)
                        m.Changed(source, false, false);
                }
            }
        }

        private static int MergeIntoStacks(
            Members m,
            Inventory source,
            Inventory book,
            ItemDrop.ItemData item,
            int remaining
        )
        {
            foreach (ItemDrop.ItemData target in book.GetAllItems().ToList())
            {
                if (remaining == 0)
                    break;

                if (target.m_quality != item.m_quality || !target.IsSameType(item))
                    continue;

                int room = target.m_shared.m_maxStackSize - target.m_stack;
                if (room <= 0)
                    continue;

                int amount = Math.Min(remaining, room);
                ItemDrop.ItemData slice = Slice(item, amount);
                if (!SameStored(target.Clone(), slice))
                    continue;

                remaining -= Move(source, book, item, slice, amount, target.m_gridPos, m);
            }

            return remaining;
        }

        private static void PlaceRemaining(
            Members m,
            Inventory source,
            Inventory book,
            ItemDrop.ItemData item,
            int remaining
        )
        {
            Vector2i empty = EmptySlot(book);
            if (remaining <= 0 || empty.x < 0)
                return;

            // Anything the book rejects stays in player inv
            if (Move(source, book, item, Slice(item, remaining), remaining, empty, m) < remaining)
            {
                CompatibilityInstaller.Error(
                    $"{Group.Name}: output transfer rejected; remaining items stay in player inventory."
                );
            }
        }

        private static bool SameStored(ItemDrop.ItemData left, ItemDrop.ItemData right)
        {
            bool identity =
                left.IsSameType(right)
                && left.m_quality == right.m_quality
                && left.m_variant == right.m_variant
                && left.m_durability.Equals(right.m_durability);

            bool state =
                left.m_pickedUp == right.m_pickedUp
                && left.m_cheated == right.m_cheated
                && left.m_crafterID == right.m_crafterID
                && left.m_crafterName == right.m_crafterName;

            bool references =
                ReferenceEquals(left.m_dropPrefab, right.m_dropPrefab)
                && left.m_lastAttackTime.Equals(right.m_lastAttackTime)
                && ReferenceEquals(left.m_lastProjectile, right.m_lastProjectile);

            bool data =
                left.m_customData.Count == right.m_customData.Count
                && left.m_customData.All(pair =>
                    right.m_customData.TryGetValue(pair.Key, out string value) && value == pair.Value
                );

            return identity && state && references && data;
        }

        private static ItemDrop.ItemData Slice(ItemDrop.ItemData item, int amount)
        {
            ItemDrop.ItemData slice = item.Clone();
            slice.m_stack = amount;
            slice.m_equipped = false;
            return slice;
        }

        private static int Move(
            Inventory source,
            Inventory book,
            ItemDrop.ItemData item,
            ItemDrop.ItemData slice,
            int amount,
            Vector2i position,
            Members m
        )
        {
            int before = item.m_stack;
            List<ItemDrop.ItemData> items = source.GetAllItems();
            int index = items.IndexOf(item);
            bool wholeStack = amount == before;

            if (index < 0)
                throw new InvalidOperationException($"{Group.Name}: source output is no longer present.");

            bool debited = false;
            try
            {
                if (wholeStack)
                {
                    bool removed = false;
                    try
                    {
                        removed = source.RemoveItem(item);
                    }
                    finally
                    {
                        debited = !items.Contains(item);
                    }

                    if (!removed || !debited)
                        return 0;
                }
                else
                {
                    item.m_stack -= amount;
                    debited = true;
                    m.Changed(source, false, false);
                }

                m.AddAt(book, slice, amount, position.x, position.y, false);
            }
            finally
            {
                if (debited && slice.m_stack > 0)
                {
                    if (wholeStack)
                    {
                        item.m_stack = slice.m_stack;
                        items.Insert(Math.Min(index, items.Count), item);
                    }
                    else
                    {
                        item.m_stack += slice.m_stack;
                    }

                    m.Changed(source, false, false);
                }
            }

            return amount - slice.m_stack;
        }
    }
}
