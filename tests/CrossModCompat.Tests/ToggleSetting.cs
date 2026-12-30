using System;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;

internal static class ToggleSetting
{
    private static readonly MethodInfo bind = typeof(ConfigFile)
        .GetMethods()
        .Single(method =>
            method.Name == "Bind"
            && method.IsGenericMethodDefinition
            && method.GetParameters().Length == 3
            && method.GetParameters()[0].ParameterType == typeof(ConfigDefinition)
        );

    // Every mod brings its own private Toggle enum, so there's no T to write down
    internal static ConfigEntryBase Bind(ConfigFile config, Type toggle, string section, string key, int value) =>
        (ConfigEntryBase)
            bind.MakeGenericMethod(toggle)
                .Invoke(
                    config,
                    [new ConfigDefinition(section, key), Enum.ToObject(toggle, value), new ConfigDescription("")]
                );
}
