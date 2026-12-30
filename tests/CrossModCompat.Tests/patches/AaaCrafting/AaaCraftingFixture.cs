using System;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

internal sealed class AaaCraftingFixture : IDisposable
{
    private readonly FieldInfo overrideField;
    private readonly FieldInfo durationField;
    private readonly object previousOverride;
    private readonly object previousDuration;
    private readonly ConfigEntryBase overrideSetting;
    internal readonly ConfigEntry<float> Duration;

    internal AaaCraftingFixture(Assembly assembly)
    {
        Type plugin = assembly.GetType("AzuAntiArthriticCrafting.AzuAntiArthriticCraftingPlugin", true)!;
        overrideField = AccessTools.Field(plugin, "OverrideCraftingDuration");
        durationField = AccessTools.Field(plugin, "CraftingDuration");
        previousOverride = overrideField.GetValue(null);
        previousDuration = durationField.GetValue(null);

        var config = new ConfigFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sandbox", "aaa.cfg"), false)
        {
            SaveOnConfigSet = false,
        };

        Type toggle = plugin.GetNestedType("Toggle")!;
        overrideSetting = ToggleSetting.Bind(config, toggle, "fixture", "Override", 1);
        Duration = config.Bind("fixture", "Duration", 0.25f);
        overrideField.SetValue(null, overrideSetting);
        durationField.SetValue(null, Duration);
    }

    internal void Set(bool enabled, float seconds = 0.25f)
    {
        overrideSetting.BoxedValue = Enum.ToObject(overrideSetting.SettingType, enabled ? 1 : 0);
        Duration.Value = seconds;
    }

    public void Dispose()
    {
        overrideField.SetValue(null, previousOverride);
        durationField.SetValue(null, previousDuration);
    }
}
