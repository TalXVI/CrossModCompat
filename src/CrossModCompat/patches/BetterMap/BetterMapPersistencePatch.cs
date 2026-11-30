using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal static class BetterMapPersistencePatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Map.Persistence");

        internal sealed class Members
        {
            internal required BetterMapAccess Api { get; init; }
            internal required AccessTools.FieldRef<object, int> RuleCategory { get; init; }
            internal required Func<object, Vector3, float, bool> RecordHas { get; init; }
            internal required Action<object, Vector3> RecordAdd { get; init; }
            internal required Func<IEnumerable<PinRule>> Rules { get; init; }
            internal required Action<Minimap, Minimap.PinData> DestroyMarker { get; init; }
            internal required Action<Minimap> RefreshFilters { get; init; }
        }

        internal sealed class PinRule
        {
            internal required int Category { get; init; }
            internal required string? Token { get; init; }
            internal required string[]? Prefabs { get; init; }
            internal required bool Location { get; init; }
            internal required Func<GameObject?, string> NameFor { get; init; }
        }

        // Player custom data key BetterMap stores pinned records under
        private const string PinnedKey = "BetterMap.pinned";

        // One world session's worth of state, ResetSession throws the whole thing away
        internal sealed class Session
        {
            internal readonly ConditionalWeakTable<Minimap.PinData, PinIdentity> Identities =
                new ConditionalWeakTable<Minimap.PinData, PinIdentity>();

            internal Minimap? NamesMap;
            internal Dictionary<string, HashSet<int>> Names = [];

            // Skip Tick() unless a load/placement happened or one of these changed
            internal bool Unsettled;
            internal Minimap? SettledMap;
            internal Player? SettledPlayer;
            internal string? SettledRecords;
        }

        internal static Session Current { get; private set; } = new Session();

        // Call depths, restored by the finalizers
        private static int loading;
        private static int removing;
        private static int? placing;

        internal sealed class PinIdentity
        {
            internal int Category;
            internal int OriginalType;
            internal bool Automatic;
            internal bool Legacy;
            internal bool PendingDiscovery;
            internal Minimap? ResolvedMap;
            internal string? LegacyRecords;
        }

        private sealed class LoadState
        {
            internal int Depth;
            internal bool Finished;
            internal bool Shared;
            internal BetterMapMapData? Data;
            internal HashSet<Minimap.PinData> Existing = [];
        }

        internal static void ResetSession()
        {
            Current = new Session();
            loading = 0;
            removing = 0;
            placing = null;
        }

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (BetterMapAccess.Prepare(assembly, Group, true) is not { } api)
                return;

            AccessTools.FieldRef<object, int> ruleCategory = AccessTools.FieldRefAccess<object, int>(
                Guard.Field(api.Rule, "Category", api.Category, isStatic: false)
            );

            Func<object, Vector3, float, bool> recordHas = ModAccess.Call<Func<object, Vector3, float, bool>>(
                api.Method("Pins.PinRecord", "Has", typeof(bool), api.Category, typeof(Vector3), typeof(float))
            );

            Action<object, Vector3> recordAdd = ModAccess.Call<Action<object, Vector3>>(
                api.Method("Pins.PinRecord", "Add", typeof(void), api.Category, typeof(Vector3))
            );

            AccessTools.FieldRef<System.Collections.IEnumerable> allRules =
                AccessTools.StaticFieldRefAccess<System.Collections.IEnumerable>(
                    api.Field("Pins.PinRules", "All", typeof(List<>).MakeGenericType(api.Rule))
                );

            AccessTools.FieldRef<object, string[]> rulePrefabs = AccessTools.FieldRefAccess<object, string[]>(
                Guard.Field(api.Rule, "Prefabs", typeof(string[]), isStatic: false)
            );

            AccessTools.FieldRef<object, string> ruleToken = AccessTools.FieldRefAccess<object, string>(
                Guard.Field(api.Rule, "NameToken", typeof(string), isStatic: false)
            );

            AccessTools.FieldRef<object, bool> ruleLocation = AccessTools.FieldRefAccess<object, bool>(
                Guard.Field(api.Rule, "IsLocation", typeof(bool), isStatic: false)
            );

            Func<object, GameObject?, string> nameFor = ModAccess.Call<Func<object, GameObject?, string>>(
                api.Method("Pins.PinNames", "For", typeof(string), api.Rule, typeof(GameObject))
            );

            Action<Minimap, Minimap.PinData> destroyMarker = AccessTools.MethodDelegate<
                Action<Minimap, Minimap.PinData>
            >(Guard.Method(typeof(Minimap), "DestroyPinMarker", typeof(void), typeof(Minimap.PinData)));

            Action<Minimap> refreshFilters = AccessTools.MethodDelegate<Action<Minimap>>(
                api.Method("Pins.PinFilters", "Refresh", typeof(void), typeof(Minimap))
            );

            Group.State = new Members
            {
                Api = api,
                RuleCategory = ruleCategory,
                RecordHas = recordHas,
                RecordAdd = recordAdd,
                Rules = () =>
                    allRules()
                        .Cast<object>()
                        .Select(rule => new PinRule
                        {
                            Category = ruleCategory(rule),
                            Token = ruleToken(rule),
                            Prefabs = rulePrefabs(rule),
                            Location = ruleLocation(rule),
                            NameFor = prefab => nameFor(rule, prefab),
                        }),
                DestroyMarker = destroyMarker,
                RefreshFilters = refreshFilters,
            };

            Group.Postfix(
                Guard.Method(typeof(Minimap), "GetMapData", typeof(byte[]), Type.EmptyTypes),
                SavePersonal,
                Priority.Last
            );
            Group.Postfix(
                Guard.Method(typeof(Minimap), "GetSharedMapData", typeof(byte[]), typeof(byte[])),
                SaveShared,
                Priority.Last
            );
            MethodInfo setMapData = Guard.Method(typeof(Minimap), "SetMapData", typeof(void), typeof(byte[]));
            MethodInfo addShared = Guard.Method(typeof(Minimap), "AddSharedMapData", typeof(bool), typeof(byte[]));
            Group.Prefix(setMapData, BeginLoadPersonal, Priority.First);
            Group.Postfix(setMapData, EndLoad, Priority.Last);
            Group.Finalizer(setMapData, FinishLoad);
            Group.Prefix(addShared, BeginLoadShared, Priority.First);
            Group.Postfix(addShared, EndLoad, Priority.Last);
            Group.Finalizer(addShared, FinishLoad);

            MethodInfo add = Guard.Method(
                typeof(Minimap),
                "AddPin",
                typeof(Minimap.PinData),
                typeof(Vector3),
                typeof(Minimap.PinType),
                typeof(string),
                typeof(bool),
                typeof(bool),
                typeof(long),
                typeof(Splatform.PlatformUserID)
            );

            Group.Prefix(add, BeforeAdd);
            Group.Postfix(add, AfterAdd);

            MethodInfo removeAt = Guard.Method(
                typeof(Minimap),
                "RemovePin",
                typeof(bool),
                typeof(Vector3),
                typeof(float)
            );

            Group.Prefix(removeAt, BeginRemoval);
            Group.Finalizer(removeAt, EndRemoval);
            Group.Prefix(
                Guard.Method(typeof(Minimap), "RemovePin", typeof(void), typeof(Minimap.PinData)),
                BeforeRemoval
            );
            Group.Prefix(api.Method("Pins.PinFilters", "Store", typeof(void), typeof(Minimap)), StoreFilter);

            MethodInfo place = api.Method(
                "Pins.AutoPins",
                "Place",
                typeof(void),
                api.Rule,
                typeof(ZNetView),
                typeof(Vector3)
            );

            MethodInfo portal = api.Method(
                "Pins.AutoPins",
                "Portal",
                typeof(void),
                typeof(ZDO),
                typeof(Vector3),
                typeof(float),
                typeof(float)
            );

            // Priority.Last so BetterMapPortalPatch.Refresh still runs even if we skip placement
            Group.Prefix(place, BeginPlacePlacement, Priority.Last);
            Group.Finalizer(place, EndPlacement);
            Group.Prefix(portal, BeginPortalPlacement, Priority.Last);
            Group.Finalizer(portal, EndPlacement);
            Group.Prefix(api.Method("Pins.AutoPins", "Restore", typeof(void)), Restore);
        }

        internal static void Verify() =>
            Group.Confirm(
                "saving BetterMap pin categories by name instead of slot index.",
                () =>
                    BetterMapAccess.Require(
                        Group,
                        Guard.Method(typeof(Minimap), "SetMapData", typeof(void), typeof(byte[])),
                        Group.State.Api.Method("Map.MapPatches", "Minimap_SetMapData_Postfix", typeof(void)),
                        HarmonyPatchType.Postfix
                    )
            );

        private static void SavePersonal(Minimap __instance, ref byte[] __result) =>
            Save(__instance, false, ref __result);

        private static void SaveShared(Minimap __instance, ref byte[] __result) => Save(__instance, true, ref __result);

        private static void Save(Minimap instance, bool shared, ref byte[] result)
        {
            if (!Group.Active(out Members? m))
                return;

            // Never throw out of GetMapData or we break character saving and cartography table writes
            try
            {
                var entries = new List<BetterMapMapData.Identity>();
                foreach (Minimap.PinData pin in BetterMapAccess.Pins(instance))
                {
                    if (pin.m_save && (!shared || pin.m_type != Minimap.PinType.Death))
                        entries.Add(IdentityOf(m, pin));
                }

                result = BetterMapMapData.Append(result, entries.ToArray());
            }
            catch (Exception error)
            {
                CompatibilityInstaller.Error(
                    "Map.Persistence: category trailer not written; native map data retained. " + error.Message
                );
            }
        }

        private static BetterMapMapData.Identity IdentityOf(Members m, Minimap.PinData pin)
        {
            if (Current.Identities.TryGetValue(pin, out PinIdentity stored))
                return new BetterMapMapData.Identity(stored.Category, stored.Automatic, stored.Legacy);

            return new BetterMapMapData.Identity(m.Api.CategoryFor(pin.m_type), false);
        }

        private static void BeginLoadPersonal(Minimap __instance, ref byte[] __0, out LoadState? __state) =>
            BeginLoad(__instance, false, ref __0, out __state);

        private static void BeginLoadShared(Minimap __instance, ref byte[] __0, out LoadState? __state) =>
            BeginLoad(__instance, true, ref __0, out __state);

        private static void BeginLoad(Minimap instance, bool shared, ref byte[] bytes, out LoadState? state)
        {
            state = null;

            if (!Group.Active(out Members? m))
                return;

            var load = new LoadState
            {
                Depth = loading,
                Shared = shared,
                Existing = [.. BetterMapAccess.Pins(instance)],
            };

            state = load;
            loading++;

            // Leave the bytes untouched on error
            // Throwing out of SetMapData makes Valheim loop map load every single frame until you alt-F4
            try
            {
                BetterMapMapData data = Read(bytes, load.Shared);
                foreach (BetterMapMapData.Row row in data.Rows)
                {
                    bool legacy = row.Identity.Legacy || (!data.HasMetadata && LegacyType(row.Type));
                    if (!legacy)
                        continue;

                    row.Identity = TryLegacy(m, row.Name, row.Position, row.Type, out int category)
                        ? new BetterMapMapData.Identity(category, false)
                        : new BetterMapMapData.Identity(-1, false, true);
                }

                byte[] translated = data.Translate(m.Api.AllocatedTypeFor);
                load.Data = data;
                bytes = translated;
            }
            catch (Exception error)
            {
                CompatibilityInstaller.Warning(
                    "Map.Persistence: map data not read; no category translation. " + error.Message
                );
            }
        }

        // If the trailer is corrupt or newer than we know how to read, just fall back to reading without it
        private static BetterMapMapData Read(byte[] bytes, bool shared)
        {
            try
            {
                return new BetterMapMapData(bytes, shared);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                CompatibilityInstaller.Warning(
                    "Map.Persistence: pin metadata or native data rejected; reading without the trailer. "
                        + error.Message
                );
                return new BetterMapMapData(bytes, shared, true);
            }
        }

        private static void EndLoad(Minimap __instance, LoadState? __state)
        {
            if (__state == null)
                return;

            Members m = Group.State;
            Current.Unsettled = true;

            try
            {
                Classify(m, __instance, __state);
                m.RefreshFilters(__instance);
            }
            catch (Exception error)
            {
                CompatibilityInstaller.Error("Map.Persistence: loaded pins not fully classified. " + error.Message);
            }
        }

        private static void Classify(Members m, Minimap map, LoadState state)
        {
            var added = new List<Minimap.PinData>();
            foreach (Minimap.PinData pin in BetterMapAccess.Pins(map))
            {
                if (!state.Existing.Contains(pin))
                    added.Add(pin);
            }

            BetterMapMapData? data = state.Data;
            if (data == null)
            {
                foreach (Minimap.PinData pin in added)
                    SetIdentity(pin, -1, false, (int)pin.m_type, LegacyType((int)pin.m_type));

                return;
            }

            int slots = BetterMapAccess.Visible(map).Length;
            string[] authors = added.Select(pin => pin.m_author.ToString()).ToArray();
            // Local load keeps exact row order, fast-path it before building a position lookup
            bool ordered = !state.Shared && added.Count == data.Rows.Count;
            for (int i = 0; ordered && i < added.Count; i++)
                ordered = data.Rows[i].Matches(added[i], authors[i], slots);

            Dictionary<Vector3, List<BetterMapMapData.Row>>? rows = ordered ? null : RowsByPosition(data);
            for (int i = 0; i < added.Count; i++)
            {
                BetterMapMapData.Row? row =
                    rows == null ? data.Rows[i] : Find(rows, added[i], authors[i], slots, state.Shared);

                Identify(m, map, added[i], row);
            }
        }

        private static Dictionary<Vector3, List<BetterMapMapData.Row>> RowsByPosition(BetterMapMapData data)
        {
            var rows = new Dictionary<Vector3, List<BetterMapMapData.Row>>();
            foreach (BetterMapMapData.Row row in data.Rows)
            {
                if (!rows.TryGetValue(row.Position, out List<BetterMapMapData.Row> list))
                    rows[row.Position] = list = [];

                list.Add(row);
            }

            return rows;
        }

        private static void Identify(Members m, Minimap map, Minimap.PinData pin, BetterMapMapData.Row? row)
        {
            if (row == null)
            {
                SetIdentity(pin, -1, false, (int)pin.m_type, false);
                return;
            }

            PinIdentity identity = SetIdentity(
                pin,
                row.Identity.Category,
                row.Identity.Automatic,
                row.Type,
                row.Identity.Legacy
            );

            // Don't write discovery records for shared pins.
            // Reading the table again can remove them, so we want to re-pin if they disappear.
            identity.PendingDiscovery = row.Identity.Automatic && pin.m_ownerID == 0L;
            RestoreDiscovery(pin, identity);
            Repair(m, map, pin, identity);
        }

        private static BetterMapMapData.Row? Find(
            Dictionary<Vector3, List<BetterMapMapData.Row>> rows,
            Minimap.PinData pin,
            string author,
            int slots,
            bool shared
        )
        {
            if (!rows.TryGetValue(pin.m_pos, out List<BetterMapMapData.Row> candidates))
                return null;

            BetterMapMapData.Row? found = null;
            foreach (BetterMapMapData.Row row in candidates)
            {
                if (!row.Matches(pin, author, slots))
                    continue;

                // Vanilla shared import keeps the first duplicate row and drops the rest
                if (shared)
                    return row;

                if (found == null)
                {
                    found = row;
                }
                else if (
                    found.Identity.Category != row.Identity.Category
                    || found.Identity.Automatic != row.Identity.Automatic
                    || found.Identity.Legacy != row.Identity.Legacy
                )
                {
                    return null;
                }
            }

            return found;
        }

        private static void FinishLoad(LoadState? __state)
        {
            if (__state == null || __state.Finished)
                return;

            __state.Finished = true;
            loading = __state.Depth;
        }

        private static void BeforeAdd(Minimap __instance, Minimap.PinType type, out bool __state)
        {
            bool[] visible = BetterMapAccess.Visible(__instance);
            int actual = (int)type < 0 || (int)type >= visible.Length ? (int)Minimap.PinType.Icon3 : (int)type;
            __state = Group.Enabled && loading > 0 && !visible[actual];
        }

        private static void AfterAdd(Minimap __instance, Minimap.PinData __result, bool __state)
        {
            if (!Group.Active(out Members? m) || __result == null)
                return;

            if (__state)
            {
                BetterMapAccess.Visible(__instance)[(int)__result.m_type] = false;
                BetterMapAccess.Redraw(__instance);
            }

            if (loading == 0 && __result.m_save)
            {
                int category = placing ?? m.Api.CategoryFor(__result.m_type);
                if (category >= 0)
                {
                    SetIdentity(__result, category, placing.HasValue, (int)__result.m_type, false);
                    Current.Unsettled = true;
                }
            }
        }

        private static bool StoreFilter() => !Group.Enabled || loading == 0;

        private static bool BeginPlacePlacement(object __0, Vector3 __2, out int? __state)
        {
            __state = placing;

            if (!Group.Active(out Members? m))
                return true;

            int category = m.RuleCategory(__0);
            placing = category;
            Minimap map = Minimap.instance;
            if (map == null)
                return true;

            return PinPlacement(map, category, __2, m.Api.AutoPinMergeDistance);
        }

        private static bool BeginPortalPlacement(ZDO __0, Vector3 __1, float __2, float __3, out int? __state)
        {
            __state = placing;

            if (!Group.Active(out Members? m))
                return true;

            int category = BetterMapAccess.PortalCategory;
            placing = category;
            Minimap map = Minimap.instance;
            if (map == null)
                return true;

            // Mirror BetterMap's own early exits first
            if (!m.Api.AutoPinPortals)
                return true;

            Vector3 position = __0.GetPosition();
            if ((position - __1).sqrMagnitude > __2)
                return true;

            return PinPlacement(map, category, position, __3);
        }

        private static bool PinPlacement(Minimap map, int category, Vector3 position, float merge)
        {
            Minimap.PinData? pin = Pinned(map, category, position, merge);
            if (pin == null)
                return true;

            // BetterMap only checks its own discovery records,
            // so without this it just piles duplicates straight on top of shared pins
            if (pin.m_ownerID == 0L)
                Record(category, pin.m_pos);

            return false;
        }

        private static void EndPlacement(int? __state) => placing = __state;

        // 2D XZ distance check matching BetterMap's merge distance
        private static Minimap.PinData? Pinned(Minimap map, int category, Vector3 position, float within)
        {
            Minimap.PinData? found = null;
            float limit = within * within;
            foreach (Minimap.PinData pin in BetterMapAccess.Pins(map))
            {
                float dx = pin.m_pos.x - position.x;
                float dz = pin.m_pos.z - position.z;
                if (
                    dx * dx + dz * dz > limit
                    || !Current.Identities.TryGetValue(pin, out PinIdentity value)
                    || !value.Automatic
                    || value.Category != category
                )
                    continue;

                if (pin.m_ownerID == 0L)
                    return pin;

                found = pin;
            }

            return found;
        }

        private static void BeginRemoval(out int? __state)
        {
            __state = Group.Enabled ? removing : null;

            if (Group.Enabled)
                removing++;
        }

        private static void EndRemoval(int? __state)
        {
            if (__state.HasValue)
                removing = __state.Value;
        }

        private static void BeforeRemoval(Minimap.PinData pin)
        {
            // Only record manual removals.
            // Table sync calls RemovePin(PinData) directly without going through RemovePin(pos, radius).
            if (!Group.Enabled || removing == 0 || pin == null)
                return;

            if (!Current.Identities.TryGetValue(pin, out PinIdentity value) || !value.Automatic || value.Category < 0)
                return;

            Record(value.Category, pin.m_pos);
        }

        private static PinIdentity SetIdentity(
            Minimap.PinData pin,
            int category,
            bool automatic,
            int original,
            bool legacy
        )
        {
            var value = new PinIdentity
            {
                Category = category,
                Automatic = automatic,
                OriginalType = original,
                Legacy = legacy,
            };

            Current.Identities.Remove(pin);
            Current.Identities.Add(pin, value);
            return value;
        }

        internal static bool AutomaticPortal(Minimap.PinData pin) =>
            Group.Enabled
            && Current.Identities.TryGetValue(pin, out PinIdentity value)
            && value.Automatic
            && value.Category == BetterMapAccess.PortalCategory;

        private static bool Restore()
        {
            if (!Group.Enabled)
                return true;

            try
            {
                Tick();
            }
            catch (Exception error)
            {
                CompatibilityInstaller.Error(
                    "Map.Persistence: pin restoration failed during the map load. " + error.Message
                );
            }

            return false;
        }

        internal static void Tick()
        {
            Minimap map = Minimap.instance;
            Player player = Player.m_localPlayer;
            if (!Group.Active(out Members? m) || map == null || player == null)
                return;

            if (ZNetScene.instance == null || ZNet.instance == null)
                return;

            player.m_customData.TryGetValue(PinnedKey, out string records);

            bool settled =
                !Current.Unsettled
                && ReferenceEquals(map, Current.SettledMap)
                && ReferenceEquals(player, Current.SettledPlayer)
                && ReferenceEquals(records, Current.SettledRecords);

            if (settled)
                return;

            Current.Unsettled = false;
            Current.SettledMap = map;
            Current.SettledPlayer = player;
            Current.SettledRecords = records;

            foreach (Minimap.PinData pin in BetterMapAccess.Pins(map))
                TickPin(m, map, pin, records);
        }

        private static void TickPin(Members m, Minimap map, Minimap.PinData pin, string records)
        {
            if (!Current.Identities.TryGetValue(pin, out PinIdentity value))
                return;

            if (value.Legacy && value.Category < 0 && records != null && records != value.LegacyRecords)
            {
                value.LegacyRecords = records;

                if (TryLegacy(m, pin.m_name, pin.m_pos, value.OriginalType, out int category))
                {
                    value.Category = category;
                    value.Legacy = false;
                }
            }

            RestoreDiscovery(pin, value);
            Repair(m, map, pin, value);
            // Keep ticking if anything still needs its record or legend slot resolved
            Current.Unsettled |=
                value.PendingDiscovery
                || (
                    value.Category >= 0
                    && value.Category != BetterMapAccess.PortalCategory
                    && !ReferenceEquals(value.ResolvedMap, map)
                );
        }

        private static void RestoreDiscovery(Minimap.PinData pin, PinIdentity value)
        {
            if (!value.PendingDiscovery || Player.m_localPlayer == null || ZNet.instance == null)
                return;

            Record(value.Category, pin.m_pos);
            value.PendingDiscovery = false;
        }

        internal static void Record(int category, Vector3 position)
        {
            if (!Group.Active(out Members? m))
                return;

            object kind = Enum.ToObject(m.Api.Category, category);
            if (!m.RecordHas(kind, position, .1f))
                m.RecordAdd(kind, position);
        }

        private static void Repair(Members m, Minimap map, Minimap.PinData pin, PinIdentity value)
        {
            if (
                value.Category < 0
                || value.Category == BetterMapAccess.PortalCategory
                || ReferenceEquals(value.ResolvedMap, map)
            )
                return;

            Minimap.PinType? allocated = m.Api.AllocatedTypeFor(value.Category);
            if (!allocated.HasValue)
                return;

            Minimap.PinType type = allocated.Value;
            Sprite icon = m.Api.IconFor(value.Category);
            if (icon != null || value.Category == BetterMapAccess.BossAltarCategory)
                value.ResolvedMap = map;

            bool changed = pin.m_type != type || (icon != null && pin.m_icon != icon);
            if (!changed)
                return;

            pin.m_type = type;

            if (icon != null)
            {
                pin.m_icon = icon;

                if (pin.m_iconElement != null)
                    pin.m_iconElement.sprite = icon;
            }

            BetterMapAccess.Redraw(map);
        }

        internal static void Rename(Minimap map, Minimap.PinData pin, string label)
        {
            if (pin.m_name == label)
                return;

            Members m = Group.State;
            m.DestroyMarker(map, pin);
            pin.m_name = label;
            pin.m_NamePinData = new Minimap.PinNameData(pin);
            BetterMapAccess.Redraw(map);
        }

        private static bool TryLegacy(Members m, string label, Vector3 position, int originalType, out int category)
        {
            category = -1;

            if (
                !LegacyType(originalType)
                || Player.m_localPlayer == null
                || ZNet.instance == null
                || ZNetScene.instance == null
            )
                return false;

            BuildNames(m);

            if (!Current.Names.TryGetValue(label, out HashSet<int> possible) || possible.Count != 1)
                return false;

            if (!Player.m_localPlayer.m_customData.TryGetValue(PinnedKey, out string text))
                return false;

            long world = ZNet.instance.GetWorldUID();
            var candidates = new HashSet<int>();
            foreach (string entry in text.Split('|'))
            {
                if (!TryParseEntry(entry, out long id, out int kind, out float x, out float z) || id != world)
                    continue;

                float dx = x - position.x;
                float dz = z - position.z;
                if (dx * dx + dz * dz <= .01f)
                    candidates.Add(kind);
            }

            if (candidates.Count != 1 || !possible.Contains(candidates.Single()))
                return false;

            category = candidates.Single();
            return true;
        }

        private static bool TryParseEntry(string entry, out long id, out int kind, out float x, out float z)
        {
            id = 0;
            kind = -1;
            x = 0;
            z = 0;
            string[] parts = entry.Split(';');
            if (parts.Length != 4)
                return false;

            bool parsed =
                long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
                && int.TryParse(parts[1], out kind)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out z);

            return parsed && kind >= 0 && kind <= BetterMapAccess.BossAltarCategory;
        }

        private static bool LegacyType(int type) => type is >= 18 or ((int)Minimap.PinType.Icon3);

        private static void BuildNames(Members m)
        {
            if (Current.NamesMap == Minimap.instance)
                return;

            Current.NamesMap = Minimap.instance;
            Current.Names = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);

            foreach (PinRule rule in m.Rules())
                BuildRuleNames(rule, Current.Names);
        }

        private static void BuildRuleNames(PinRule rule, Dictionary<string, HashSet<int>> names)
        {
            int category = rule.Category;
            if (category is < 0 or > BetterMapAccess.BossAltarCategory)
                return;

            void Remember(string? name)
            {
                if (name == null || name.Length == 0)
                    return;

                if (!names.TryGetValue(name, out HashSet<int> set))
                    names[name] = set = [];

                set.Add(category);
            }

            Remember(rule.Token);
            string[]? list = rule.Prefabs;
            if (list == null)
                return;

            foreach (string prefab in list)
            {
                GameObject? go = rule.Location ? null : ZNetScene.instance.GetPrefab(prefab);
                if (go == null && !rule.Location)
                    continue;

                Remember(rule.NameFor(go));
            }
        }
    }
}
