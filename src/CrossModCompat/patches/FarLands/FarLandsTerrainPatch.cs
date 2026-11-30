using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using UnityEngine;
using static CrossModCompat.ILMatch;
using CecilOpCodes = Mono.Cecil.Cil.OpCodes;
using EmitOpCodes = System.Reflection.Emit.OpCodes;

namespace CrossModCompat
{
    internal static class FarLandsTerrainPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("Terrain.FarLands");

        private static readonly MethodInfo clamp = Guard.Method(
            typeof(Mathf),
            nameof(Mathf.Clamp),
            typeof(float),
            typeof(float),
            typeof(float),
            typeof(float)
        );

        private static readonly MethodInfo apply = Guard.Method(
            typeof(TerrainComp),
            nameof(TerrainComp.ApplyToHeightmap),
            typeof(void),
            typeof(Texture2D),
            typeof(List<float>),
            typeof(float[]),
            typeof(float[]),
            typeof(Heightmap)
        );

        private static readonly MethodInfo readBounds = AccessTools.DeclaredMethod(
            typeof(FarLandsTerrainPatch),
            nameof(ReadBounds)
        );

        private static readonly MethodInfo clampDelta = AccessTools.DeclaredMethod(
            typeof(FarLandsTerrainPatch),
            nameof(ClampDelta)
        );

        private static readonly MethodInfo cacheIdentity = AccessTools.DeclaredMethod(
            typeof(FarLandsTerrainPatch),
            nameof(CacheIdentity)
        );

        internal sealed class Members
        {
            internal required MethodInfo Sum { get; init; }
            internal required MethodInfo OpenBuildings { get; init; }
            internal required Func<float> MinDistance { get; init; }
            internal required Func<float> MaxOffset { get; init; }

            // HeightmapUnlimited's getters, or null where the game still loads 8f
            internal required MethodInfo? MinGetter { get; init; }
            internal required MethodInfo? MaxGetter { get; init; }
            internal required FieldInfo Path { get; init; }
            internal required FieldInfo Identity { get; init; }
            internal required FieldInfo Codec { get; init; }
            internal required FieldInfo Seed { get; init; }
            internal required FieldInfo Uid { get; init; }
        }

        private readonly struct ClampBounds
        {
            internal readonly bool Active;
            internal readonly float Lower;
            internal readonly float Upper;

            internal ClampBounds(float lower, float upper)
            {
                Active = true;
                Lower = lower;
                Upper = upper;
            }
        }

        internal static void Prepare(Assembly? farlands, Assembly? unlimited)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(farlands, "FarLands") || Group.OnServer())
                return;

            Guard.Build(farlands, ExpectedBuilds.FarLands);
            Guard.Build(typeof(TerrainComp).Assembly, ExpectedBuilds.ValheimClient);
            MethodInfo? minGetter = null;
            MethodInfo? maxGetter = null;
            Func<float> minDistance = () => 8f;
            Func<float> maxOffset = () => 8f;

            if (unlimited != null)
            {
                Guard.Build(unlimited, ExpectedBuilds.HeightmapUnlimited);
                Type main = Guard.Type(unlimited, "Digitalroot.HeightmapUnlimitedJvL.Main");
                minGetter = Guard.Method(main, "MinAbs", typeof(float));
                maxGetter = Guard.Method(main, "Max", typeof(float));
                minDistance = AccessTools.MethodDelegate<Func<float>>(minGetter);
                maxOffset = AccessTools.MethodDelegate<Func<float>>(maxGetter);
            }

            Type edit = Guard.Type(farlands, "FarLands.ZoneEdit");
            Type data = Guard.Type(farlands, "FarLands.TerrainCompData");
            MethodInfo parse = Guard.Method(data, "Parse", edit, typeof(int), typeof(int), typeof(byte[]));
            MethodInfo sum = Guard.Method(data, "Delta", typeof(float), typeof(float), typeof(float));

            MethodInfo worldIdentity = Guard.Method(
                Guard.Type(farlands, "FarLands.WorldIdentity"),
                "Of",
                typeof(string),
                Guard.Type(farlands, "FarLands.WorldSampler"),
                typeof(WorldGenerator),
                typeof(int),
                typeof(float)
            );

            Type closure = Guard.Type(farlands, "FarLands.FarBuildings+<>c__DisplayClass85_1");
            Type cell = Guard.Type(farlands, "FarLands.BuildingCell");
            Type cellCodec = Guard.Type(farlands, "FarLands.BuildingCodec");
            Type store = Guard.Type(farlands, "FarLands.TileStore`1").MakeGenericType(cell);
            MethodInfo buildings = Guard.Method(closure, "<.ctor>b__4", store);
            FieldInfo path = Guard.Field(closure, "path", typeof(string));
            FieldInfo identity = Guard.Field(closure, "identity", typeof(string));
            FieldInfo seed = Guard.Field(closure, "seed", typeof(int));
            FieldInfo uid = Guard.Field(closure, "uid", typeof(long));
            FieldInfo codec = Guard.Field(cellCodec, "Instance", cellCodec);

            MethodInfo openBuildings = AccessTools
                .DeclaredMethod(Guard.Type(farlands, "FarLands.TileStore"), "Open")
                .MakeGenericMethod(cell);

            if (
                !openBuildings.IsStatic
                || openBuildings.ReturnType != store
                || !openBuildings
                    .GetParameters()
                    .Select(p => p.ParameterType)
                    .SequenceEqual(
                        new[]
                        {
                            typeof(string),
                            typeof(string),
                            Guard.Type(farlands, "FarLands.ITileCodec`1").MakeGenericType(cell),
                            typeof(int),
                            typeof(long),
                            typeof(string),
                        }
                    )
            )
                throw new MissingMethodException("FarLands.TileStore", "Open");

            Group.State = new Members
            {
                Sum = sum,
                OpenBuildings = openBuildings,
                MinDistance = minDistance,
                MaxOffset = maxOffset,
                MinGetter = minGetter,
                MaxGetter = maxGetter,
                Path = path,
                Identity = identity,
                Codec = codec,
                Seed = seed,
                Uid = uid,
            };

            Group.ILManipulator(parse, RewriteParse);
            Group.Transpiler(buildings, RewriteBuildings);
            Group.Postfix(worldIdentity, WorldIdentity);
        }

        internal static void Verify() =>
            Group.Confirm(
                "FarLands distant terrain uses extended height limits.",
                () =>
                {
                    if (!GameLimitsWindow(PatchProcessor.GetCurrentInstructions(apply), Group.State))
                        Group.Fail("game limits verification failed");
                }
            );

        // HarmonyX's transpiler chokes on the exception filter in Parse, so patch the Cecil IL directly
        private static void RewriteParse(ILContext il, MethodBase original) =>
            Group.Manipulate(
                original,
                il,
                "FarLands terrain decoder IL changed",
                context =>
                {
                    Members m = Group.State;
                    if (
                        !MatchDecoder(
                            context,
                            m.Sum,
                            out Instruction? store,
                            out VariableDefinition? level,
                            out VariableDefinition? smooth
                        )
                    )
                        return false;

                    var bounds = new VariableDefinition(context.Import(typeof(ClampBounds)));
                    context.Body.Variables.Add(bounds);

                    var cursor = new ILCursor(context);
                    _ = cursor.Goto(0, MoveType.Before);
                    _ = cursor.Emit(CecilOpCodes.Call, context.Import(readBounds));
                    _ = cursor.Emit(CecilOpCodes.Stloc, bounds);

                    _ = cursor.Goto(store, MoveType.Before);
                    _ = cursor.Emit(CecilOpCodes.Ldloc, level);
                    _ = cursor.Emit(CecilOpCodes.Ldloc, smooth);
                    _ = cursor.Emit(CecilOpCodes.Ldloc, bounds);
                    _ = cursor.Emit(CecilOpCodes.Call, context.Import(clampDelta));
                    return true;
                }
            );

        private static bool MatchDecoder(
            ILContext il,
            MethodInfo sum,
            [NotNullWhen(true)] out Instruction? store,
            [NotNullWhen(true)] out VariableDefinition? level,
            [NotNullWhen(true)] out VariableDefinition? smooth
        )
        {
            store = null;
            level = null;
            smooth = null;

            Mono.Collections.Generic.Collection<Instruction> instructions = il.Instrs;
            if (instructions.Count < 6)
                return false;

            HashSet<Instruction> branches = BranchTargets(instructions);
            if (branches.Contains(instructions[0]))
                return false;

            int site = UniqueDeltaCall(instructions, sum);
            if (site < 4 || site + 1 >= instructions.Count)
                return false;

            HashSet<Instruction> boundaries = HandlerBoundaries(il.Body.ExceptionHandlers);
            Instruction call = instructions[site];
            Instruction stelem = instructions[site + 1];

            if (stelem.OpCode != CecilOpCodes.Stelem_R4)
                return false;

            if (
                branches.Contains(call)
                || branches.Contains(stelem)
                || boundaries.Contains(call)
                || boundaries.Contains(stelem)
            )
                return false;

            if (
                !LoadsLocal(il, instructions[site - 4], "System.Single[]", out _)
                || !LoadsLocal(il, instructions[site - 3], "System.Int32", out _)
                || !LoadsLocal(il, instructions[site - 2], "System.Single", out level)
                || !LoadsLocal(il, instructions[site - 1], "System.Single", out smooth)
            )
                return false;

            if (level.Index == smooth.Index)
                return false;

            store = stelem;
            return true;
        }

        private static int UniqueDeltaCall(
            Mono.Collections.Generic.Collection<Instruction> instructions,
            MethodInfo sum
        )
        {
            int site = -1;
            for (int i = 0; i < instructions.Count; i++)
            {
                if (!CallsDelta(instructions[i], sum))
                    continue;

                if (site >= 0)
                    return -1;

                site = i;
            }

            return site;
        }

        private static bool CallsDelta(Instruction instruction, MethodInfo sum)
        {
            if (instruction.OpCode != CecilOpCodes.Call || instruction.Operand is not MethodReference target)
                return false;

            if (target.Name != sum.Name || target.DeclaringType?.FullName != sum.DeclaringType?.FullName)
                return false;

            return target.Parameters.Count == 2
                && target.Parameters[0].ParameterType.FullName == "System.Single"
                && target.Parameters[1].ParameterType.FullName == "System.Single"
                && target.ReturnType.FullName == "System.Single";
        }

        private static HashSet<Instruction> BranchTargets(Mono.Collections.Generic.Collection<Instruction> instructions)
        {
            var targets = new HashSet<Instruction>();
            foreach (Instruction instruction in instructions)
                AddBranchTarget(targets, instruction);

            return targets;
        }

        private static void AddBranchTarget(HashSet<Instruction> targets, Instruction instruction)
        {
            if (instruction.Operand is Instruction single)
                _ = targets.Add(single);
            else if (instruction.Operand is ILLabel { Target: { } labeled })
                _ = targets.Add(labeled);
            else if (instruction.Operand is Instruction[] list)
            {
                foreach (Instruction item in list)
                    _ = targets.Add(item);
            }
            else if (instruction.Operand is ILLabel[] labels)
            {
                foreach (ILLabel item in labels)
                    Add(targets, item.Target);
            }
        }

        private static HashSet<Instruction> HandlerBoundaries(
            Mono.Collections.Generic.Collection<ExceptionHandler> handlers
        )
        {
            var boundaries = new HashSet<Instruction>();
            foreach (ExceptionHandler handler in handlers)
            {
                Add(boundaries, handler.TryStart);
                Add(boundaries, handler.TryEnd);
                Add(boundaries, handler.HandlerStart);
                Add(boundaries, handler.HandlerEnd);
                Add(boundaries, handler.FilterStart);
            }

            return boundaries;
        }

        private static void Add(HashSet<Instruction> set, Instruction? instruction)
        {
            if (instruction != null)
                _ = set.Add(instruction);
        }

        private static bool LoadsLocal(
            ILContext il,
            Instruction instruction,
            string expectedType,
            [NotNullWhen(true)] out VariableDefinition? variable
        )
        {
            variable = null;
            int index = LocalIndex(instruction);
            Mono.Collections.Generic.Collection<VariableDefinition> locals = il.Body.Variables;

            if (index < 0 || index >= locals.Count)
                return false;

            VariableDefinition candidate = locals[index];
            if (candidate.VariableType.FullName != expectedType)
                return false;

            variable = candidate;
            return true;
        }

        private static int LocalIndex(Instruction instruction)
        {
            if (instruction.OpCode == CecilOpCodes.Ldloc_0)
                return 0;

            if (instruction.OpCode == CecilOpCodes.Ldloc_1)
                return 1;

            if (instruction.OpCode == CecilOpCodes.Ldloc_2)
                return 2;

            if (instruction.OpCode == CecilOpCodes.Ldloc_3)
                return 3;

            if (
                (instruction.OpCode == CecilOpCodes.Ldloc_S || instruction.OpCode == CecilOpCodes.Ldloc)
                && instruction.Operand is VariableDefinition found
            )
                return found.Index;

            return -1;
        }

        private static ClampBounds ReadBounds() =>
            Group.Active(out Members? m) ? new ClampBounds(-m.MinDistance(), m.MaxOffset()) : default;

        private static float ClampDelta(float original, float level, float smooth, ClampBounds bounds)
        {
            if (!bounds.Active)
                return original;

            float sum = level + smooth;
            return float.IsNaN(sum) || float.IsInfinity(sum) ? original : Mathf.Clamp(sum, bounds.Lower, bounds.Upper);
        }

        private static bool GameLimitsWindow(List<CodeInstruction> code, Members m)
        {
            int site = Site(code, i => code[i].Calls(clamp));
            return Locals(apply, 11, (4, typeof(float)), (5, typeof(float)), (6, typeof(float)), (7, typeof(float)))
                && Sequence(
                    code,
                    site - 12,
                    IsLoad(4),
                    Is(EmitOpCodes.Add),
                    IsLoad(5),
                    Is(EmitOpCodes.Add),
                    IsStore(7),
                    IsLoad(7),
                    IsLoad(6),
                    Bound(m.MinGetter),
                    Is(EmitOpCodes.Sub),
                    IsLoad(6),
                    Bound(m.MaxGetter),
                    Is(EmitOpCodes.Add),
                    Calls(clamp),
                    IsStore(7)
                );
        }

        private static Func<CodeInstruction, bool> Bound(MethodInfo? getter) =>
            getter == null ? Float(8f) : Calls(getter);

        private static IEnumerable<CodeInstruction> RewriteBuildings(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "decoder or cache identity IL changed",
                code =>
                {
                    Members m = Group.State;
                    int site = Site(code, i => code[i].LoadsField(m.Codec));
                    if (
                        !Locals(__originalMethod, 0)
                        || code.Count != 12
                        || site != 4
                        || !Sequence(
                            code,
                            0,
                            Is(EmitOpCodes.Ldarg_0),
                            Loads(m.Path),
                            Is(EmitOpCodes.Ldarg_0),
                            Loads(m.Identity),
                            Loads(m.Codec),
                            Is(EmitOpCodes.Ldarg_0),
                            Loads(m.Seed),
                            Is(EmitOpCodes.Ldarg_0),
                            Loads(m.Uid),
                            i => i.Is(EmitOpCodes.Ldstr, "buildings"),
                            Calls(m.OpenBuildings),
                            Is(EmitOpCodes.Ret)
                        )
                    )
                        return false;

                    code.Insert(site, new CodeInstruction(EmitOpCodes.Call, cacheIdentity));
                    return true;
                }
            );

        // Terrain and forest share WorldIdentity.
        // Buildings key off their own identity arg so RewriteBuildings handles that one.
        // "dnc-terrain2" is left over from DeepNorthCompat, renaming it would make everyone rebuild their caches.
        private static string CacheIdentity(string original) =>
            Group.Active(out Members? m)
                ? FormattableString.Invariant($"{original}|dnc-terrain2|{-m.MinDistance():R}|{m.MaxOffset():R}")
                : original;

        private static void WorldIdentity(ref string __result) => __result = CacheIdentity(__result);
    }
}
