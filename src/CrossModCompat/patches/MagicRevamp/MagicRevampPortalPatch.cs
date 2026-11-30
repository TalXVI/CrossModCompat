using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    internal static class MagicRevampPortalPatch
    {
        internal static readonly PatchGroup<FieldInfo> Group = new PatchGroup<FieldInfo>("MagicRevamp.Portal");

        private static readonly MethodInfo teleport = Guard.Method(
            typeof(Character),
            nameof(Character.TeleportTo),
            typeof(bool),
            typeof(Vector3),
            typeof(Quaternion),
            typeof(bool)
        );

        private static readonly MethodInfo getTransform = Guard.Getter(
            typeof(Component),
            nameof(Component.transform),
            typeof(Transform)
        );

        private static readonly MethodInfo getRotation = Guard.Getter(
            typeof(Transform),
            nameof(Transform.rotation),
            typeof(Quaternion)
        );

        private static readonly MethodInfo mark = AccessTools.DeclaredMethod(
            typeof(MagicRevampPortalPatch),
            nameof(MarkPortal)
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "MagicRevamp"))
                return;

            if (Group.OnServer())
                return;

            Guard.Build(assembly, ExpectedBuilds.MagicRevamp);
            Guard.Build(typeof(Player).Assembly, ExpectedBuilds.ValheimClient);
            Type portal = Guard.Type(assembly, "MagicRevamp.Functions.TeleportMagic");
            MethodInfo target = Guard.Method(portal, "OnTriggerEnter", typeof(void), typeof(Collider));
            if (target.IsStatic)
                throw new NotSupportedException("MagicRevamp's portal trigger changed.");

            Group.State = Guard.Field(portal, "m_teleported", typeof(bool), isStatic: false);
            Group.Transpiler(target, Rewrite);
        }

        internal static void Verify() =>
            Group.Confirm("a rejected local teleport no longer marks its portal for removal.");

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            ILGenerator generator,
            MethodBase __originalMethod
        ) =>
            Group.Transpile(
                __originalMethod,
                instructions,
                "the portal teleport result no longer matches",
                code =>
                {
                    FieldInfo teleported = Group.State;

                    // MagicRevamp just pops TeleportTo's bool and sets m_teleported = true unconditionally...
                    // Cause why not i guess?
                    int site = Site(
                        code,
                        i =>
                            Sequence(
                                code,
                                i,
                                IsLoad(0),
                                IsLoad(1),
                                IsLoad(0),
                                Calls(getTransform),
                                Calls(getRotation),
                                Is(OpCodes.Ldc_I4_1),
                                Calls(teleport),
                                Is(OpCodes.Pop),
                                Is(OpCodes.Ldarg_0),
                                Is(OpCodes.Ldc_I4_1),
                                c => c.StoresField(teleported),
                                Is(OpCodes.Ret)
                            )
                            && code.Skip(i).Take(11).All(Plain)
                            && Sequence(code, i + 11, NoBlocks)
                    );

                    if (
                        site < 0
                        || !Locals(__originalMethod, 2, (0, typeof(Player)), (1, typeof(Vector3)))
                        || code.Count(c => c.Calls(teleport)) != 1
                        || code.Count(c => c.StoresField(teleported)) != 1
                        || code.Exists(c => c.blocks.Count != 0)
                    )
                        return false;

                    Label done = generator.DefineLabel();
                    code[site + 11].labels.Add(done);
                    code[site + 7].opcode = OpCodes.Ldloc_0;

                    code.InsertRange(
                        site + 8,
                        new[] { new CodeInstruction(OpCodes.Call, mark), new CodeInstruction(OpCodes.Brfalse, done) }
                    );

                    return true;
                }
            );

        // If we're not owner, TeleportTo returns false when forwarding to the owner,
        // so leave MagicRevamp's behavior alone there
        private static bool MarkPortal(bool accepted, Player player) => !Group.Enabled || accepted || !player.IsOwner();
    }
}
