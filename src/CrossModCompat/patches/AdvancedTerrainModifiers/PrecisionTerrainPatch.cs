using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // ATM's precision tools have their own vertex loop instead of calling vanilla Raise/SmoothTerrain
    internal static class PrecisionTerrainPatch
    {
        internal static readonly PatchGroup<Members> Hearth = new PatchGroup<Members>(
            "Terrain.HearthBelow.Precision",
            requires: HearthTerrainPatch.Group
        );

        private static readonly MethodInfo clamp = Guard.Method(
            typeof(Mathf),
            nameof(Mathf.Clamp),
            typeof(float),
            typeof(float),
            typeof(float),
            typeof(float)
        );

        private static readonly FieldInfo levelDelta = Guard.Field(
            typeof(TerrainComp),
            "m_levelDelta",
            typeof(float[])
        );

        private static readonly FieldInfo smoothDelta = Guard.Field(
            typeof(TerrainComp),
            "m_smoothDelta",
            typeof(float[])
        );

        private static readonly FieldInfo modifiedHeight = Guard.Field(
            typeof(TerrainComp),
            "m_modifiedHeight",
            typeof(bool[])
        );

        private static readonly FieldInfo levelSetting = Guard.Field(
            typeof(TerrainOp.Settings),
            nameof(TerrainOp.Settings.m_level),
            typeof(bool)
        );

        private static readonly MethodInfo raised = Injected(nameof(Raised));
        private static readonly MethodInfo skipped = Injected(nameof(Skipped));
        private static readonly MethodInfo smoothed = Injected(nameof(Smoothed));
        private static readonly MethodInfo squareFootprint = Injected(nameof(SquareFootprint));
        private static readonly MethodInfo precisionRadius = Injected(nameof(PrecisionRadius));
        private static readonly MethodInfo precisionFlatten = Injected(nameof(PrecisionFlatten));
        private static readonly MethodInfo precisionDelta = Injected(nameof(PrecisionDelta));
        private static readonly MethodInfo stepDelta = Injected(nameof(StepDelta));
        private static readonly MethodInfo preparePlacement = Injected(nameof(PreparePlacement));

        internal sealed class Members
        {
            internal required MethodInfo FootprintOf { get; init; }
            internal required MethodInfo NewOp { get; init; }
            internal required MethodInfo VoxelOperations { get; init; }
            internal required MethodInfo FlattenAt { get; init; }
            internal required MethodInfo ClampRaise { get; init; }
            internal required FieldInfo Index { get; init; }
            internal required FieldInfo OpDepth { get; init; }
            internal required Type IndexType { get; init; }
            internal required Type IndexEnumerator { get; init; }
            internal required Type OverlayType { get; init; }
            internal required Type DigProfile { get; init; }
            internal required Type VoxelOperationType { get; init; }
            internal required Func<float> Spinner { get; init; }
            internal required Func<float, float> ClampDelta { get; init; }
            internal required Func<Vector3, float, bool, bool> Flatten { get; init; }
        }

        internal static void PrepareHearth(Assembly? terrain, Assembly? hearth)
        {
            if (Hearth.Installed)
                return;

            if (Hearth.Absent(terrain, "TerrainTools") || Hearth.Absent(hearth, "HearthBelow"))
                return;

            Guard.Build(hearth, ExpectedBuilds.HearthBelow);
            PrecisionLimitsPatch.CoreMembers core = PrecisionLimitsPatch.Terrain(terrain);
            Type operations = core.Operations;
            Type indexType = Guard.Type(terrain, "TerrainTools.Core.TerrainOperations+HeightIndex");
            Type indexEnumerator = typeof(IEnumerator<>).MakeGenericType(indexType);
            FieldInfo index = Guard.Field(indexType, "Index", typeof(int));

            MethodInfo smooth = Guard.Method(
                operations,
                "PreciseSmoothTerrain",
                typeof(void),
                typeof(TerrainComp),
                typeof(Vector3)
            );

            Type world = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelWorld");
            Type op = Guard.Type(hearth, "HearthBelow.VoxelMagic.CarveOp");
            Type opType = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelOpType");
            FieldInfo opDepth = Guard.Field(op, "Depth", typeof(float));
            Type route = Guard.Type(hearth, "HearthBelow.Patches.TerrainComp_InternalDoOperation_Patch");
            Type placement = Guard.Type(hearth, "HearthBelow.Patches.TerrainOp_Awake_Patch");
            Type groundSpinner = Guard.Type(terrain, "TerrainTools.Core.GroundLevelSpinner");
            Type overlayType = Guard.Type(terrain, "TerrainTools.Visualization.OverlayVisualizer");
            Type digProfile = Guard.Type(hearth, "HearthBelow.Digging.DigProfile");

            Func<float> spinner = AccessTools.MethodDelegate<Func<float>>(
                Guard.Getter(groundSpinner, "Value", typeof(float))
            );

            MethodInfo footprintOf = Guard.Method(world, "ShapeOf", typeof(byte), typeof(bool));
            MethodInfo newOp = Guard.Method(world, "NewOp", op, opType, typeof(byte), typeof(Vector3), typeof(float));

            MethodInfo voxelOperations = Guard.Method(
                route,
                "ApplyAsVoxelOps",
                typeof(void),
                typeof(Vector3),
                typeof(TerrainOp.Settings)
            );

            MethodInfo hearthAwake = Guard.Method(placement, "Prefix", typeof(void), typeof(TerrainOp));

            MethodInfo voxelRaise = Guard.Method(
                world,
                "RaiseAt",
                typeof(bool),
                typeof(Vector3),
                typeof(float),
                typeof(float),
                typeof(float),
                typeof(bool)
            );

            MethodInfo voxelSmooth = Guard.Method(
                world,
                "SmoothAt",
                typeof(bool),
                typeof(Vector3),
                typeof(float),
                typeof(float)
            );

            MethodInfo flattenAt = Guard.Method(
                world,
                "FlattenAt",
                typeof(bool),
                typeof(Vector3),
                typeof(float),
                typeof(bool)
            );

            Func<Vector3, float, bool, bool> flatten = AccessTools.MethodDelegate<Func<Vector3, float, bool, bool>>(
                flattenAt
            );

            MethodInfo receiveCarve = Guard.Method(
                world,
                "RPC_Carve",
                typeof(void),
                typeof(TerrainComp),
                typeof(long),
                typeof(ZPackage)
            );

            MethodInfo clampRaise = Guard.Method(world, "ClampRaiseDelta", typeof(float), typeof(float));
            Func<float, float> clampDelta = AccessTools.MethodDelegate<Func<float, float>>(clampRaise);

            Hearth.State = new Members
            {
                FootprintOf = footprintOf,
                NewOp = newOp,
                VoxelOperations = voxelOperations,
                FlattenAt = flattenAt,
                ClampRaise = clampRaise,
                Index = index,
                OpDepth = opDepth,
                IndexType = indexType,
                IndexEnumerator = indexEnumerator,
                OverlayType = overlayType,
                DigProfile = digProfile,
                VoxelOperationType = op,
                Spinner = spinner,
                ClampDelta = clampDelta,
                Flatten = flatten,
            };

            Rewrite(core.Raise, RewriteRaise);
            Rewrite(smooth, RewriteSmooth);
            Hearth.Transpiler(voxelRaise, RewriteVoxelRaise);
            Hearth.Transpiler(voxelSmooth, RewriteVoxelSmooth);
            Hearth.Transpiler(receiveCarve, RewriteReceivedCarve);
            Hearth.Transpiler(hearthAwake, RewritePlacement);
        }

        private static void Rewrite(MethodInfo target, Delegate rewrite)
        {
            Hearth.Prefix(target, Begin);
            Hearth.Transpiler(target, rewrite);
            Hearth.Finalizer(target, End);
        }

        internal static void Verify() => Hearth.Confirm("precision tools also fill pickaxe cuts.");

        private static IEnumerable<CodeInstruction> RewriteRaise(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Hearth.State;
                    int site = Site(code, i => code[i].Calls(clamp));

                    int skip = Site(
                        code,
                        i =>
                            Sequence(
                                code,
                                i - 4,
                                IsLoad(1),
                                Is(OpCodes.Ldarg_2),
                                Is(OpCodes.Add),
                                IsStore(3),
                                Is(OpCodes.Ldarg_2)
                            )
                    );

                    if (
                        !Sequence(
                            code,
                            site - 11,
                            Is(OpCodes.Ldarg_0),
                            Loads(levelDelta),
                            IsLoad(6),
                            Loads(m.Index),
                            Is(OpCodes.Ldarg_0),
                            Loads(levelDelta),
                            IsLoad(6),
                            Loads(m.Index),
                            Is(OpCodes.Ldelem_R4),
                            Limit,
                            Limit,
                            Calls(clamp),
                            Is(OpCodes.Stelem_R4),
                            Is(OpCodes.Ldarg_0),
                            Loads(modifiedHeight),
                            IsLoad(6),
                            Loads(m.Index),
                            Is(OpCodes.Ldc_I4_1),
                            Is(OpCodes.Stelem_I1)
                        )
                        || skip < 0
                        || skip >= site
                        || !PrecisionLocals(__originalMethod, m)
                    )
                    {
                        return false;
                    }

                    code[site].operand = raised;

                    code.InsertRange(
                        site,
                        new[]
                        {
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldarg_1),
                            new CodeInstruction(OpCodes.Ldarg_2),
                            Load(6),
                            new CodeInstruction(OpCodes.Ldfld, m.Index),
                            Load(3),
                        }
                    );

                    code.InsertRange(
                        skip,
                        new[]
                        {
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldarg_1),
                            new CodeInstruction(OpCodes.Ldarg_2),
                            Load(6),
                            new CodeInstruction(OpCodes.Ldfld, m.Index),
                            Load(2),
                            Load(3),
                            new CodeInstruction(OpCodes.Call, skipped),
                        }
                    );

                    return true;
                }
            );

        private static IEnumerable<CodeInstruction> RewriteSmooth(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Hearth.State;
                    int site = Site(code, i => code[i].Calls(clamp));
                    if (
                        !Sequence(
                            code,
                            site - 9,
                            Is(OpCodes.Ldarg_0),
                            Loads(smoothDelta),
                            IsLoad(6),
                            Loads(m.Index),
                            IsLoad(4),
                            IsLoad(3),
                            Is(OpCodes.Add),
                            Float(-1f),
                            Float(1f),
                            Calls(clamp),
                            Is(OpCodes.Stelem_R4),
                            Is(OpCodes.Ldarg_0),
                            Loads(modifiedHeight),
                            IsLoad(6),
                            Loads(m.Index),
                            Is(OpCodes.Ldc_I4_1),
                            Is(OpCodes.Stelem_I1)
                        ) || !PrecisionLocals(__originalMethod, m)
                    )
                    {
                        return false;
                    }

                    code[site].operand = smoothed;

                    code.InsertRange(
                        site,
                        new[]
                        {
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldarg_1),
                            Load(6),
                            new CodeInstruction(OpCodes.Ldfld, m.Index),
                            Load(2),
                            Load(4),
                        }
                    );

                    return true;
                }
            );

        // -inf radius is ATM's marker for precision mode. Keep HearthBelow's op logic, just give it the square brush.
        private static IEnumerable<CodeInstruction> RewriteVoxelRaise(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Hearth.State;
                    int zero = Unique(code, i => code[i].Calls(m.FlattenAt));
                    int delta = Site(code, i => code[i].Calls(m.ClampRaise));
                    if (
                        !Sequence(
                            code,
                            zero - 3,
                            Is(OpCodes.Ldarg_0),
                            Is(OpCodes.Ldarg_1),
                            Arg4,
                            Calls(m.FlattenAt),
                            Is(OpCodes.Ret)
                        )
                        || !Sequence(
                            code,
                            delta - 1,
                            Is(OpCodes.Ldarg_2),
                            Calls(m.ClampRaise),
                            i => i.StoresField(m.OpDepth)
                        )
                        || !Locals(__originalMethod, 1, (0, m.VoxelOperationType))
                    )
                    {
                        return false;
                    }

                    code[zero].operand = precisionFlatten;
                    code[delta].operand = precisionDelta;
                    code.Insert(delta, new CodeInstruction(OpCodes.Ldarg_1));
                    return RewriteVoxelFootprint(code, Is(OpCodes.Ldc_I4_5), Arg4);
                }
            );

        private static IEnumerable<CodeInstruction> RewriteVoxelSmooth(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code => RewriteVoxelFootprint(code, Is(OpCodes.Ldc_I4_4), Is(OpCodes.Ldc_I4_0))
            );

        // Whoever owns the ground clamps the step a second time
        private static IEnumerable<CodeInstruction> RewriteReceivedCarve(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Hearth.State;
                    int site = Site(code, i => code[i].Calls(m.ClampRaise));
                    if (!Sequence(code, site - 1, Loads(m.OpDepth), Calls(m.ClampRaise), i => i.StoresField(m.OpDepth)))
                        return false;

                    code[site].operand = stepDelta;
                    return true;
                }
            );

        private static bool RewriteVoxelFootprint(
            List<CodeInstruction> code,
            Func<CodeInstruction, bool> kind,
            Func<CodeInstruction, bool> square
        )
        {
            Members m = Hearth.State;
            int site = Site(code, i => code[i].Calls(m.FootprintOf));
            if (
                !Sequence(
                    code,
                    site - 2,
                    kind,
                    square,
                    Calls(m.FootprintOf),
                    Is(OpCodes.Ldarg_0),
                    Is(OpCodes.Ldarg_1),
                    Plain(Float(.5f)),
                    Float(6f),
                    Calls(clamp),
                    Calls(m.NewOp)
                )
            )
            {
                return false;
            }

            code.Insert(site + 3, new CodeInstruction(OpCodes.Call, precisionRadius));

            code.InsertRange(
                site,
                new[] { new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Call, squareFootprint) }
            );

            return true;
        }

        // Local placement hits this before ATM's deserializer tags precision settings
        private static IEnumerable<CodeInstruction> RewritePlacement(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Hearth.State;
                    int site = Site(code, i => code[i].Calls(m.VoxelOperations));
                    if (
                        !Sequence(
                            code,
                            site - 2,
                            IsLoad(0),
                            IsLoad(1),
                            Calls(m.VoxelOperations),
                            IsLoad(1),
                            Is(OpCodes.Ldc_I4_0),
                            i => i.StoresField(levelSetting)
                        )
                        || !Locals(
                            __originalMethod,
                            3,
                            (0, typeof(Vector3)),
                            (1, typeof(TerrainOp.Settings)),
                            (2, m.DigProfile)
                        )
                    )
                    {
                        return false;
                    }

                    code.InsertRange(
                        site,
                        new[]
                        {
                            new CodeInstruction(OpCodes.Dup),
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Call, preparePlacement),
                        }
                    );

                    return true;
                }
            );

        private static bool PrecisionLocals(MethodBase method, Members m) =>
            Locals(
                method,
                7,
                (0, typeof(int)),
                (1, typeof(float)),
                (2, typeof(float)),
                (3, typeof(float)),
                (4, typeof(float)),
                (5, m.IndexEnumerator),
                (6, m.IndexType)
            );

        private static bool Arg4(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldarg_S
            && (
                instruction.operand is ParameterInfo parameter
                    ? parameter.Position == 4
                    : Equals(instruction.operand, (byte)4)
            );

        private static CodeInstruction Load(int slot) => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot);

        private static MethodInfo Injected(string name) =>
            AccessTools.DeclaredMethod(typeof(PrecisionTerrainPatch), name);

        private static IEnumerable<CodeInstruction> Transpile(
            IEnumerable<CodeInstruction> instructions,
            MethodBase method,
            Func<List<CodeInstruction>, bool> edit
        ) => Hearth.Transpile(method, instructions, "precision tool IL changed on " + method.Name, edit);

        private static float Raised(
            float value,
            float minimum,
            float maximum,
            TerrainComp comp,
            Vector3 target,
            float step,
            int vertex,
            float height
        )
        {
            float result = Mathf.Clamp(value, minimum, maximum);

            if (Ready)
            {
                HearthTerrainPatch.PrecisionRaise(
                    comp,
                    target,
                    step,
                    vertex,
                    comp.transform.position.y + height + result - value
                );
            }

            return result;
        }

        private static void Skipped(
            TerrainComp comp,
            Vector3 target,
            float step,
            int vertex,
            float height,
            float requested
        )
        {
            if (Ready && requested < height)
            {
                HearthTerrainPatch.PrecisionRaise(comp, target, step, vertex, comp.transform.position.y + height);
            }
        }

        private static float Smoothed(
            float value,
            float minimum,
            float maximum,
            TerrainComp comp,
            Vector3 target,
            int vertex,
            float height,
            float previous
        )
        {
            float result = Mathf.Clamp(value, minimum, maximum);

            if (Ready)
            {
                HearthTerrainPatch.PrecisionSmooth(
                    comp,
                    target,
                    vertex,
                    comp.transform.position.y + height + result - previous
                );
            }

            return result;
        }

        private static bool Ready => Hearth.Enabled;

        private static bool SquareFootprint(bool square, float radius) =>
            square || (Ready && float.IsNegativeInfinity(radius));

        private static float PrecisionRadius(float radius) => Ready && float.IsNegativeInfinity(radius) ? 1f : radius;

        private static bool PrecisionFlatten(Vector3 point, float radius, bool square)
        {
            Members m = Hearth.State;

            if (Ready && float.IsNegativeInfinity(radius))
                return false;

            return m.Flatten(point, radius, square);
        }

        private static float PrecisionDelta(float delta, float radius) =>
            float.IsNegativeInfinity(radius) ? StepDelta(delta) : Hearth.State.ClampDelta(delta);

        // ATM's wheel moves in 0.05 m steps and HearthBelow won't go below 0.1.
        // Other players send this too, so anything smaller still gets clamped.
        private static float StepDelta(float delta) =>
            Ready && delta >= .05f && delta < .1f ? delta : Hearth.State.ClampDelta(delta);

        private static void PreparePlacement(TerrainOp.Settings settings, TerrainOp operation)
        {
            Members m = Hearth.State;
            if (!Ready || !operation.GetComponentInChildren(m.OverlayType))
                return;

            if (settings.m_smooth)
                settings.m_smoothRadius = float.NegativeInfinity;

            if (settings.m_raise && settings.m_raiseDelta >= 0f)
            {
                settings.m_raiseRadius = float.NegativeInfinity;
                settings.m_raiseDelta = m.Spinner();
            }
        }

        private static void Begin(out bool __state)
        {
            __state = Ready;
            if (__state)
                HearthTerrainPatch.Begin();
        }

        private static Exception? End(Exception? __exception, bool __state) =>
            __state ? HearthTerrainPatch.End(__exception) : __exception;
    }
}
