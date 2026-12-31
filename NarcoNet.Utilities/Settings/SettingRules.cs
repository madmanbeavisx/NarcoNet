using System.Text.Json;

namespace NarcoNet.Utilities.Settings;

/// <summary>What the server decides about the value of a setting.</summary>
public enum SettingRuleKind
{
    /// <summary>Nothing. The value is the player's own.</summary>
    Own,

    /// <summary>The value one time. After that it is the player's own.</summary>
    Start,

    /// <summary>The value at every start, and a change is put back.</summary>
    Locked,
}

/// <summary>What the player sees of a setting in the F12 menu.</summary>
public enum MenuChoice
{
    Shown,
    Greyed,
    Hidden,
}

/// <summary>One setting of a client mod that the server decides something about.</summary>
/// <param name="File">In the folder BepInEx/config, with forward slashes.</param>
/// <param name="Section">The section name inside the cfg file.</param>
/// <param name="Key">The setting key inside the section.</param>
/// <param name="Value">Null when the value is the player's own.</param>
/// <param name="Rule">Whether the value is the player's own, a starting value, or locked.</param>
/// <param name="Round">A starting value is given again when this is higher than what the player got before.</param>
/// <param name="Menu">How the setting appears in the F12 configuration menu.</param>
public sealed record SettingRule(string File, string Section, string Key, string? Value,
    SettingRuleKind Rule, int Round, MenuChoice Menu);

/// <summary>The choice for the settings of a file that have no rule of their own.</summary>
public sealed record FileMenuRule(string File, MenuChoice Menu);

/// <summary>Everything the server decides about one player's settings.</summary>
/// <param name="Format">The schema format version.</param>
/// <param name="Settings">Per-setting rules for this player.</param>
/// <param name="Files">File-wide F12 menu choices for settings without a rule of their own.</param>
/// <param name="TakesOver">The ID of an SPT Server Manager whose Server Settings plugin NarcoNet replaces.</param>
public sealed record SettingRules(int Format, IReadOnlyList<SettingRule> Settings,
    IReadOnlyList<FileMenuRule> Files, string? TakesOver = null)
{
    public const int CurrentFormat = 1;

    public static SettingRules Empty { get; } = new(CurrentFormat, [], []);

    /// <summary>Whether every part is there. JSON may leave out what the types say is never null.</summary>
    internal bool IsWhole =>
        Format == CurrentFormat && Settings is not null && Files is not null
        && Settings.All(rule => rule is { File: not null, Section: not null, Key: not null }
            && (rule.Rule == SettingRuleKind.Own || rule.Value is not null))
        && Files.All(rule => rule is { File: not null });

    /// <summary>The rules, or null if they are damaged or made for another version.</summary>
    public static SettingRules? Read(string json)
    {
        try
        {
            return SettingsJson.Read<SettingRules>(json) is { IsWhole: true } rules ? rules : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string Write() => SettingsJson.Write(this);
}
