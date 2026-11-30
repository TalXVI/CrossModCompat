using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;
using Object = UnityEngine.Object;

namespace CrossModCompat
{
    // UnlockManager.isUnlockable calls piece.gameObject.name INSIDE A 25-ITEM FOREACH LOOP
    // Unity allocates a brand new string on every single read (25 allocs + 50 icalls per miss)
    // Hoist it out into a local right after the null check.
    // (Would cache the list too, but RuneMagic mutates it with no event, of course.)
    internal static class RuneRequirementPatch
    {
        internal static readonly PatchGroup<Members> Group = new PatchGroup<Members>("RuneMagic.RequirementLookup");

        // Offsets inside the matched prologue at index 0
        private const int NullBranch = 3;
        private const int ListLoad = 6;

        private static readonly MethodInfo gameObjectGetter = Guard.Getter(
            typeof(Component),
            nameof(Component.gameObject),
            typeof(GameObject)
        );

        private static readonly MethodInfo nameGetter = Guard.Getter(
            typeof(Object),
            nameof(Object.name),
            typeof(string)
        );

        private static readonly MethodInfo objectEquality = Guard.Method(
            typeof(Object),
            "op_Equality",
            typeof(bool),
            typeof(Object),
            typeof(Object)
        );

        private static readonly MethodInfo stringEquals = Guard.Method(
            typeof(string),
            nameof(string.Equals),
            typeof(bool),
            typeof(string)
        );

        internal sealed class Members
        {
            internal required MethodInfo GetEnumerator { get; init; }
            internal required MethodInfo PieceNameGetter { get; init; }
            internal required FieldInfo PieceConfigsField { get; init; }
            internal required Type ConfigType { get; init; }
        }

        internal static void Prepare(Assembly? rune)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(rune, "RuneMagic"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(rune, ExpectedBuilds.RuneMagic);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);

            MethodInfo isUnlockable = Guard.Method(
                Guard.Type(rune, "ValheimMod.UnlockManager"),
                "isUnlockable",
                typeof(bool),
                typeof(Piece)
            );

            Type configType = Guard.Type(rune, "ValheimMod.RunemagicPieceConfig");
            Type list = typeof(List<>).MakeGenericType(configType);

            FieldInfo pieceConfigsField = Guard.Field(
                Guard.Type(rune, "ValheimMod.ValheimMod"),
                "runemagicPieceConfigs",
                list,
                isStatic: true
            );

            if (!isUnlockable.IsStatic)
                throw new NotSupportedException("RuneMagic's membership signature changed.");

            Group.State = new Members
            {
                GetEnumerator = Guard.Method(
                    list,
                    "GetEnumerator",
                    typeof(List<>.Enumerator).MakeGenericType(configType)
                ),
                PieceNameGetter = Guard.Getter(configType, "pieceName", typeof(string)),
                PieceConfigsField = pieceConfigsField,
                ConfigType = configType,
            };

            Group.Transpiler(isUnlockable, Rewrite);
        }

        internal static void Verify()
        {
            Group.Confirm("caching piece name lookup per RuneMagic check.");
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            ILGenerator generator,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "isUnlockable no longer has the audited null check and name lookup loop",
                code =>
                {
                    Members m = Group.State;
                    int nameSite = NameReadSite(code, m);
                    if (
                        nameSite < 0
                        || !Prologue(code, m)
                        || !Locals(
                            __originalMethod,
                            3,
                            (0, m.GetEnumerator.ReturnType),
                            (1, m.ConfigType),
                            (2, typeof(bool))
                        )
                    )
                    {
                        return false;
                    }

                    CacheName(code, nameSite, generator.DeclareLocal(typeof(string)));
                    return true;
                }
            );

        private static void CacheName(List<CodeInstruction> code, int nameSite, LocalBuilder name)
        {
            code.RemoveRange(nameSite - 2, 3);
            code.Insert(nameSite - 2, new CodeInstruction(OpCodes.Ldloc, name));

            // Patch the loop first so nameSite stays valid,
            // then hoist the read and move the null-check branch label onto it
            CodeInstruction[] read =
            [
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Callvirt, gameObjectGetter),
                new CodeInstruction(OpCodes.Callvirt, nameGetter),
                new CodeInstruction(OpCodes.Stloc, name),
            ];

            read[0].MoveLabelsFrom(code[ListLoad]);
            code.InsertRange(ListLoad, read);
        }

        // `if (piece == null) return false;` followed by loading runemagicPieceConfigs.GetEnumerator()
        private static bool Prologue(List<CodeInstruction> code, Members m) =>
            Sequence(
                code,
                0,
                Is(OpCodes.Ldarg_0),
                Is(OpCodes.Ldnull),
                Calls(objectEquality),
                BranchIfFalse,
                Is(OpCodes.Ldc_I4_0),
                Is(OpCodes.Ret),
                Loads(m.PieceConfigsField),
                Calls(m.GetEnumerator),
                IsStore(0)
            )
            && BranchesTo(code, NullBranch, ListLoad)
            && Sequence(code, ListLoad, NoBlocks);

        // Matches `config.pieceName.Equals(piece.gameObject.name)`.
        // All 3 getter instructions we strip have to be Plain.
        private static int NameReadSite(List<CodeInstruction> code, Members m)
        {
            int site = Site(code, i => code[i].Calls(nameGetter));

            bool matches =
                Sequence(
                    code,
                    site - 4,
                    IsLoad(1),
                    Calls(m.PieceNameGetter),
                    Is(OpCodes.Ldarg_0),
                    Calls(gameObjectGetter),
                    Calls(nameGetter),
                    Calls(stringEquals)
                ) && code.Skip(site - 2).Take(3).All(Plain);

            return matches ? site : -1;
        }

        private static bool BranchIfFalse(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Brfalse || instruction.opcode == OpCodes.Brfalse_S;
    }
}
