using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;
using ReplayMembers = CrossModCompat.HearthReplayPatch.Members;

namespace CrossModCompat
{
    // Surface hoe/rune edits miss HearthBelow's underground routing because their Y is the surface, not the cut floor.
    // Let the heightmap edit run as usual and attach a custom fill op for each cut column.
    internal static class HearthTerrainPatch
    {
        // Tools depend on the decoder, not the other way around.
        // If a tool guard trips, saved worlds should still load fine.
        internal static readonly PatchGroup<ToolMembers> Group = new PatchGroup<ToolMembers>(
            "Terrain.HearthBelow",
            clearState: ClearTools,
            requires: HearthReplayPatch.Group
        );

        private const string Unreadable =
            "Terrain.HearthBelow: saved terrain is unreadable; this edit does not fill pickaxe cuts.";

        private static readonly AccessTools.FieldRef<TerrainComp, Heightmap> heightmap = AccessTools.FieldRefAccess<
            TerrainComp,
            Heightmap
        >("m_hmap");

        private static readonly AccessTools.FieldRef<TerrainComp, ZNetView> netView = AccessTools.FieldRefAccess<
            TerrainComp,
            ZNetView
        >("m_nview");

        private static readonly AccessTools.FieldRef<TerrainComp, float[]> smoothDelta = AccessTools.FieldRefAccess<
            TerrainComp,
            float[]
        >("m_smoothDelta");

        private static readonly AccessTools.FieldRef<TerrainComp, int> compWidth = AccessTools.FieldRefAccess<
            TerrainComp,
            int
        >("m_width");

        private static readonly MethodInfo clamp = Guard.Method(
            typeof(Mathf),
            nameof(Mathf.Clamp),
            typeof(float),
            typeof(float),
            typeof(float),
            typeof(float)
        );

        private static readonly MethodInfo lerp = Guard.Method(
            typeof(Mathf),
            nameof(Mathf.Lerp),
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

        private static readonly FieldInfo modifiedHeight = Guard.Field(
            typeof(TerrainComp),
            "m_modifiedHeight",
            typeof(bool[])
        );

        private static readonly FieldInfo vectorY = Guard.Field(typeof(Vector3), nameof(Vector3.y), typeof(float));

        private static readonly MethodInfo deltaItem = Guard.Getter(
            typeof(Dictionary<TerrainComp, float[]>),
            "Item",
            typeof(float[])
        );

        private static readonly MethodInfo heightItem = Guard.Getter(
            typeof(Dictionary<TerrainComp, bool[]>),
            "Item",
            typeof(bool[])
        );

        private static readonly MethodInfo levelVertex = Injected(nameof(LevelVertex));
        private static readonly MethodInfo raiseVertex = Injected(nameof(RaiseVertex));
        private static readonly MethodInfo raiseSkipped = Injected(nameof(RaiseSkipped));
        private static readonly MethodInfo smoothVertex = Injected(nameof(SmoothVertex));
        private static readonly MethodInfo foundationVertex = Injected(nameof(FoundationVertex));

        internal sealed class ToolMembers
        {
            // Null without RuneMagic, which is the only time the foundation rewrite isn't there
            internal required RuneMembers? Rune { get; init; }
        }

        internal sealed class RuneMembers
        {
            internal required FieldInfo Holder { get; init; }
            internal required AccessTools.FieldRef<object, Dictionary<TerrainComp, float[]>> Bases { get; init; }
            internal required FieldInfo LevelDeltas { get; init; }
            internal required FieldInfo ModifiedHeights { get; init; }
        }

        private static readonly HashSet<long> full = [];
        private static ToolAction? action;
        private static int depth;

        // One tool click = one op Id + one save, so it's all-or-nothing under MaxOpsPerZone
        private sealed class ToolAction
        {
            internal readonly ReplayMembers Members;
            internal readonly TerrainComp Comp;

            // Snapshot layout + density once per tool click (null if saved data couldn't be read)
            internal readonly HearthReplayPatch.VoxelGrid? Grid;
            internal readonly float[]? Density;
            internal readonly List<object> Records = [];

            internal ToolAction(ReplayMembers members, TerrainComp comp, HearthReplayPatch.VoxelGrid? grid)
            {
                Members = members;
                Comp = comp;
                Grid = grid;
                Density = grid?.Density;
            }
        }

        private static void ClearTools()
        {
            depth = 0;
            action = null;
        }

        internal static void Prepare(Assembly? hearth, Assembly? rune)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(hearth, "HearthBelow"))
                return;

            Guard.Build(hearth, ExpectedBuilds.HearthBelow);

            MethodInfo level = Guard.Method(
                typeof(TerrainComp),
                "LevelTerrain",
                typeof(void),
                typeof(Vector3),
                typeof(float),
                typeof(bool)
            );

            MethodInfo raise = Guard.Method(
                typeof(TerrainComp),
                "RaiseTerrain",
                typeof(void),
                typeof(Vector3),
                typeof(float),
                typeof(float),
                typeof(bool),
                typeof(float)
            );

            MethodInfo smooth = Guard.Method(
                typeof(TerrainComp),
                "SmoothTerrain",
                typeof(void),
                typeof(Vector3),
                typeof(float),
                typeof(bool),
                typeof(float)
            );

            MethodInfo? adjust = null;
            RuneMembers? runeMembers = null;
            if (rune != null)
            {
                Guard.Build(rune, ExpectedBuilds.RuneMagic);
                Type foundation = Guard.Type(rune, "ValheimMod.Monobehaviours.FoundationRune");
                Type terrainHolder = Guard.Type(rune, "ValheimMod.TerrainHolder");
                FieldInfo holder = Guard.Field(foundation, "terrainHolder", terrainHolder);

                AccessTools.FieldRef<object, Dictionary<TerrainComp, float[]>> bases = HearthReplayPatch.Ref<
                    Dictionary<TerrainComp, float[]>
                >(terrainHolder, "heightsWithTerrainMods");

                FieldInfo levelDeltas = Guard.Field(
                    terrainHolder,
                    "levelDeltas",
                    typeof(Dictionary<TerrainComp, float[]>)
                );

                FieldInfo modifiedHeights = Guard.Field(
                    terrainHolder,
                    "modifiedHeights",
                    typeof(Dictionary<TerrainComp, bool[]>)
                );

                adjust = Guard.Method(foundation, "adjustTerrain", typeof(bool), typeof(TerrainComp));

                runeMembers = new RuneMembers
                {
                    Holder = holder,
                    Bases = bases,
                    LevelDeltas = levelDeltas,
                    ModifiedHeights = modifiedHeights,
                };
            }

            Group.State = new ToolMembers { Rune = runeMembers };
            Rewrite(level, RewriteLevel);
            Rewrite(raise, RewriteRaise);
            Rewrite(smooth, RewriteSmooth);

            if (adjust != null)
                Rewrite(adjust, RewriteFoundation);
        }

        private static void Rewrite(MethodInfo target, Delegate rewrite)
        {
            Group.Prefix(target, Begin);
            Group.Transpiler(target, rewrite);
            Group.Finalizer(target, End);
        }

        internal static void Verify() => Group.Confirm("surface leveling also fills pickaxe cuts.");

        // LevelTerrain and RaiseTerrain end each vertex with
        // m_levelDelta[v] = Mathf.Clamp(m_levelDelta[v], minimum, maximum); m_modifiedHeight[v] = true;
        private static int LevelClamp(List<CodeInstruction> code, int vertex)
        {
            int site = Site(code, i => code[i].Calls(clamp));
            return Sequence(
                code,
                site - 6,
                Is(OpCodes.Ldarg_0),
                Loads(levelDelta),
                IsLoad(vertex),
                Is(OpCodes.Ldelem_R4),
                Limit,
                Limit,
                Calls(clamp),
                Is(OpCodes.Stelem_R4),
                Is(OpCodes.Ldarg_0),
                Loads(modifiedHeight),
                IsLoad(vertex),
                Is(OpCodes.Ldc_I4_1),
                Is(OpCodes.Stelem_I1)
            )
                ? site
                : -1;
        }

        private static IEnumerable<CodeInstruction> RewriteLevel(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    int site = LevelClamp(code, 11);
                    if (
                        site < 0
                        || !Locals(__originalMethod, 12, (7, typeof(int)), (8, typeof(int)), (10, typeof(float)))
                    )
                    {
                        return false;
                    }

                    Redirect(code, site, levelVertex, 8, 7);
                    return true;
                }
            );

        private static IEnumerable<CodeInstruction> RewriteRaise(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    // Grab the spot right after RaiseTerrain computes its target height (num7 = vector.y + num6)
                    // and before it skips vertices that are already higher than that
                    int site = LevelClamp(code, 13);

                    int skip = Site(
                        code,
                        i => Sequence(code, i - 5, IsLoad(2), Loads(vectorY), IsLoad(11), Is(OpCodes.Add), IsStore(12))
                    );

                    if (
                        site < 0
                        || skip < 0
                        || skip >= site
                        || !Locals(
                            __originalMethod,
                            16,
                            (7, typeof(int)),
                            (8, typeof(int)),
                            (10, typeof(float)),
                            (11, typeof(float)),
                            (12, typeof(float)),
                            (13, typeof(int))
                        )
                    )
                    {
                        return false;
                    }

                    Redirect(code, site, raiseVertex, 8, 7, 11, 12);
                    // Vanilla skips raising when the heightmap is already above target,
                    // completely ignoring the giant hole sitting right underneath it
                    code.InsertRange(
                        skip,
                        Arguments(8, 7, 11, 12, 10).Append(new CodeInstruction(OpCodes.Call, raiseSkipped))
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
                    int site = Site(code, i => code[i].Calls(lerp));
                    if (
                        !Sequence(
                            code,
                            site - 3,
                            IsLoad(11),
                            IsLoad(2),
                            IsLoad(12),
                            Calls(lerp),
                            IsLoad(11),
                            Is(OpCodes.Sub)
                        ) || !Locals(__originalMethod, 15, (7, typeof(int)), (8, typeof(int)), (12, typeof(float)))
                    )
                    {
                        return false;
                    }

                    Redirect(code, site, smoothVertex, 8, 7);
                    return true;
                }
            );

        // adjustTerrain ends each selected vertex with
        // terrainHolder.levelDeltas[comp][v] = delta; terrainHolder.modifiedHeights[comp][v] = true;
        private static IEnumerable<CodeInstruction> RewriteFoundation(
            IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod
        ) =>
            Transpile(
                instructions,
                __originalMethod,
                code =>
                {
                    int site = Site(code, i => code[i].opcode == OpCodes.Stelem_I1);

                    if (Group.State.Rune is not { } r)
                        return false;

                    if (
                        !Sequence(
                            code,
                            site - 15,
                            Is(OpCodes.Ldarg_0),
                            Loads(r.Holder),
                            Loads(r.LevelDeltas),
                            Is(OpCodes.Ldarg_1),
                            Calls(deltaItem),
                            IsLoad(12),
                            IsLoad(15),
                            Is(OpCodes.Stelem_R4),
                            Is(OpCodes.Ldarg_0),
                            Loads(r.Holder),
                            Loads(r.ModifiedHeights),
                            Is(OpCodes.Ldarg_1),
                            Calls(heightItem),
                            IsLoad(12),
                            Is(OpCodes.Ldc_I4_1),
                            Is(OpCodes.Stelem_I1)
                        )
                        || !Locals(
                            __originalMethod,
                            16,
                            (7, typeof(bool)),
                            (9, typeof(int)),
                            (10, typeof(int)),
                            (15, typeof(float))
                        )
                    )
                    {
                        return false;
                    }

                    // Insert changed |= FoundationVertex(...) right before the loop increment.
                    // Skip branches jump to the increment's label, which shifts past our inserted instructions
                    // so skipped vertices don't hit this.
                    code.InsertRange(
                        site + 1,
                        new[]
                        {
                            Load(7),
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldfld, r.Holder),
                            new CodeInstruction(OpCodes.Ldarg_1),
                            Load(10),
                            Load(9),
                            Load(15),
                            new CodeInstruction(OpCodes.Call, foundationVertex),
                            new CodeInstruction(OpCodes.Or),
                            new CodeInstruction(OpCodes.Stloc_S, (byte)7),
                        }
                    );

                    return true;
                }
            );

        private static IEnumerable<CodeInstruction> Transpile(
            IEnumerable<CodeInstruction> instructions,
            MethodBase method,
            Func<List<CodeInstruction>, bool> edit
        ) => Group.Transpile(method, instructions, "terrain IL changed on " + method.Name, edit);

        private static void Redirect(List<CodeInstruction> code, int site, MethodInfo hook, params int[] locals)
        {
            code[site].operand = hook;
            code.InsertRange(site, Arguments(locals));
        }

        private static IEnumerable<CodeInstruction> Arguments(params int[] locals) =>
            new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1) }.Concat(
                locals.Select(Load)
            );

        private static CodeInstruction Load(int local) => new CodeInstruction(OpCodes.Ldloc_S, (byte)local);

        private static MethodInfo Injected(string name) => AccessTools.DeclaredMethod(typeof(HearthTerrainPatch), name);

        // Store (target - surface) offset so later heightmap changes still show through on replay
        private static float LevelVertex(
            float value,
            float minimum,
            float maximum,
            TerrainComp comp,
            Vector3 target,
            int x,
            int z
        )
        {
            float clamped = Mathf.Clamp(value, minimum, maximum);
            float surface = target.y + clamped - value;

            if (Writing(out ReplayMembers? m) && Floor(m, comp, x, z, out float floor))
                Queue(m, comp, x, z, floor, surface, surface);

            return clamped;
        }

        private static float RaiseVertex(
            float value,
            float minimum,
            float maximum,
            TerrainComp comp,
            Vector3 target,
            int x,
            int z,
            float step,
            float raised
        )
        {
            float clamped = Mathf.Clamp(value, minimum, maximum);

            if (Writing(out ReplayMembers? m))
                RaiseFill(m, comp, target, x, z, step, comp.transform.position.y + raised + clamped - value);

            return clamped;
        }

        // Vanilla skipped this vertex because the heightmap is already high enough,
        // but there's still a hole under it to fill
        private static void RaiseSkipped(
            TerrainComp comp,
            Vector3 target,
            int x,
            int z,
            float step,
            float raised,
            float height
        )
        {
            if (raised < height && Writing(out ReplayMembers? m))
                RaiseFill(m, comp, target, x, z, step, comp.transform.position.y + height);
        }

        private static void RaiseFill(
            ReplayMembers m,
            TerrainComp comp,
            Vector3 target,
            int x,
            int z,
            float step,
            float surface
        )
        {
            if (step > 0 && Floor(m, comp, x, z, out float floor))
            {
                Queue(m, comp, x, z, floor, Mathf.Min(target.y + step, floor + step), surface);
            }
        }

        internal static void PrecisionRaise(TerrainComp comp, Vector3 target, float step, int vertex, float surface)
        {
            int width = compWidth(comp) + 1;

            if (Writing(out ReplayMembers? m))
                RaiseFill(m, comp, target, vertex % width, vertex / width, step, surface);
        }

        internal static void PrecisionSmooth(TerrainComp comp, Vector3 target, int vertex, float surface)
        {
            int width = compWidth(comp) + 1;
            int x = vertex % width;
            int z = vertex / width;
            if (Writing(out ReplayMembers? m) && Floor(m, comp, x, z, out float floor))
            {
                Queue(m, comp, x, z, floor, floor + Mathf.Clamp(target.y - floor, -1f, 1f), surface);
            }
        }

        private static float SmoothVertex(
            float height,
            float target,
            float blend,
            TerrainComp comp,
            Vector3 worldTarget,
            int x,
            int z
        )
        {
            float result = Mathf.Lerp(height, target, blend);

            if (Writing(out ReplayMembers? m) && Floor(m, comp, x, z, out float floor))
            {
                float previous = smoothDelta(comp)[z * (compWidth(comp) + 1) + x];

                float surface =
                    comp.transform.position.y + height + Mathf.Clamp(previous + result - height, -1f, 1f) - previous;

                Queue(m, comp, x, z, floor, floor + Mathf.Clamp((worldTarget.y - floor) * blend, -1f, 1f), surface);
            }

            return result;
        }

        private static bool FoundationVertex(object terrainHolder, TerrainComp comp, int x, int z, float delta)
        {
            if (!Writing(out ReplayMembers? m) || Group.State.Rune is not { } r)
                return false;

            Heightmap map = heightmap(comp);
            float baseline = r.Bases(terrainHolder)[comp][z * (map.m_width + 1) + x];
            float surface = map.transform.position.y + baseline + delta;
            return Floor(m, comp, x, z, out float floor) && Queue(m, comp, x, z, floor, surface, surface);
        }

        // Have to check Group.Enabled here since tool transpilers can outlive a rollback
        // while HearthReplayPatch.Group.State gets cleared
        private static bool Writing([NotNullWhen(true)] out ReplayMembers? m)
        {
            m = Group.Enabled ? HearthReplayPatch.Group.State : null;
            return m != null;
        }

        // Find the cut floor (highest solid->air crossing below the heightmap)
        private static bool Floor(ReplayMembers m, TerrainComp comp, int x, int z, out float floor)
        {
            floor = 0;

            // RuneMagic calls LevelTerrain on a dummy unnetworked TerrainComp just to sniff height limits.
            // Whatever works I guess.
            if (depth == 0 || netView(comp) == null || !comp.IsOwner())
                return false;

            action ??= Open(m, comp);
            if (action.Comp != comp || action.Grid is not { } grid || action.Density is not { } values)
                return false;

            Heightmap map = heightmap(comp);
            if (grid.Spacing != 1f || map.m_scale != 1f)
            {
                throw new NotSupportedException("HearthBelow terrain grid spacing changed.");
            }

            grid.Column(VertexPosition(map, x, z), out int gx, out int gz);

            if (!grid.Owns(gx, gz))
                return false;

            int top = grid.NY - 1;

            float Sample(int y) => values[grid.Index(gx, y, gz)];

            // A raise right before this can fill the old grid before Heightmap.Poke expands it
            if (Sample(top) > 0)
                return false;

            for (int y = top - 1; y >= 2; y--)
            {
                float below = Sample(y);
                float above = Sample(y + 1);
                if (below <= 0 || above > 0)
                    continue;

                floor = grid.Origin.y + y + below / (below - above);
                return floor < map.transform.position.y + map.GetHeight(x, z) - 0.001f;
            }

            return false;
        }

        // Sync saved cuts now so the first edit in a zone sees them before HearthBelow's Update poll runs
        private static ToolAction Open(ReplayMembers m, TerrainComp comp)
        {
            long key = m.ZoneKey(comp.transform.position);
            if (m.Sync(comp, key))
            {
                return new ToolAction(
                    m,
                    comp,
                    m.GetZone(heightmap(comp)) is { } zone ? new HearthReplayPatch.VoxelGrid(m, zone) : null
                );
            }

            CompatibilityInstaller.Warning(Unreadable);
            return new ToolAction(m, comp, null);
        }

        private static Vector3 VertexPosition(Heightmap map, int x, int z) =>
            map.transform.position
            + new Vector3((x - map.m_width / 2) * map.m_scale, 0, (z - map.m_width / 2) * map.m_scale);

        // Never fill higher than the surface heightmap (which already has height limits clamped into it)
        private static bool Queue(
            ReplayMembers m,
            TerrainComp comp,
            int x,
            int z,
            float floor,
            float target,
            float surface
        )
        {
            if (float.IsNaN(target) || float.IsNaN(surface) || float.IsInfinity(surface))
                return false;

            target = Mathf.Min(target, surface);
            if (!(target > floor + 0.001f))
                return false;

            Vector3 point = VertexPosition(heightmap(comp), x, z);
            point.y = target;

            if (action is not { } open)
                return false;

            open.Records.Add(m.Encode(point, floor, HearthReplayPatch.Tagged(target - surface)));
            return true;
        }

        internal static void Begin()
        {
            if (depth++ == 0)
                action = null;
        }

        internal static Exception? End(Exception? __exception)
        {
            if (--depth > 0)
                return __exception;

            ToolAction? done = action;
            action = null;

            if (__exception == null && done != null && done.Records.Count > 0)
                Save(done.Members, done);

            return __exception;
        }

        private static void Save(ReplayMembers m, ToolAction done)
        {
            ZDO zdo = netView(done.Comp).GetZDO();
            if (m.Read(zdo.GetByteArray(m.DataKey, null), out IList saved) == 2)
            {
                CompatibilityInstaller.Warning(Unreadable);
                return;
            }

            var points = new HashSet<Vector3>();
            var added = done.Records.Where(operation => points.Add(m.PointOf(operation))).ToList();
            if (saved.Count + added.Count > m.Cap().Value)
            {
                if (full.Add(m.ZoneKey(done.Comp.transform.position)))
                {
                    CompatibilityInstaller.Warning(
                        "Terrain.HearthBelow: HearthBelow's carve limit for this zone is reached; "
                            + "surface edits no longer fill pickaxe cuts here."
                    );
                }

                return;
            }

            int id = m.NewId();
            foreach (object operation in added)
            {
                m.SetId(operation, id);
                saved.Add(operation);
            }

            // HearthBelow watches the ZDO byte array and reloads when it changes
            zdo.Set(m.DataKey, m.Serialize(saved));

            if (done.Grid is { } grid)
            {
                HearthReplayPatch.ApplyOwn(m, grid, heightmap(done.Comp), added);
                m.Rush(grid.Zone);
            }
        }
    }
}
