using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace CrossModCompat
{
    // Decodes our fill records inside HearthBelow's voxel code.
    // Kept apart from the tool rewrites so saved fills stay readable even if a tool transpiler breaks later
    internal static class HearthReplayPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>(
            "Terrain.HearthBelow.Replay",
            "saved terrain repairs replay as the original pickaxe cuts"
        );

        // Custom CarveOp using an unused Type byte (200) so HearthBelow serializes/merges/restores it for free
        // and silently ignores it if someone loads the world without CMC.
        // Sequence packs "DNC\x01" + float offset bits.
        // The tag is left over from DeepNorthCompat, don't change it or old worlds lose their fills.
        private const byte RepairType = 200;
        private const long RepairTag = 0x444E4301L;

        private static readonly MethodInfo repairBounds = AccessTools.DeclaredMethod(
            typeof(HearthReplayPatch),
            nameof(RepairBounds)
        );

        private static readonly MethodInfo repairDensity = AccessTools.DeclaredMethod(
            typeof(HearthReplayPatch),
            nameof(RepairDensity)
        );

        internal delegate int ReadCall(byte[] bytes, out IList ops);

        internal sealed class Members
        {
            internal required Func<Heightmap, object> GetZone { get; init; }
            internal required Func<TerrainComp, long, bool> Sync { get; init; }
            internal required Func<Vector3, long> ZoneKey { get; init; }
            internal required Func<int> NewId { get; init; }
            internal required Action<object> EnsureDensity { get; init; }
            internal required Action<object?> Rush { get; init; }
            internal required ReadCall Read { get; init; }
            internal required Func<object, byte[]> Serialize { get; init; }
            internal required Func<Vector3, float, long, object> Encode { get; init; }
            internal required Func<object, Vector3> PointOf { get; init; }
            internal required Action<object, int> SetId { get; init; }
            internal required Func<object, object, bool> ApplyOp { get; init; }
            internal required Action<Heightmap, object> DirtyNeighbors { get; init; }
            internal required AccessTools.FieldRef<object, float[]> Density { get; init; }
            internal required AccessTools.FieldRef<object, Vector3> Origin { get; init; }
            internal required AccessTools.FieldRef<object, float> Spacing { get; init; }
            internal required AccessTools.FieldRef<object, int> Nx { get; init; }
            internal required AccessTools.FieldRef<object, int> Ny { get; init; }
            internal required AccessTools.FieldRef<object, int> Nz { get; init; }
            internal required AccessTools.FieldRef<object, int> OwnedX { get; init; }
            internal required AccessTools.FieldRef<object, int> OwnedZ { get; init; }
            internal required Func<object, int, int, float> HeightAt { get; init; }
            internal required FieldInfo OpSequence { get; init; }
            internal required FieldInfo OpType { get; init; }
            internal required FieldInfo OpPoint { get; init; }
            internal required FieldInfo FloorHeight { get; init; }
            internal required AccessTools.FieldRef<ConfigEntry<int>> Cap { get; init; }
            internal required int DataKey { get; init; }
        }

        private static bool applying;

        internal static void Prepare(Assembly? hearth)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(hearth, "HearthBelow"))
                return;

            Guard.Build(hearth, ExpectedBuilds.HearthBelow);
            Guard.Build(typeof(TerrainComp).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type world = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelWorld");
            Type zone = Guard.Type(hearth, "HearthBelow.VoxelMagic.VoxelZone");
            Type op = Guard.Type(hearth, "HearthBelow.VoxelMagic.CarveOp");
            Type data = Guard.Type(hearth, "HearthBelow.VoxelMagic.CarveData");
            Type plugin = Guard.Type(hearth, "HearthBelow.HearthBelowPlugin");
            Type list = typeof(List<>).MakeGenericType(op);

            if (!op.IsValueType)
                throw new NotSupportedException("HearthBelow CarveOp is no longer a value type.");

            Func<Heightmap, object> getZone = ModAccess.Call<Func<Heightmap, object>>(
                Guard.Method(world, "GetZone", zone, typeof(Heightmap))
            );

            Func<TerrainComp, long, bool> sync = ModAccess.Call<Func<TerrainComp, long, bool>>(
                Guard.Method(world, "TryApplyData", typeof(bool), typeof(TerrainComp), typeof(long))
            );

            Func<Vector3, long> zoneKey = ModAccess.Call<Func<Vector3, long>>(
                Guard.Method(world, "ZoneKey", typeof(long), typeof(Vector3))
            );

            Func<int> newId = ModAccess.Call<Func<int>>(Guard.Method(world, "NewOpId", typeof(int)));
            MethodInfo dirty = Guard.Method(world, "DirtyNeighborsForOp", typeof(void), typeof(Heightmap), op);
            Type integerRef = typeof(int).MakeByRefType();

            MethodInfo bounds = Guard.Method(
                zone,
                "ComputeOpBounds",
                typeof(bool),
                op,
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(bool),
                integerRef,
                integerRef,
                integerRef,
                integerRef,
                integerRef,
                integerRef
            );

            MethodInfo applyDensity = Guard.Method(
                zone,
                "ApplyOpDensity",
                typeof(bool),
                op,
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(bool)
            );

            Action<object> ensureDensity = ModAccess.Call<Action<object>>(
                Guard.Method(zone, "EnsureDensity", typeof(void))
            );

            Func<object, int, int, float> heightAt = ModAccess.Call<Func<object, int, int, float>>(
                Guard.Method(zone, "H", typeof(float), typeof(int), typeof(int))
            );

            MethodInfo apply = Guard.Method(zone, "ApplyOp", typeof(bool), op);
            Action<object?> rush = ModAccess.Call<Action<object?>>(Guard.Method(zone, "Rush", typeof(void)));

            MethodInfo readMethod = Guard.Method(
                data,
                "Read",
                Guard.Type(hearth, "HearthBelow.VoxelMagic.CarveDataState"),
                typeof(byte[]),
                list.MakeByRefType()
            );

            ReadCall read = ModAccess.Call<ReadCall>(readMethod);

            Func<object, byte[]> serialize = ModAccess.Call<Func<object, byte[]>>(
                Guard.Method(data, "Serialize", typeof(byte[]), list)
            );

            int dataKey = AccessTools.StaticFieldRefAccess<int>(Guard.Field(data, "ZdoKey", typeof(int)))();

            AccessTools.FieldRef<ConfigEntry<int>> cap = AccessTools.StaticFieldRefAccess<ConfigEntry<int>>(
                Guard.Field(plugin, "MaxOpsPerZone", typeof(ConfigEntry<int>))
            );

            AccessTools.FieldRef<object, float[]> density = Ref<float[]>(zone, "Density");
            AccessTools.FieldRef<object, Vector3> origin = Ref<Vector3>(zone, "Origin");
            AccessTools.FieldRef<object, int> nx = Ref<int>(zone, "NX");
            AccessTools.FieldRef<object, int> ny = Ref<int>(zone, "NY");
            AccessTools.FieldRef<object, int> nz = Ref<int>(zone, "NZ");
            AccessTools.FieldRef<object, float> spacing = Ref<float>(zone, "HorizontalSpacing");
            AccessTools.FieldRef<object, int> ownedX = Ref<int>(zone, "_ownedMaximumX");
            AccessTools.FieldRef<object, int> ownedZ = Ref<int>(zone, "_ownedMaximumZ");
            FieldInfo opId = Guard.Field(op, "Id", typeof(int));
            FieldInfo opRadius = Guard.Field(op, "Radius", typeof(float));
            FieldInfo opSequence = Guard.Field(op, "Sequence", typeof(long));
            FieldInfo opType = Guard.Field(op, "Type", typeof(byte));
            FieldInfo opPoint = Guard.Field(op, "Point", typeof(Vector3));
            FieldInfo floorHeight = Guard.Field(op, "FloorHeight", typeof(float));

            // CarveOp is a struct with no matching ctor.
            // Emit a small builder once instead of boxing/reflecting per vertex.
            Func<Vector3, float, long, object> encode = ModAccess.Emit<Func<Vector3, float, long, object>>(
                "CMC_HearthEncode",
                il =>
                {
                    LocalBuilder record = il.DeclareLocal(op);
                    il.Emit(OpCodes.Ldloca_S, record);
                    il.Emit(OpCodes.Initobj, op);

                    void Store(FieldInfo field, Action value)
                    {
                        il.Emit(OpCodes.Ldloca_S, record);
                        value();
                        il.Emit(OpCodes.Stfld, field);
                    }

                    Store(opType, () => il.Emit(OpCodes.Ldc_I4, (int)RepairType));
                    Store(opPoint, () => il.Emit(OpCodes.Ldarg_0));
                    Store(opRadius, () => il.Emit(OpCodes.Ldc_R4, 0.5f));
                    Store(floorHeight, () => il.Emit(OpCodes.Ldarg_1));
                    Store(opSequence, () => il.Emit(OpCodes.Ldarg_2));
                    il.Emit(OpCodes.Ldloc, record);
                    il.Emit(OpCodes.Box, op);
                    il.Emit(OpCodes.Ret);
                }
            );

            Func<object, object, bool> applyOp = ModAccess.Call<Func<object, object, bool>>(apply);
            Action<Heightmap, object> dirtyNeighbors = ModAccess.Call<Action<Heightmap, object>>(dirty);

            Group.State = new Members
            {
                GetZone = getZone,
                Sync = sync,
                ZoneKey = zoneKey,
                NewId = newId,
                EnsureDensity = ensureDensity,
                HeightAt = heightAt,
                Rush = rush,
                Read = read,
                Serialize = serialize,
                Cap = cap,
                DataKey = dataKey,
                Density = density,
                Origin = origin,
                Nx = nx,
                Ny = ny,
                Nz = nz,
                Spacing = spacing,
                OwnedX = ownedX,
                OwnedZ = ownedZ,
                OpSequence = opSequence,
                OpType = opType,
                OpPoint = opPoint,
                FloorHeight = floorHeight,
                Encode = encode,
                PointOf = ModAccess.BoxedGetter<Vector3>(opPoint),
                SetId = ModAccess.BoxedSetter<int>(opId),
                ApplyOp = applyOp,
                DirtyNeighbors = dirtyNeighbors,
            };

            Group.Transpiler(bounds, RewriteBounds);
            Group.Transpiler(applyDensity, RewriteDensity);
        }

        internal static AccessTools.FieldRef<object, T> Ref<T>(Type type, string name) =>
            AccessTools.FieldRefAccess<object, T>(Guard.Field(type, name, typeof(T)));

        internal static void Verify() => Group.Confirm("saved terrain repairs fill their pickaxe cuts.");

        // Let HearthBelow compute X/Z columns normally, then at every ret check if op.Type == RepairType
        // and hand off Y bounds to RepairBounds (normal ops just ret immediately without an extra call)
        private static IEnumerable<CodeInstruction> RewriteBounds(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod,
            ILGenerator generator
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Group.State;

                    if (
                        !Parameters(
                            __originalMethod,
                            "operation",
                            "minimumColumnX",
                            "maximumColumnX",
                            "minimumColumnZ",
                            "maximumColumnZ",
                            "ownedOnly",
                            "minX",
                            "minY",
                            "minZ",
                            "maxX",
                            "maxY",
                            "maxZ"
                        )
                        || !code.Exists(i => i.opcode == OpCodes.Ret)
                        || code.Exists(i => i.blocks.Count > 0)
                    )
                    {
                        return false;
                    }

                    Label exit = generator.DefineLabel();
                    Label repair = generator.DefineLabel();

                    foreach (CodeInstruction ret in code.Where(i => i.opcode == OpCodes.Ret))
                    {
                        ret.opcode = OpCodes.Br;
                        ret.operand = exit;
                    }

                    List<CodeInstruction> test = IsRepair(m, OpCodes.Beq, repair);
                    test[0].labels.Add(exit);
                    code.AddRange(test);
                    code.Add(new CodeInstruction(OpCodes.Ret));
                    code.Add(new CodeInstruction(OpCodes.Pop) { labels = { repair } });
                    code.AddRange(RepairRecord(m));

                    // minX/maxX/minZ/maxZ by value, minY/maxY by ref
                    foreach (int bound in new[] { 7, 10, 9, 12 })
                    {
                        code.AddRange(new[] { Argument(bound), new CodeInstruction(OpCodes.Ldind_I4) });
                    }

                    code.AddRange(
                        new[]
                        {
                            Argument(8),
                            Argument(11),
                            new CodeInstruction(OpCodes.Call, repairBounds),
                            new CodeInstruction(OpCodes.Ret),
                        }
                    );

                    return true;
                }
            );

        // Short-circuit fill ops to RepairDensity before HearthBelow's own shape switch runs
        private static IEnumerable<CodeInstruction> RewriteDensity(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod,
            ILGenerator generator
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    Members m = Group.State;

                    if (
                        code.Count == 0
                        || !Parameters(
                            __originalMethod,
                            "operation",
                            "minimumColumnX",
                            "maximumColumnX",
                            "minimumColumnZ",
                            "maximumColumnZ",
                            "dryRun"
                        )
                    )
                    {
                        return false;
                    }

                    Label native = generator.DefineLabel();
                    code[0].labels.Add(native);
                    code.InsertRange(
                        0,
                        IsRepair(m, OpCodes.Bne_Un, native)
                            .Concat(RepairRecord(m))
                            .Concat(Enumerable.Range(2, 5).Select(Argument))
                            .Append(new CodeInstruction(OpCodes.Call, repairDensity))
                            .Append(new CodeInstruction(OpCodes.Ret))
                    );
                    return true;
                }
            );

        private static bool Parameters(MethodBase method, params string[] names) =>
            method.GetParameters().Select(p => p.Name).SequenceEqual(names);

        // Check operation.Type via ldarga so we don't copy/box the CarveOp struct
        private static List<CodeInstruction> IsRepair(Members m, OpCode branch, Label target) =>
            [
                new CodeInstruction(OpCodes.Ldarga_S, (byte)1),
                new CodeInstruction(OpCodes.Ldfld, m.OpType),
                new CodeInstruction(OpCodes.Ldc_I4, (int)RepairType),
                new CodeInstruction(branch, target),
            ];

        private static IEnumerable<CodeInstruction> RepairRecord(Members m) =>
            new[] { new CodeInstruction(OpCodes.Ldarg_0) }.Concat(
                new[] { m.OpSequence, m.OpPoint, m.FloorHeight }.SelectMany(field =>
                    new[] { new CodeInstruction(OpCodes.Ldarga_S, (byte)1), new CodeInstruction(OpCodes.Ldfld, field) }
                )
            );

        private static CodeInstruction Argument(int index) => new CodeInstruction(OpCodes.Ldarg_S, (byte)index);

        private static IEnumerable<CodeInstruction> Transpile(
            IEnumerable<CodeInstruction> instructions,
            MethodBase method,
            Func<List<CodeInstruction>, bool> edit
        ) => Group.Transpile(method, instructions, "terrain IL changed on " + method.Name, edit);

        // Apply freshly saved ops right away instead of waiting for HearthBelow's reload
        internal static void ApplyOwn(Members m, VoxelGrid grid, Heightmap map, List<object> ops)
        {
            applying = true;

            try
            {
                foreach (object operation in ops)
                {
                    m.ApplyOp(grid.Zone, operation);
                    m.DirtyNeighbors(map, operation);
                }
            }
            finally
            {
                applying = false;
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Bits
        {
            [FieldOffset(0)]
            public float Value;

            [FieldOffset(0)]
            public int Raw;
        }

        internal static long Tagged(float offset) => RepairTag << 32 | (uint)new Bits { Value = offset }.Raw;

        private struct Fill
        {
            internal int X;
            internal int Z;
            internal int First;
            internal int Last;
            internal float Target;
        }

        // While applying our own ops (ApplyOwn), the zone still has the pre-edit heightmap so just use point.y
        // On replay, derive target from the current heightmap + saved offset so later edits show through
        private static bool Decode(VoxelGrid grid, long sequence, Vector3 point, float floor, out Fill fill)
        {
            fill = default;

            if (sequence >> 32 != RepairTag)
                return false;

            float offset = new Bits { Raw = (int)sequence }.Value;
            if (
                float.IsNaN(offset)
                || float.IsInfinity(offset)
                || offset > 0
                || float.IsNaN(floor)
                || float.IsInfinity(floor)
            )
            {
                return false;
            }

            grid.Column(point, out int x, out int z);

            if (x < 0 || x >= grid.NX || z < 0 || z >= grid.NZ)
                return false;

            float target = applying ? point.y : grid.Surface(x, z) + offset;
            if (!(target > floor))
                return false;

            float bottom = grid.Origin.y;

            fill = new Fill
            {
                X = x,
                Z = z,
                Target = target,
                First = Math.Max(2, Mathf.CeilToInt(floor - bottom)),
                Last = Math.Min(grid.NY - 1, Mathf.FloorToInt(target - bottom) + 1),
            };

            return true;
        }

        private static bool RepairBounds(
            object zone,
            long sequence,
            Vector3 point,
            float floor,
            int minX,
            int maxX,
            int minZ,
            int maxZ,
            ref int minY,
            ref int maxY
        )
        {
            if (!Decode(new VoxelGrid(Group.State, zone), sequence, point, floor, out Fill fill))
                return false;

            minY = fill.First;
            maxY = fill.Last;
            return minX <= maxX && minZ <= maxZ && minY <= maxY;
        }

        // Only raises density above the cut floor, never removes material
        // (so an orphaned fill op over intact ground is a no-op)
        private static bool RepairDensity(
            object zone,
            long sequence,
            Vector3 point,
            float floor,
            int minimumColumnX,
            int maximumColumnX,
            int minimumColumnZ,
            int maximumColumnZ,
            bool dryRun
        )
        {
            Members m = Group.State;
            var grid = new VoxelGrid(m, zone);
            if (!Decode(grid, sequence, point, floor, out Fill fill))
                return false;

            int x = fill.X;
            int z = fill.Z;
            if (
                x < Math.Max(1, minimumColumnX)
                || x > Math.Min(grid.OwnedX, maximumColumnX)
                || z < Math.Max(1, minimumColumnZ)
                || z > Math.Min(grid.OwnedZ, maximumColumnZ)
                || fill.First > fill.Last
            )
            {
                return false;
            }

            // Don't allocate Density unless we actually change a sample
            float[]? values = grid.Density;
            float bottom = grid.Origin.y;
            float target = fill.Target;
            float surface = grid.Surface(x, z);
            int cell = Mathf.FloorToInt(target - bottom);

            float Sample(int y) =>
                values == null ? Mathf.Clamp(surface - (bottom + y), -8f, 8f) : values[grid.Index(x, y, z)];

            bool changed = false;
            for (int y = fill.First; y <= fill.Last; y++)
            {
                float value = Mathf.Clamp(target - bottom - y, -8f, 8f);
                // If target lands inside the floor voxel itself,
                // adjust the upper sample so the zero-crossing hits target
                if (y == fill.First && cell == fill.First - 1 && Sample(cell) > 0)
                {
                    float fraction = target - bottom - cell;
                    value = Sample(cell) * (fraction - 1f) / fraction;
                }

                if (value <= Sample(y))
                    continue;

                changed = true;

                if (dryRun)
                    return true;

                values ??= grid.Materialize();
                values[grid.Index(x, y, z)] = value;
            }

            return changed;
        }

        internal readonly struct VoxelGrid
        {
            private readonly Members m;
            internal readonly object Zone;
            internal readonly Vector3 Origin;
            internal readonly float Spacing;
            internal readonly int NX;
            internal readonly int NY;
            internal readonly int NZ;
            internal readonly int OwnedX;
            internal readonly int OwnedZ;

            internal VoxelGrid(Members m, object zone)
            {
                Zone = zone;
                Origin = m.Origin(zone);
                Spacing = m.Spacing(zone);
                NX = m.Nx(zone);
                NY = m.Ny(zone);
                NZ = m.Nz(zone);
                OwnedX = m.OwnedX(zone);
                OwnedZ = m.OwnedZ(zone);
                this.m = m;
            }

            internal float[]? Density => m.Density(Zone);

            internal float[] Materialize()
            {
                m.EnsureDensity(Zone);
                return m.Density(Zone);
            }

            internal int Index(int x, int y, int z) => (y * NZ + z) * NX + x;

            internal bool Owns(int x, int z) => x >= 1 && x <= OwnedX && z >= 1 && z <= OwnedZ;

            internal float Surface(int x, int z) => m.HeightAt(Zone, x, z);

            internal void Column(Vector3 point, out int x, out int z)
            {
                x = Mathf.RoundToInt((point.x - Origin.x) / Spacing);
                z = Mathf.RoundToInt((point.z - Origin.z) / Spacing);
            }
        }
    }
}
