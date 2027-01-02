using System;
using System.Linq;
using System.Reflection;

namespace CrossModCompat
{
    // ValPerfMonitor times hooks by patching them. If a generic method only has classes as type arguments, Mono
    // compiles it once and shares it, so timing VPO's InitAndSetPrefix took over the string one too. After that, saving
    // text on a new ZDO (signs, portals, etc.) throws ArrayTypeMismatchException.
    internal static class GenericHooksPatch
    {
        internal static readonly PatchGroup Group = new PatchGroup(
            "ValPerfMonitor.GenericHooks",
            "ValPerfMonitor behavior retained"
        );

        internal static void Prepare(Assembly? assembly)
        {
            if (Group.Installed)
                return;

            if (Group.Absent(assembly, "ValPerfMonitor"))
                return;

            Guard.Build(assembly, ExpectedBuilds.ValPerfMonitor);

            // It checks this before it patches anyone's hook
            MethodInfo target = Guard.Method(
                Guard.Type(assembly, "ValPerfMonitor.SafetyGuard"),
                "IsSkipped",
                typeof(bool),
                typeof(MethodBase)
            );

            Group.Postfix(target, SkipShared);
        }

        internal static void Verify() =>
            Group.Confirm("ValPerfMonitor skips the few parts of your mods it can't measure safely.");

        // It already times some hooks in its own Start, which can run before our Verify
        private static void SkipShared(MethodBase __0, ref bool __result)
        {
            if ((Group.Enabled || Group.Pending) && Shared(__0))
                __result = true;
        }

        private static bool Shared(MethodBase method)
        {
            Type[] arguments = method.DeclaringType?.GetGenericArguments() ?? [];
            if (method.IsGenericMethod)
                arguments = [.. arguments, .. method.GetGenericArguments()];

            return arguments.Length > 0 && arguments.All(argument => !argument.IsValueType);
        }
    }
}
