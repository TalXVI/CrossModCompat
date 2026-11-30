using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace CrossModCompat
{
    internal static class PlacementDustPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("PlantEverything.Dust");

        internal sealed class Members
        {
            internal required AccessTools.FieldRef<IEnumerable> Pieces { get; init; }
            internal required Func<object, Piece> Piece { get; init; }
        }

        internal static void Prepare(Assembly? assembly, Assembly? cultivatorDust, Assembly? buildDust)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "PlantEverything"))
                return;

            if (cultivatorDust == null && buildDust == null)
            {
                Group.Inactive("no placement dust mod installed");
                return;
            }

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.PlantEverything);

            if (cultivatorDust != null)
                Guard.Build(cultivatorDust, ExpectedBuilds.NoCultivatorDust);

            if (buildDust != null)
                Guard.Build(buildDust, ExpectedBuilds.NoBuildDust);

            Guard.Build(typeof(Piece).Assembly, ExpectedBuilds.ValheimClient);
            Type entry = Guard.Type(assembly, "Advize_PlantEverything.PieceDB");

            Func<object, Piece> piece = ModAccess.Call<Func<object, Piece>>(
                Guard.Getter(entry, "Piece", typeof(Piece))
            );

            FieldInfo piecesField = Guard.Field(
                Guard.Type(assembly, "Advize_PlantEverything.StaticMembers"),
                "pieceRefs",
                typeof(List<>).MakeGenericType(entry),
                isStatic: true
            );

            AccessTools.FieldRef<IEnumerable> pieces = AccessTools.StaticFieldRefAccess<IEnumerable>(piecesField);

            MethodInfo target = Guard.Method(
                Guard.Type(assembly, "Advize_PlantEverything.PluginInitUtils"),
                "InitPieces",
                typeof(void)
            );

            Group.State = new Members { Pieces = pieces, Piece = piece };
            // NoBuildDust/NoCultivatorDust strip vfx once after ZNetScene.Awake, and then PlantEverything rebuilds
            // all its pieces on every server join and dumps all the dust right back in
            Group.Postfix(target, StripDust, Priority.Last);
        }

        internal static void Verify() =>
            Group.Confirm("placement dust stays removed when PlantEverything reinitializes its pieces.");

        private static void StripDust()
        {
            Members m = Group.State;
            try
            {
                foreach (object entry in m.Pieces())
                {
                    Piece added = m.Piece(entry);
                    // Same filter the dust mods use, keeps placement audio intact
                    added.m_placeEffect.m_effectPrefabs = added
                        .m_placeEffect.m_effectPrefabs.Where(effect => !effect.m_prefab.name.Contains("vfx"))
                        .ToArray();
                }
            }
            catch (Exception exception)
            {
                CompatibilityInstaller.Error(
                    $"PlantEverything.Dust: could not remove placement dust after piece initialization. {exception}"
                );
            }
        }
    }
}
