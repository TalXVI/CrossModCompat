using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // VPO clones materials after ValheimVisuals has already tweaked their normal strength,
    // so copy the original baseline over so Visuals updates and resets hit the clones too
    internal static class VpoMaterialsPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "VPO.Materials",
            clearState: Clear
        );

        private static readonly string[] ShaderNames =
        [
            "VPO/Piece",
            "VPO/StaticRock",
            "VPO/Vegetation",
            "VPO/Creature",
            "VPO/Standard",
        ];

        private static readonly List<string> added = [];

        internal sealed class Members
        {
            internal required HashSet<string> Names { get; init; }
            internal required Dictionary<int, bool> Known { get; init; }
            internal required Dictionary<Material, float> Originals { get; init; }
            internal required List<Material> Fresh { get; init; }
            internal required int BumpScale { get; init; }
        }

        internal static void Prepare(Assembly? vpo, Assembly? visuals)
        {
            if (
                Group.Installed
                || Group.Absent(vpo, "ValheimPerformanceOptimizations")
                || Group.Absent(visuals, "ValheimVisuals")
            )
                return;

            if (Group.OnServer())
                return;

            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(visuals, ExpectedBuilds.Visuals);
            Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimClient);

            Type replacer = Guard.Type(
                vpo,
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceMaterialReplacer"
            );

            Type materials = Guard.Type(visuals, "ValheimVisuals.Materials");
            Type shaders = Guard.Type(visuals, "ValheimVisuals.GameShaders");
            Type shaderSet = Guard.Type(visuals, "ValheimVisuals.ShaderSet");

            MethodInfo create = Guard.Method(
                replacer,
                "TryCreate",
                typeof(bool),
                typeof(Material),
                typeof(Material).MakeByRefType()
            );

            Dictionary<Material, Material> replacements = AccessTools.StaticFieldRefAccess<
                Dictionary<Material, Material>
            >(Guard.Field(replacer, "ReplacementByMaterial", typeof(Dictionary<Material, Material>), true))();

            if (replacements.Count != 0)
                throw new InvalidOperationException("VPO material copies already exist before the integration loaded.");

            object normalMapped = AccessTools.StaticFieldRefAccess<object>(
                Guard.Field(shaders, "NormalMapped", shaderSet, true)
            )();

            var resolved = new Members
            {
                Names = AccessTools.FieldRefAccess<object, HashSet<string>>(
                    Guard.Field(shaderSet, "_names", typeof(HashSet<string>), false)
                )(normalMapped),
                Known = AccessTools.FieldRefAccess<object, Dictionary<int, bool>>(
                    Guard.Field(shaderSet, "_known", typeof(Dictionary<int, bool>), false)
                )(normalMapped),
                Originals = AccessTools.StaticFieldRefAccess<Dictionary<Material, float>>(
                    Guard.Field(materials, "Original", typeof(Dictionary<Material, float>), true)
                )(),
                Fresh = AccessTools.StaticFieldRefAccess<List<Material>>(
                    Guard.Field(materials, "Fresh", typeof(List<Material>), true)
                )(),
                BumpScale = Shader.PropertyToID("_BumpScale"),
            };

            Group.State = resolved;
            Group.Postfix(create, CopyBaseline);

            // Tracked in `added` so Clear() can pull them back out if startup rolls back
            foreach (string name in ShaderNames)
            {
                if (resolved.Names.Add(name))
                    added.Add(name);
            }

            resolved.Known.Clear();
        }

        internal static void Verify()
        {
            if (Group.Confirm("Valheim Visuals normal strength follows VPO material copies."))
                added.Clear();
        }

        private static void CopyBaseline(Material source, Material replacement, bool __result)
        {
            Members m = Group.State;
            if (
                __result
                && !ReferenceEquals(source, replacement)
                && m.Originals.TryGetValue(source, out float baseline)
                && !m.Originals.ContainsKey(replacement)
            )
            {
                // VPO sets its own strength on rocks that aren't instanced, don't overwrite it with the source's
                if (!source.enableInstancing && replacement.shader.name == "VPO/StaticRock")
                    baseline = replacement.GetFloat(m.BumpScale);

                m.Originals.Add(replacement, baseline);
                m.Fresh.Add(replacement);
            }
        }

        private static void Clear()
        {
            if (added.Count == 0)
                return;

            Members m = Group.State;
            foreach (string name in added)
                m.Names.Remove(name);

            m.Known.Clear();
            added.Clear();
        }
    }
}
