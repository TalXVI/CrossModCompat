using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    internal sealed class BetterMapAccess
    {
        private readonly Assembly assembly;
        internal readonly Type Category;
        internal readonly Type Rule;

        private delegate bool CategoryOfCall(Minimap.PinType type, out int category);

        private readonly CategoryOfCall categoryOf;

        // PinCategory is an int enum
        private readonly Func<int, Minimap.PinType> typeOf;
        private readonly Func<int, bool> hasType;
        private readonly Func<int, Sprite> iconFor;
        private readonly Func<Minimap.PinType> portalType;
        private readonly AccessTools.FieldRef<ConfigEntry<bool>> autoPinPortals;
        private readonly AccessTools.FieldRef<ConfigEntry<float>> autoPinMergeDistance;

        internal BetterMapAccess(Assembly assembly)
        {
            this.assembly = assembly;
            Category = Type("Pins.PinCategory");
            Rule = Type("Pins.PinRules+Rule");
            Type pluginType = Guard.Type(assembly, "BetterMap.Plugin");
            categoryOf = ModAccess.Call<CategoryOfCall>(
                Method("Pins.PinLegend", "CategoryOf", typeof(bool), typeof(Minimap.PinType), Category.MakeByRefType())
            );
            typeOf = ModAccess.Call<Func<int, Minimap.PinType>>(
                Method("Pins.PinLegend", "TypeOf", typeof(Minimap.PinType), Category)
            );
            hasType = ModAccess.Call<Func<int, bool>>(Method("Pins.PinLegend", "HasType", typeof(bool), Category));
            iconFor = ModAccess.Call<Func<int, Sprite>>(Method("Icons", "For", typeof(Sprite), Category));
            portalType = AccessTools.MethodDelegate<Func<Minimap.PinType>>(
                Guard.Getter(Type("Pins.PortalPins"), "PinType", typeof(Minimap.PinType))
            );
            autoPinPortals = Setting<bool>(pluginType, "autoPinPortals");
            autoPinMergeDistance = Setting<float>(pluginType, "autoPinMergeDistance");
        }

        internal static BetterMapAccess? Prepare(Assembly? assembly, PatchGroup group, bool clientOnly)
        {
            if (group.Absent(assembly, "BetterMap") || (clientOnly && group.OnServer()))
                return null;

            Guard.Build(assembly, ExpectedBuilds.BetterMap);
            Guard.Build(typeof(Minimap).Assembly, ExpectedBuilds.ValheimAllRoles);
            return new BetterMapAccess(assembly);
        }

        // Call from Verify/Confirm, BetterMap's patches aren't guaranteed to be registered during Awake
        internal static void Require(PatchGroup group, MethodBase target, MethodInfo hook, HarmonyPatchType kind)
        {
            int count = Guard
                .Of(Harmony.GetPatchInfo(target), kind)
                .Count(patch => patch.owner == Mods.BetterMap && patch.PatchMethod == hook);

            if (count != 1)
                group.Fail($"BetterMap's {Guard.Name(hook)} is not registered once on {Guard.Name(target)}");
        }

        // If BetterMap patched target before we patched its hook, Mono may have inlined that tiny hook into
        // target's wrapper. Rebuilding target now re-JITs the wrapper after the hook has been marked no-inline.
        internal static void Rebuild(PatchGroup group, MethodBase target)
        {
            if (!group.Pending)
                return;

            if (new Harmony(group.Owner).CreateProcessor(target).Patch() == null)
                group.Fail($"HarmonyX did not rebuild {Guard.Name(target)} after hooking BetterMap");
        }

        internal Type Type(string name) => Guard.Type(assembly, "BetterMap.Scripts." + name);

        internal MethodInfo Method(string type, string name, Type returns, params Type[] arguments) =>
            Guard.Method(Type(type), name, returns, arguments);

        internal FieldInfo Field(string type, string name, Type expected) =>
            Guard.Field(Type(type), name, expected, isStatic: true);

        // For static fields whose exact generic/private type we can't name directly
        internal FieldInfo StaticField(string type, string name)
        {
            Type owner = Type(type);
            FieldInfo field = AccessTools.Field(owner, name) ?? throw new MissingFieldException(owner.FullName, name);
            if (!field.IsStatic)
                throw new NotSupportedException(owner.FullName + "." + name + " field signature changed.");

            return field;
        }

        private static AccessTools.FieldRef<ConfigEntry<T>> Setting<T>(Type pluginType, string name) =>
            AccessTools.StaticFieldRefAccess<ConfigEntry<T>>(
                Guard.Field(pluginType, name, typeof(ConfigEntry<T>), isStatic: true)
            );

        internal bool AutoPinPortals => autoPinPortals().Value;
        internal float AutoPinMergeDistance => autoPinMergeDistance().Value;

        internal int CategoryFor(Minimap.PinType type) => categoryOf(type, out int category) ? category : -1;

        private Minimap.PinType TypeFor(int category) => category == PortalCategory ? PortalType : typeOf(category);

        internal Minimap.PinType? AllocatedTypeFor(int category)
        {
            // Boss altars intentionally fall back to vanilla without a legend row
            if (category is BossAltarCategory or PortalCategory)
                return TypeFor(category);

            return hasType(category) ? TypeFor(category) : null;
        }

        internal Minimap.PinType PortalType => portalType();

        internal Sprite IconFor(int category) => iconFor(category);

        // BetterMap.Scripts.Pins.PinCategory values
        internal const int BossAltarCategory = 9;
        internal const int PortalCategory = 10;

        internal static bool SerializableCategory(int category) => category is >= 0 and <= PortalCategory;

        internal static List<Minimap.PinData> Pins(Minimap map) => pins(map);

        internal static bool[] Visible(Minimap map) => visible(map);

        internal static void Redraw(Minimap map) => redraw(map) = true;

        private static readonly AccessTools.FieldRef<Minimap, List<Minimap.PinData>> pins = AccessTools.FieldRefAccess<
            Minimap,
            List<Minimap.PinData>
        >("m_pins");

        private static readonly AccessTools.FieldRef<Minimap, bool[]> visible = AccessTools.FieldRefAccess<
            Minimap,
            bool[]
        >("m_visibleIconTypes");

        private static readonly AccessTools.FieldRef<Minimap, bool> redraw = AccessTools.FieldRefAccess<Minimap, bool>(
            "m_pinUpdateRequired"
        );
    }
}
