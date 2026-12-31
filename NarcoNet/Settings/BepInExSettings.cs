using BepInEx.Configuration;

using NarcoNet.Utilities.Settings;

namespace NarcoNet.Settings;

/// <summary>What NarcoNet needs to know about BepInEx's settings.</summary>
internal static class BepInExSettings
{
    /// <summary>The setting a rule is for. Null if no mod can have a setting with that name.</summary>
    public static ConfigDefinition? Definition(SettingRule rule)
    {
        try
        {
            return new ConfigDefinition(rule.Section, rule.Key);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    ///     A value as the mod writes it once it has it: "1" may become "1.0", or the most that is allowed.
    ///     Throws if the mod cannot read the value.
    /// </summary>
    public static string AsWritten(this ConfigEntryBase setting, string value)
    {
        object read = TomlTypeConverter.ConvertToValue(value, setting.SettingType);
        if (setting.Description?.AcceptableValues is { } allowed)
        {
            read = allowed.Clamp(read);
        }

        return TomlTypeConverter.ConvertToString(read, setting.SettingType);
    }
}
