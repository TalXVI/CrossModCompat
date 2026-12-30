using System;
using System.Runtime.InteropServices;

// Icalls that some static ctors need before their methods even compile
internal static class NativeStubs
{
    // Mono keeps the raw pointers, so these can't get collected
    private static readonly MarkerStub marker = (_, _, _, _) => IntPtr.Zero;
    private static readonly LayerStub layer = _ => 5;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr MarkerStub(IntPtr name, ushort category, int flags, int metadata);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LayerStub(IntPtr name);

    [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_add_internal_call(string name, IntPtr method);

    // TMP_Text's static ctor makes ProfilerMarkers
    internal static void ProfilerMarkers() =>
        mono_add_internal_call(
            "Unity.Profiling.LowLevel.Unsafe.ProfilerUnsafeUtility::CreateMarker_Injected",
            Marshal.GetFunctionPointerForDelegate(marker)
        );

    internal static void Layers() =>
        mono_add_internal_call(
            "UnityEngine.LayerMask::NameToLayer_Injected",
            Marshal.GetFunctionPointerForDelegate(layer)
        );
}
