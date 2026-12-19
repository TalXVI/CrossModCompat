using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class FarLandsRenderingPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "FarLands.Rendering",
            clearState: Clear
        );

        private static readonly MethodInfo visibility = AccessTools.DeclaredMethod(
            typeof(FarLandsRenderingPatch),
            nameof(SetHidden)
        );

        private static readonly MethodInfo canRestore = AccessTools.DeclaredMethod(
            typeof(FarLandsRenderingPatch),
            nameof(CanRestore)
        );

        private static readonly Dictionary<Material, Material> sources = [];

        // VPO can queue a piece and add its IndirectInstance after FarLands has already hidden it.
        private static readonly HashSet<Renderer> hiddenRenderers = [];

        internal sealed class Members
        {
            internal required Type Indirect { get; init; }
            internal required Type Batched { get; init; }
            internal required AccessTools.FieldRef<object, bool> Fallback { get; init; }
            internal required AccessTools.FieldRef<object, Behaviour[]> Instances { get; init; }
            internal required Action<GameObject> AssignLods { get; init; }
            internal required MethodInfo ForceOff { get; init; }
            internal required MethodInfo NotEqual { get; init; }
        }

        internal static void Prepare(Assembly? farlands, Assembly? vpo)
        {
            if (Group.Installed)
                return;

            if (
                Group.Absent(farlands, "FarLands")
                || Group.Absent(vpo, "ValheimPerformanceOptimizations")
                || Group.OnServer()
            )
                return;

            Guard.Build(farlands, ExpectedBuilds.FarLands);
            Guard.Build(vpo, ExpectedBuilds.Vpo);
            Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimClient);

            Type batched = Guard.Type(
                vpo,
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.VPOBatchedPrefab"
            );

            FieldInfo instanceField = AccessTools.DeclaredField(batched, "instances");
            if (instanceField == null || instanceField.IsStatic || !instanceField.FieldType.IsArray)
                throw new MissingFieldException(batched.FullName, "instances");

            Assembly renderer =
                instanceField.FieldType.GetElementType()?.Assembly
                ?? throw new NotSupportedException("VPO batched instances are not an array of a resolved type.");

            Guard.Build(renderer, ExpectedBuilds.VpoIndirect);
            Type indirect = Guard.Type(renderer, "IndirectRendering.IndirectInstance");
            Guard.Field(batched, "instances", indirect.MakeArrayType(), false);

            if (!typeof(Behaviour).IsAssignableFrom(indirect))
                throw new NotSupportedException("VPO indirect instances are not behaviours.");

            AccessTools.FieldRef<object, bool> fallback = AccessTools.FieldRefAccess<object, bool>(
                Guard.Field(batched, "fallback", typeof(bool), false)
            );

            // Array covariance lets us read IndirectInstance[] straight as Behaviour[] without copying
            AccessTools.FieldRef<object, Behaviour[]> instances = AccessTools.FieldRefAccess<object, Behaviour[]>(
                instanceField
            );

            Type ranges = Guard.Type(vpo, "ValheimPerformanceOptimizations.Patches.IndirectRendering.LodRanges");

            Action<GameObject> assignLods = AccessTools.MethodDelegate<Action<GameObject>>(
                Guard.Method(ranges, "Assign", typeof(void), typeof(GameObject))
            );

            Type replacer = Guard.Type(
                vpo,
                "ValheimPerformanceOptimizations.Patches.IndirectRendering.PieceMaterialReplacer"
            );

            Group.State = new Members
            {
                Indirect = indirect,
                Batched = batched,
                Fallback = fallback,
                Instances = instances,
                AssignLods = assignLods,
                ForceOff = Guard.Setter(typeof(Renderer), nameof(Renderer.forceRenderingOff), typeof(bool)),
                NotEqual = Guard.Method(
                    typeof(UnityEngine.Object),
                    "op_Inequality",
                    typeof(bool),
                    typeof(UnityEngine.Object),
                    typeof(UnityEngine.Object)
                ),
            };

            Dictionary<Material, Material> replacements = AccessTools.StaticFieldRefAccess<
                Dictionary<Material, Material>
            >(Guard.Field(replacer, "ReplacementByMaterial", typeof(Dictionary<Material, Material>), true))();

            foreach (KeyValuePair<Material, Material> pair in replacements)
                sources.Add(pair.Value, pair.Key);

            Type hider = Guard.Type(farlands, "FarLands.PieceHider");
            Type zone = Guard.Type(farlands, "FarLands.PieceHider+Zone");
            Group.Transpiler(Guard.Method(hider, "SwitchOff", typeof(void), typeof(Renderer), zone), RewriteHide);
            Group.Transpiler(Guard.Method(hider, "RestoreSome", typeof(bool), zone), RewriteRestore);
            Group.Postfix(Guard.Method(hider, "RestoreAll", typeof(void)), RestoreSuspended);
            Group.Postfix(Guard.Method(batched, "ResumeIndirectRendering", typeof(void)), SuspendHidden);
            Group.Postfix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.GameLods"),
                    "Set",
                    typeof(void),
                    typeof(GameObject),
                    typeof(int)
                ),
                RefreshLods
            );
            Group.Postfix(
                Guard.Method(replacer, "TryCreate", typeof(bool), typeof(Material), typeof(Material).MakeByRefType()),
                CopySource
            );
            Group.Postfix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.GameLooks"),
                    "Materials",
                    typeof(Material[]),
                    typeof(GameObject),
                    typeof(MeshRenderer),
                    typeof(bool)
                ),
                SourceMaterials
            );
            Group.Prefix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.FarPieceMaterials"),
                    "Of",
                    typeof(ValueTuple<Material, int>),
                    typeof(Material)
                ),
                SourceMaterial
            );
            Group.Prefix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.RockTypes+<>c"),
                    "<IsBigRock>b__31_0",
                    typeof(bool),
                    typeof(Material)
                ),
                SourceMaterial
            );
            Group.Prefix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.RockTypes+<>c"),
                    "<IsLeviathan>b__35_1",
                    typeof(bool),
                    typeof(Material)
                ),
                SourceMaterial
            );
            Group.Prefix(
                Guard.Method(Guard.Type(farlands, "FarLands.ModelLayer"), "HasCopy", typeof(bool), typeof(Material)),
                SourceMaterial
            );
            Group.Prefix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.TreeTypes+<>c"),
                    "<IsBigPlant>b__15_2",
                    typeof(bool),
                    typeof(Material)
                ),
                SourceMaterial
            );
            Group.Prefix(
                Guard.Method(
                    Guard.Type(farlands, "FarLands.TreeTypes+<>c__DisplayClass18_0"),
                    "<IsUnderstorey>b__3",
                    typeof(bool),
                    typeof(Material)
                ),
                SourceMaterial
            );
        }

        internal static void Verify() =>
            Group.Confirm("FarLands visibility, LOD ranges and source materials follow VPO.");

        private static void Clear()
        {
            RestoreSuspended();
            sources.Clear();
        }

        internal static IEnumerable<CodeInstruction> RewriteHide(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the native visibility setter changed",
                code =>
                {
                    int site = Site(code, i => code[i].Calls(Group.State.ForceOff));
                    if (!Sequence(code, site - 1, Is(OpCodes.Ldc_I4_1), Calls(Group.State.ForceOff)))
                        return false;

                    code[site].opcode = OpCodes.Call;
                    code[site].operand = visibility;
                    return true;
                }
            );

        private static IEnumerable<CodeInstruction> RewriteRestore(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the renderer check or visibility setter changed",
                code =>
                {
                    Members m = Group.State;
                    int site = Site(code, i => code[i].Calls(m.ForceOff));
                    if (
                        !Locals(__originalMethod, 3, (1, typeof(Renderer)))
                        || !Sequence(
                            code,
                            site - 6,
                            IsLoad(1),
                            Is(OpCodes.Ldnull),
                            Calls(m.NotEqual),
                            Is(OpCodes.Brfalse),
                            IsLoad(1),
                            Is(OpCodes.Ldc_I4_0),
                            Calls(m.ForceOff)
                        )
                        || !BranchesTo(code, site - 3, site + 1)
                    )
                        return false;

                    code[site - 4].operand = canRestore;
                    code[site].opcode = OpCodes.Call;
                    code[site].operand = visibility;
                    return true;
                }
            );

        // FarLands skips the setter on pieces that unloaded while they were hidden.
        private static bool CanRestore(Renderer renderer, UnityEngine.Object? other)
        {
            if (Group.Enabled)
                hiddenRenderers.Remove(renderer);

            return renderer != other;
        }

        private static void SetHidden(Renderer renderer, bool hidden)
        {
            renderer.forceRenderingOff = hidden;

            if (renderer is not MeshRenderer || !Group.Active(out Members? m))
                return;

            if (hidden)
                hiddenRenderers.Add(renderer);

            if (renderer.GetComponent(m.Indirect) is Behaviour instance && instance != null)
                instance.enabled = !hidden && !UnityPath(renderer, m);
        }

        private static bool UnityPath(Component instance, Members m)
        {
            Component parent = instance.GetComponentInParent(m.Batched);
            if (parent == null)
                throw new InvalidOperationException("A VPO indirect instance has no VPOBatchedPrefab parent.");

            return m.Fallback(parent);
        }

        private static void SuspendHidden(object __instance)
        {
            if (hiddenRenderers.Count == 0 || !Group.Active(out Members? m))
                return;

            foreach (Behaviour instance in m.Instances(__instance))
            {
                if (
                    instance != null
                    && instance.GetComponent(typeof(MeshRenderer)) is MeshRenderer renderer
                    && hiddenRenderers.Contains(renderer)
                )
                    instance.enabled = false;
            }
        }

        private static void RestoreSuspended()
        {
            foreach (Renderer renderer in hiddenRenderers)
            {
                if (
                    renderer != null
                    && renderer.GetComponent(Group.State.Indirect) is Behaviour instance
                    && instance != null
                )
                    instance.enabled = !UnityPath(instance, Group.State);
            }

            hiddenRenderers.Clear();
        }

        internal static void Tick()
        {
            if (!Group.Enabled && hiddenRenderers.Count != 0)
                RestoreSuspended();
        }

        private static void RefreshLods(GameObject root)
        {
            if (!Group.Active(out Members? m))
                return;

            m.AssignLods(root);

            foreach (Behaviour instance in root.GetComponentsInChildren(m.Indirect, true))
            {
                if (!instance.enabled)
                    continue;

                instance.enabled = false;
                instance.enabled = true;
            }
        }

        private static void CopySource(Material source, Material replacement, bool __result)
        {
            if (Group.Enabled && __result && !ReferenceEquals(source, replacement))
                sources[replacement] = source;
        }

        private static Material? Source(Material? material) =>
            Group.Enabled && material != null && sources.TryGetValue(material, out Material source) ? source : material;

        private static void SourceMaterial(ref Material? __0) => __0 = Source(__0);

        private static void SourceMaterials(ref Material?[] __result)
        {
            if (!Group.Enabled)
                return;

            Material?[]? mapped = null;
            for (int i = 0; i < __result.Length; i++)
            {
                Material? source = Source(__result[i]);
                if (ReferenceEquals(source, __result[i]))
                    continue;

                mapped ??= [.. __result];
                mapped[i] = source;
            }

            if (mapped != null)
                __result = mapped;
        }
    }
}
