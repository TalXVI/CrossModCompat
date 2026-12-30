using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

// Swaps static fields and puts the first values back at the end
internal sealed class SavedStatics : IDisposable
{
    private readonly Dictionary<FieldInfo, object?> saved = [];

    internal void Replace(Type type, string name, object? value)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        if (!saved.ContainsKey(field))
            saved[field] = field.GetValue(null);

        field.SetValue(null, value);
    }

    public void Dispose()
    {
        foreach (KeyValuePair<FieldInfo, object?> field in saved)
            field.Key.SetValue(null, field.Value);

        saved.Clear();
    }
}
