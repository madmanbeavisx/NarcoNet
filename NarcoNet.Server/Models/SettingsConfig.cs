using NarcoNet.Utilities.Settings;

namespace NarcoNet.Server.Models;

/// <summary>What settings.yaml says in one place about a setting. Null means that it is not written there.</summary>
public sealed record SettingEntry(string? Value, SettingRuleKind? Rule, int? Round, MenuChoice? Menu);

/// <summary>What settings.yaml says in one place about a file, and about the settings in it.</summary>
public sealed record FileEntry(MenuChoice? Menu, IReadOnlyDictionary<(string Section, string Key), SettingEntry> Settings);

/// <summary>The content of settings.yaml.</summary>
public sealed class SettingsConfig
{
    public const string Everyone = "everyone";

    private static readonly FileEntry NothingWritten = new(null, new Dictionary<(string, string), SettingEntry>());

    public static SettingsConfig Empty { get; } = new();

    /// <summary>The ID of the SPT Server Manager whose Server Settings plugin NarcoNet replaces, or null.</summary>
    public string? TakesOver { get; init; }

    /// <summary>Groups the file names and config.yaml does not have. What it says about them is left out.</summary>
    public IReadOnlyList<string> UnknownGroups { get; init; } = [];

    /// <summary>By <see cref="Everyone"/> or the profile's name, then by file.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, FileEntry>> Parts { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, FileEntry>>();

    /// <summary>Changes with the content of the file.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>The rules of a player with this profile, or of one without any.</summary>
    public SettingRules For(string? profile)
    {
        IReadOnlyDictionary<string, FileEntry>? everyone = Parts.GetValueOrDefault(Everyone);
        IReadOnlyDictionary<string, FileEntry>? group =
            profile is null || profile.Equals(Everyone, StringComparison.OrdinalIgnoreCase) ? null : Parts.GetValueOrDefault(profile);

        var settings = new List<SettingRule>();
        var files = new List<FileMenuRule>();

        IEnumerable<string> names = (everyone?.Keys ?? []).Concat(group?.Keys ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            FileEntry all = everyone?.GetValueOrDefault(name) ?? NothingWritten;
            FileEntry own = group?.GetValueOrDefault(name) ?? NothingWritten;
            MenuChoice? menu = own.Menu ?? all.Menu;

            if (menu is { } choice)
            {
                files.Add(new FileMenuRule(name, choice));
            }

            settings.AddRange(all.Settings.Keys.Union(own.Settings.Keys)
                .Select(setting => Merge(name, setting, all, own))
                .Where(rule => menu is not null || rule is not { Rule: SettingRuleKind.Own, Menu: MenuChoice.Shown }));
        }

        return new SettingRules(SettingRules.CurrentFormat, settings, files, TakesOver);
    }

    private static SettingRule Merge(string file, (string Section, string Key) setting, FileEntry all, FileEntry own)
    {
        SettingEntry? everyone = all.Settings.GetValueOrDefault(setting);
        SettingEntry? group = own.Settings.GetValueOrDefault(setting);

        // Value, rule and round belong together. A group that only says 'f12' keeps everyone's.
        SettingEntry? decides = group?.Rule is not null ? group : everyone;
        SettingRuleKind rule = decides?.Rule ?? SettingRuleKind.Own;

        // The nearest choice counts. One for a whole file does not say that a locked setting looks free.
        MenuChoice menu = group?.Menu ?? Unlocked(own.Menu) ?? everyone?.Menu ?? Unlocked(all.Menu)
            ?? (rule == SettingRuleKind.Locked ? MenuChoice.Greyed : MenuChoice.Shown);

        return new SettingRule(file, setting.Section, setting.Key, decides?.Value, rule, decides?.Round ?? 1, menu);

        MenuChoice? Unlocked(MenuChoice? choice) =>
            choice == MenuChoice.Shown && rule == SettingRuleKind.Locked ? MenuChoice.Greyed : choice;
    }
}
