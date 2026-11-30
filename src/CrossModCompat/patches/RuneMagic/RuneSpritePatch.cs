using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using static CrossModCompat.ILMatch;

namespace CrossModCompat
{
    // SpriteFadeInOut.Awake touches sprite.material (cloning a brand new Material per sprite)
    // and just NEVER destroys it.
    // Ocean Currents and Decumberance leak ~1000 materials/sec until Unity and ValheimVisuals choke to death.
    // Slap a babysitter component on the sprite to nuke the cloned material when it dies.
    internal static class RuneSpritePatch
    {
        internal static readonly PatchGroup<FieldInfo> Group = new PatchGroup<FieldInfo>("RuneMagic.SpriteMaterials");

        private static readonly MethodInfo getMaterial = Guard.Getter(
            typeof(Renderer),
            nameof(Renderer.material),
            typeof(Material)
        );

        private static readonly MethodInfo hook = AccessTools.DeclaredMethod(typeof(RuneSpritePatch), nameof(Instance));

        internal static void Prepare(Assembly? rune)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(rune, "RuneMagic"))
                return;

            Guard.Build(rune, ExpectedBuilds.RuneMagic);
            Guard.Build(typeof(ZNet).Assembly, ExpectedBuilds.ValheimAllRoles);
            Type fade = Guard.Type(rune, "ValheimMod.Monobehaviours.SpriteFadeInOut");
            MethodInfo awake = Guard.Method(fade, "Awake", typeof(void));
            Group.State = Guard.Field(fade, "sprite", typeof(SpriteRenderer), isStatic: false);
            Group.Transpiler(awake, Rewrite);
        }

        internal static void Verify()
        {
            Group.Confirm("destroying leaked rune sprite material instances.");
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions,
            MethodBase original
        )
        {
            return Group.Transpile(
                original,
                instructions,
                "SpriteFadeInOut.Awake does not read sprite.material exactly once",
                Edit
            );
        }

        private static bool Edit(List<CodeInstruction> code)
        {
            FieldInfo sprite = Group.State;
            int site = Site(code, i => code[i].Calls(getMaterial));
            if (site < 0 || !Sequence(code, site - 2, Is(OpCodes.Ldarg_0), Loads(sprite), Calls(getMaterial)))
                return false;

            code[site].opcode = OpCodes.Call;
            code[site].operand = hook;
            code.Insert(site, new CodeInstruction(OpCodes.Ldarg_0));
            return true;
        }

        // Only take ownership if renderer.material actually cloned a new instance (sharedMaterial changed)
        private static Material? Instance(Renderer renderer, MonoBehaviour owner)
        {
            Material shared = renderer.sharedMaterial;
            Material material = renderer.material;
            if (material != null && material != shared)
                owner.gameObject.AddComponent<RuneSpriteMaterial>().Own(material);

            return material;
        }
    }

    // Non-serialized field so cloning the sprite GO won't make two sprites destroy the same material
    internal sealed class RuneSpriteMaterial : MonoBehaviour
    {
        private Material? material;

        internal void Own(Material instance) => material = instance;

        private void OnDestroy()
        {
            if (material != null)
                Destroy(material);

            material = null;
        }
    }
}
