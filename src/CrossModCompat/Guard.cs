using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;

namespace CrossModCompat
{
    public static class Guard
    {
        private static readonly object gate = new object();

        private static readonly Dictionary<string, (long Length, DateTime Written, string Hash)> hashes =
            new Dictionary<string, (long, DateTime, string)>(StringComparer.Ordinal);

        internal static bool KnownServerBuild() =>
            ExpectedBuilds.ValheimServers.Contains(Sha256(typeof(ZNet).Assembly.Location));

        public static void Build(Assembly assembly, params string[] expectedHashes)
        {
            string actual = Sha256(assembly.Location);
            if (!expectedHashes.Contains(actual))
            {
                throw new NotSupportedException(
                    $"{assembly.GetName().Name} build changed; expected "
                        + $"{string.Join(" or ", expectedHashes)}, found {actual}. Re-audit required."
                );
            }
        }

        // Startup hashes assembly_valheim ~30 times (~15ms each on Mono), so cache it by size + mtime
        internal static string Sha256(string path)
        {
            var info = new FileInfo(path);
            long length = info.Length;
            DateTime written = info.LastWriteTimeUtc;

            lock (gate)
            {
                if (
                    hashes.TryGetValue(path, out (long Length, DateTime Written, string Hash) known)
                    && known.Length == length
                    && known.Written == written
                )
                {
                    return known.Hash;
                }
            }

            string hash;
            using (var sha = SHA256.Create())
            using (FileStream file = File.OpenRead(path))
                hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");

            lock (gate)
                hashes[path] = (length, written, hash);

            return hash;
        }

        internal static Type Type(Assembly assembly, string name) => assembly.GetType(name, throwOnError: true);

        internal static MethodInfo Method(Type type, string name, Type returnType, params Type[] parameters)
        {
            MethodInfo? method = type.GetMethod(
                name,
                BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                parameters,
                null
            );

            // Default binder will happily match Add(object) when you explicitly asked for Add(string),
            // so check exact parameter types
            if (
                method == null
                || method.ReturnType != returnType
                || !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters)
            )
                throw new MissingMethodException(type.FullName, name);

            return method;
        }

        internal static MethodInfo Getter(Type type, string name, Type propertyType)
        {
            MethodInfo? getter = AccessTools.PropertyGetter(type, name);
            if (getter == null || getter.ReturnType != propertyType)
                throw new MissingMethodException(type.FullName, name);

            return getter;
        }

        internal static MethodInfo Setter(Type type, string name, Type propertyType)
        {
            MethodInfo? setter = AccessTools.PropertySetter(type, name);
            if (setter == null || !setter.GetParameters().Select(p => p.ParameterType).SequenceEqual([propertyType]))
                throw new MissingMethodException(type.FullName, name);

            return setter;
        }

        internal static FieldInfo Field(Type type, string name, Type expected, bool? isStatic = null)
        {
            FieldInfo? field = AccessTools.DeclaredField(type, name);
            if (field == null || field.FieldType != expected || (isStatic != null && field.IsStatic != isStatic))
                throw new MissingFieldException(type.FullName, name);

            return field;
        }

        // HarmonyX unpatches EVERY registration of a method across all owners and patch kinds,
        // so make sure this is the only one
        internal static Patch Sole(MethodBase target, MethodInfo hook, string owner, HarmonyPatchType kind)
        {
            Patches? info = Harmony.GetPatchInfo(target);
            Patch[] matches = All(info).Where(p => p.PatchMethod == hook).ToArray();
            if (
                matches.Length != 1
                || matches[0].owner != owner
                || info == null
                || !Of(info, kind).Contains(matches[0])
            )
            {
                throw new NotSupportedException(
                    $"Expected one {owner} {kind.ToString().ToLowerInvariant()} {Name(hook)} on {Name(target)}."
                );
            }

            return matches[0];
        }

        internal static void Restore(MethodBase target, Patch patch, HarmonyPatchType kind)
        {
            Patches? info = Harmony.GetPatchInfo(target);
            if (info != null && All(info).Any(p => p.PatchMethod == patch.PatchMethod))
                return;

            if (kind is not HarmonyPatchType.Prefix and not HarmonyPatchType.Postfix)
                throw new ArgumentOutOfRangeException(nameof(kind));

            var hook = new HarmonyMethod(patch.PatchMethod, patch.priority, patch.before, patch.after, patch.debug);
            new Harmony(patch.owner).Patch(
                target,
                prefix: kind == HarmonyPatchType.Prefix ? hook : null,
                postfix: kind == HarmonyPatchType.Postfix ? hook : null
            );
        }

        internal static IEnumerable<Patch> All(Patches? info) =>
            info == null
                ? []
                : info
                    .Prefixes.Concat(info.Postfixes)
                    .Concat(info.Transpilers)
                    .Concat(info.Finalizers)
                    .Concat(info.ILManipulators);

        internal static IEnumerable<Patch> Of(Patches? info, HarmonyPatchType kind)
        {
            if (info == null)
                return [];

            return kind switch
            {
                HarmonyPatchType.Prefix => info.Prefixes,
                HarmonyPatchType.Postfix => info.Postfixes,
                HarmonyPatchType.Transpiler => info.Transpilers,
                HarmonyPatchType.Finalizer => info.Finalizers,
                HarmonyPatchType.ILManipulator => info.ILManipulators,
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }

        internal static int Registrations(MethodBase target, MethodInfo hook) =>
            All(Harmony.GetPatchInfo(target)).Count(p => p.PatchMethod == hook);

        internal static bool RunsBefore(MethodBase target, MethodInfo first, MethodInfo second)
        {
            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null)
                return false;

            List<MethodInfo> sorted = PatchProcessor.GetSortedPatchMethods(target, info.Prefixes.ToArray());
            return sorted.IndexOf(first) >= 0
                && sorted.IndexOf(second) >= 0
                && sorted.IndexOf(first) < sorted.IndexOf(second);
        }

        internal static string Name(MethodBase target)
        {
            Type? type = target.DeclaringType;
            return type == null ? target.Name : $"{type.Assembly.GetName().Name}:{type.FullName}.{target.Name}";
        }
    }
}
