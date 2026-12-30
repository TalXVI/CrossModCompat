using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace CrossModCompat
{
    // Shared CraftyBoxes access for ChestCraft and Quality.
    // range/leaveOne resolve best-effort from any build so servers and owners still answer handoffs;
    // everything else is exact-build only.
    internal sealed class CraftyAccess
    {
        private const string Plugin = "AzuCraftyBoxes.AzuCraftyBoxesPlugin";
        private static FieldInfo? range;
        private static FieldInfo? leaveOne;

        // Crafty binds these once in Awake, safe to cache
        private static ConfigEntry<float>? rangeEntry;
        private static ConfigEntryBase? leaveOneEntry;
        internal required Type Functions { get; init; }
        internal required Type Boxes { get; init; }
        internal required Type Container { get; init; }
        internal required MethodInfo QueryGet { get; init; }
        internal required Func<Player, float, IEnumerable> Query { get; init; }
        internal required Func<bool> ShouldPrevent { get; init; }
        internal required Func<string, string, string, bool> CanPull { get; init; }
        internal required Func<object?, Inventory> ContainerInventory { get; init; }
        internal required Func<object?, string> ContainerPrefab { get; init; }
        internal required Func<object?, string, int> ContainerCount { get; init; }
        internal required Action<object?> ContainerSave { get; init; }
        internal required Type VanillaContainer { get; init; }
        internal required AccessTools.FieldRef<object, Container> VanillaChest { get; init; }

        internal IEnumerable<CraftyContainer> Containers(Player player) =>
            Query(player, Range) is { } found
                ? found.Cast<object>().Select(adapter => new CraftyContainer(this, adapter))
                : [];

        internal static float Range => (rangeEntry ??= Read<ConfigEntry<float>>(range))?.Value ?? 60f;

        internal static bool LeavingOne =>
            (leaveOneEntry ??= Read<ConfigEntryBase>(leaveOne)) is { } entry && Convert.ToInt32(entry.BoxedValue) != 0;

        // How many of count Crafty will actually take from one chest
        internal static int Pullable(int count) => IngredientSelector.Available(count, LeavingOne);

        // AzuCraftyBoxes puts Harmony, ManualLogSource, and ServerSync's ConfigSync
        // inside static fields in the plugin class.
        // Why?
        // Emitting ldsfld triggers that cursed .cctor under Mono and makes ServerSync explode offline.
        // FieldInfo.GetValue(null) somehow skips it?
        // Forced to use reflection. I don't like this any more than you do.
        private static T? Read<T>(FieldInfo? field)
            where T : class => field?.GetValue(null) as T;

        // Best-effort across builds, missing or wrong-type fields just fall back to defaults
        internal static void ResolveSettings(Assembly? crafty)
        {
            Type? plugin = crafty?.GetType(Plugin, false);
            range = Setting(plugin, "mRange", type => type == typeof(ConfigEntry<float>));
            leaveOne = Setting(plugin, "leaveOne", IsToggle);
            rangeEntry = null;
            leaveOneEntry = null;
        }

        // Crafty's Toggle enum (int, 0 = Off)
        private static bool IsToggle(Type type) =>
            type.IsGenericType
            && type.GetGenericTypeDefinition() == typeof(ConfigEntry<>)
            && type.GetGenericArguments()[0] is { IsEnum: true } value
            && Enum.GetUnderlyingType(value) == typeof(int);

        private static FieldInfo? Setting(Type? plugin, string name, Func<Type, bool> expected)
        {
            FieldInfo? field = plugin == null ? null : AccessTools.DeclaredField(plugin, name);
            return field is { IsStatic: true } && expected(field.FieldType) ? field : null;
        }

        internal static CraftyAccess Resolve(Assembly crafty)
        {
            ResolveSettings(crafty);

            if (range == null || leaveOne == null)
                throw new MissingFieldException(Plugin, range == null ? "mRange" : "leaveOne");

            Type functions = Guard.Type(crafty, "AzuCraftyBoxes.Util.Functions.MiscFunctions");
            Type boxes = Guard.Type(crafty, "AzuCraftyBoxes.Util.Functions.Boxes");
            Type container = Guard.Type(crafty, "AzuCraftyBoxes.IContainers.IContainer");
            Type vanilla = Guard.Type(crafty, "AzuCraftyBoxes.IContainers.VanillaContainer");

            FieldInfo chest =
                vanilla
                    .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .SingleOrDefault(field => field.FieldType == typeof(Container))
                ?? throw new MissingFieldException(vanilla.FullName, nameof(Container));

            MethodInfo queryGet = Guard
                .Type(crafty, "AzuCraftyBoxes.Util.Functions.Boxes+QueryFrame")
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == "Get" && m.IsGenericMethodDefinition)
                .MakeGenericMethod(typeof(Player));

            return new CraftyAccess
            {
                Functions = functions,
                Boxes = boxes,
                Container = container,
                QueryGet = queryGet,
                Query = AccessTools.MethodDelegate<Func<Player, float, IEnumerable>>(queryGet),
                ShouldPrevent = AccessTools.MethodDelegate<Func<bool>>(
                    Guard.Method(functions, "ShouldPrevent", typeof(bool))
                ),
                CanPull = AccessTools.MethodDelegate<Func<string, string, string, bool>>(
                    Guard.Method(boxes, "CanItemBePulled", typeof(bool), typeof(string), typeof(string), typeof(string))
                ),
                ContainerInventory = ModAccess.Call<Func<object?, Inventory>>(
                    Guard.Method(container, "GetInventory", typeof(Inventory))
                ),
                ContainerPrefab = ModAccess.Call<Func<object?, string>>(
                    Guard.Method(container, "GetPrefabName", typeof(string))
                ),
                ContainerCount = ModAccess.Call<Func<object?, string, int>>(
                    Guard.Method(container, "ItemCount", typeof(int), typeof(string))
                ),
                ContainerSave = ModAccess.Call<Action<object?>>(Guard.Method(container, "Save", typeof(void))),
                VanillaContainer = vanilla,
                VanillaChest = AccessTools.FieldRefAccess<object, Container>(chest),
            };
        }
    }

    // Wrapper around Crafty's IContainer (held as object since we don't compile against Crafty)
    internal readonly struct CraftyContainer
    {
        private readonly CraftyAccess? access;
        private readonly object? instance;

        internal CraftyContainer(CraftyAccess access, object adapter)
        {
            this.access = access;
            instance = adapter;
        }

        // Default struct means the player's own inventory
        internal bool Present => access != null;

        // Only hand off real vanilla chests, backpacks and drawers do their own thing
        internal Container? Vanilla =>
            access != null && instance is { } adapter && adapter.GetType() == access.VanillaContainer
                ? access.VanillaChest(adapter)
                : null;

        internal string? Prefab => access?.ContainerPrefab(instance);
        internal Inventory? Contents => access?.ContainerInventory(instance);

        internal int Count(string name) => access?.ContainerCount(instance, name) ?? 0;

        internal void Save() => access?.ContainerSave(instance);
    }
}
