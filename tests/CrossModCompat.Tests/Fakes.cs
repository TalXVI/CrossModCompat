using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using HarmonyLib;
using Object = UnityEngine.Object;

// Objects that never ran a constructor. The pointer goes nowhere, it's only there so Unity thinks they're alive
internal static class Fakes
{
    internal static readonly FieldInfo Pointer = AccessTools.Field(typeof(Object), "m_CachedPtr");
    private static int nextPointer = 91000;

    internal static T Fake<T>()
        where T : class => (T)Fake(typeof(T));

    internal static object Fake(Type type)
    {
        object result = FormatterServices.GetUninitializedObject(type);

        if (typeof(Object).IsAssignableFrom(type))
            Pointer.SetValue(result, new IntPtr(++nextPointer));

        return result;
    }
}

// Unity 6 reads the instance ID straight out of m_CachedPtr, so anything that asks for it needs real memory there
internal sealed class NativeFakes : IDisposable
{
    // Never starts over, some mods remember things by instance ID
    private static int identity;
    private readonly List<IntPtr> pointers = [];

    internal T Fake<T>()
        where T : Object => (T)Fake(typeof(T));

    internal Object Fake(Type type)
    {
        var result = (Object)FormatterServices.GetUninitializedObject(type);
        AssignPointer(result);
        return result;
    }

    internal void AssignPointer(Object target)
    {
        IntPtr pointer = Marshal.AllocHGlobal(sizeof(long));
        pointers.Add(pointer);
        Marshal.WriteInt64(pointer, ++identity);
        Fakes.Pointer.SetValue(target, pointer);
    }

    // Fine to keep using it after this
    public void Dispose()
    {
        foreach (IntPtr pointer in pointers)
            Marshal.FreeHGlobal(pointer);

        pointers.Clear();
    }
}
