using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using NarcoNet.Server.Models;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace NarcoNet.Server.Services;

/// <summary>
///     Reads settings.yaml. Strict on purpose: a misspelled word would leave a setting open that the
///     server owner believes to be locked, so anything unclear is refused with its place and value.
/// </summary>
public static class SettingsReader
{
    private const string TakesOver = "takesOver";
    private const string Menu = "f12";

    private static readonly Regex ManagerId = new("^[0-9a-fA-F]{32}$");
    private static readonly string[] EntryKeys = ["value", "rule", "round", Menu];

    private static readonly Dictionary<string, SettingRuleKind> RuleWords = new()
    {
        ["own"] = SettingRuleKind.Own, ["start"] = SettingRuleKind.Start, ["locked"] = SettingRuleKind.Locked,
    };

    private static readonly Dictionary<string, MenuChoice> MenuWords = new()
    {
        ["shown"] = MenuChoice.Shown, ["greyed"] = MenuChoice.Greyed, ["hidden"] = MenuChoice.Hidden,
    };

    /// <summary>Files whose settings decide how the game and NarcoNet itself start.</summary>
    private static readonly string[] OwnFiles =
        ["BepInEx.cfg", .. NarcoNetConstants.PluginSettingsFiles.Select(path => Path.GetFileName(path))];

    /// <param name="yaml">The text of the file.</param>
    /// <param name="profiles">The names of the profiles in config.yaml.</param>
    /// <exception cref="InvalidOperationException">Says what is wrong and where.</exception>
    public static SettingsConfig Read(string yaml, IReadOnlyCollection<string> profiles)
    {
        string? takesOver = null;
        var unknown = new List<string>();
        var parts = new Dictionary<string, IReadOnlyDictionary<string, FileEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach ((string name, object? body) in Entries(Parse(yaml), "the file"))
        {
            if (name == TakesOver)
            {
                takesOver = body as string is { } id && ManagerId.IsMatch(id)
                    ? id
                    : throw Refuse(TakesOver, $"has '{body}', which is not the ID of an SPT Server Manager");
                continue;
            }

            string place = $"'{name}'";
            if (!name.Equals(SettingsConfig.Everyone, StringComparison.OrdinalIgnoreCase)
                && !profiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                unknown.Add(name);
                continue;
            }

            if (!parts.TryAdd(name, ReadFiles(body, place)))
            {
                throw Refuse(place, "is there twice");
            }
        }

        return new SettingsConfig
        {
            TakesOver = takesOver,
            UnknownGroups = unknown,
            Parts = parts,
            Version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml))),
        };
    }

    private static object? Parse(string yaml)
    {
        try
        {
            return new DeserializerBuilder().WithDuplicateKeyChecking().Build().Deserialize<object?>(yaml);
        }
        catch (YamlException e)
        {
            throw Refuse($"line {e.Start.Line}", $"cannot be read: {e.InnerException?.Message ?? e.Message}");
        }
    }

    private static Dictionary<string, FileEntry> ReadFiles(object? body, string group)
    {
        var files = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach ((string file, object? content) in Entries(body, group))
        {
            string place = $"{group}, file '{file}'";
            CheckFile(file, place);

            if (!files.TryAdd(file, ReadFile(content, place)))
            {
                throw Refuse(place, "is there twice");
            }
        }

        return files;
    }

    private static FileEntry ReadFile(object? body, string place)
    {
        MenuChoice? menu = null;
        var settings = new Dictionary<(string, string), SettingEntry>();

        foreach ((string section, object? content) in Entries(body, place))
        {
            // A word is the choice for the whole file. With settings below it, it is a section of that name.
            if (section == Menu && content is string word)
            {
                menu = Word(MenuWords, Menu, word, place);
                continue;
            }

            string inSection = $"{place}, section '{section}'";
            CheckName(section, inSection);
            foreach ((string key, object? entry) in Entries(content, inSection))
            {
                string inSetting = $"{inSection}, setting '{key}'";
                CheckName(key, inSetting);
                settings.Add((section, key), ReadEntry(entry, inSetting));
            }
        }

        return new FileEntry(menu, settings);
    }

    private static SettingEntry ReadEntry(object? body, string place)
    {
        if (body is not Dictionary<object, object> { Count: > 0 })
        {
            throw Refuse(place, $"has '{body}'. Write it as {{ value: ..., rule: locked }}");
        }

        string? value = null, rule = null, round = null, menu = null;
        foreach ((string key, object? raw) in Entries(body, place))
        {
            if (!EntryKeys.Contains(key))
            {
                throw Refuse(place, $"has the unknown word '{key}'. Known are {string.Join(", ", EntryKeys)}");
            }

            string text = raw as string
                ?? throw Refuse(place, $"has '{key}: {(raw is null ? "''" : "...")}'. Write one word or number, and \"\" for an empty value");
            _ = key switch
            {
                "value" => value = text,
                "rule" => rule = text,
                "round" => round = text,
                _ => menu = text,
            };
        }

        SettingRuleKind? kind = rule is null ? null : Word(RuleWords, "rule", rule, place);
        CheckValue(value, kind, place);
        return new SettingEntry(value, kind, ReadRound(round, kind, place), menu is null ? null : Word(MenuWords, Menu, menu, place));
    }

    private static void CheckValue(string? value, SettingRuleKind? rule, string place)
    {
        if (value is null)
        {
            if (rule is SettingRuleKind.Locked or SettingRuleKind.Start)
            {
                throw Refuse(place, $"has the rule '{rule.ToString()!.ToLowerInvariant()}' and no value");
            }

            return;
        }

        if (rule is null or SettingRuleKind.Own)
        {
            throw Refuse(place, $"has the value '{value}'. With a value, write 'rule: locked' or 'rule: start'");
        }

        if (value.AsSpan().ContainsAny('\r', '\n'))
        {
            throw Refuse(place, $"has a value of more than one line: '{value}'");
        }
    }

    private static int? ReadRound(string? text, SettingRuleKind? rule, string place)
    {
        if (text is null)
        {
            return null;
        }

        if (!int.TryParse(text, out int round) || round < 1)
        {
            throw Refuse(place, $"has 'round: '{text}''. Write a whole number from 1 up");
        }

        return rule == SettingRuleKind.Start
            ? round
            : throw Refuse(place, $"has the round '{text}'. Only 'rule: start' has rounds");
    }

    private static T Word<T>(Dictionary<string, T> words, string key, string text, string place) where T : struct =>
        words.TryGetValue(text, out T word)
            ? word
            : throw Refuse(place, $"has '{key}: '{text}''. Known are {string.Join(", ", words.Keys)}");

    private static void CheckFile(string file, string place)
    {
        if (file.StartsWith(NarcoNetConstants.ClientConfigDirectory + "/", StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(place, $"is named from the game folder. Leave out '{NarcoNetConstants.ClientConfigDirectory}/'");
        }

        if (file.Contains('\\') || file.Contains(':') || !file.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)
            || file.Split('/').Any(part => part.TrimEnd('.', ' ').Length == 0))
        {
            throw Refuse(place, "is no settings file. Write its path in 'BepInEx/config' with forward slashes, such as 'some.mod.cfg'");
        }

        if (OwnFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
        {
            throw Refuse(place, "cannot have rules. BepInEx and NarcoNet need their own settings to start");
        }
    }

    private static void CheckName(string name, string place)
    {
        if (!CfgText.IsName(name))
        {
            throw Refuse(place, "has a name that BepInEx does not take. Copy it from the settings file");
        }
    }

    /// <summary>What is below a name. Nothing at all is fine: its lines may be commented out.</summary>
    private static IEnumerable<(string Name, object? Body)> Entries(object? node, string place) => node switch
    {
        null => [],
        Dictionary<object, object> map => map.Select(entry => (entry.Key?.ToString() ?? string.Empty, (object?)entry.Value)),
        _ => throw Refuse(place, $"has '{(node is string text ? text : "a list")}' where names with something below them belong"),
    };

    private static InvalidOperationException Refuse(string place, string reason) => new($"{SettingsFile.FileName}: {place} {reason}.");
}
