using System.Text.RegularExpressions;

using NarcoNet.Server.Models;
using NarcoNet.Utilities;

namespace NarcoNet.Server.Services;

/// <summary>
///     Reads the parts of config.yaml that say who is in a group, which files are only for that
///     group, and which files are given once.
///
///     Strict on purpose. A mistake here either shows a group's mods to everyone or takes mods away
///     from everyone else, so anything unclear stops the server with the reason.
/// </summary>
internal static class GroupConfigReader
{
    private const string FikaPluginDirectory = "BepInEx/plugins/Fika";

    private static readonly Regex ProfileId = new("^[0-9a-fA-F]{24}$");

    /// <summary>
    ///     Paths every client needs. An 'only' entry covering one of them would take it away from
    ///     every other player, NarcoNet itself included.
    /// </summary>
    private static readonly string[] NeededByEveryone =
    [
        "BepInEx/plugins",
        "BepInEx/patchers",
        FikaPluginDirectory,
        $"{FikaPluginDirectory}/Fika.Core.dll",
        $"BepInEx/plugins/{NarcoNetConstants.PluginDirectoryName}",
        $"BepInEx/plugins/{NarcoNetConstants.PluginDirectoryName}/NarcoNet.dll",
        .. NarcoNetConstants.SptClientFiles,
    ];

    private static readonly string[] GroupKeys = ["fikaAdmins", "members", "only", "firstTime"];
    private static readonly string[] ProfileKeys = ["syncPaths", "exclusions", .. GroupKeys];

    private static readonly Regex DriveLetter = new("^[a-zA-Z]:");

    /// <summary>Add the group keys of one profile to what was already read of it.</summary>
    public static ProfileOverride ReadProfile(ProfileOverride profile, Dictionary<object, object> body, string name)
    {
        string owner = $"profile '{name}'";
        RefuseMisspelledKeys(body, owner);

        (List<object> firstTimeAdd, List<string> firstTimeRemove) = ConfigService.ReadAddRemove(body, "firstTime", name);

        ProfileOverride read = profile with
        {
            FikaAdmins = ReadFlag(body, "fikaAdmins", owner),
            Members = ReadMembers(body, owner),
            Only = [.. ReadStrings(body, "only", owner).Select(entry => ReadOnlyEntry(entry, owner))],
            FirstTimeToAdd = ReadFirstTime(firstTimeAdd, owner),
            FirstTimeToRemove = firstTimeRemove,
        };

        if (read.IsGroup && name.Equals(ProfileResolver.HeadlessName, StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(owner, "cannot be a group. A headless client asks for this profile itself; remove "
                + "'fikaAdmins' and 'members', or give the group another name");
        }

        if (read.Only.Count > 0 && !read.IsGroup)
        {
            throw Refuse(owner, $"has 'only: {string.Join(", ", read.Only)}' but no members, so nobody would get "
                + "these files. Add 'fikaAdmins: true' or 'members'");
        }

        return read;
    }

    /// <summary>
    ///     A misspelled 'only' would give everyone the group's mods. Unknown keys in a profile that has
    ///     nothing to do with groups are ignored, as they always were.
    /// </summary>
    private static void RefuseMisspelledKeys(Dictionary<object, object> body, string owner)
    {
        List<string> keys = [.. body.Keys.Select(key => key.ToString() ?? string.Empty)];
        bool usesGroupKeys = keys.Exists(GroupKeys.Contains);

        foreach (string key in keys.Where(key => !ProfileKeys.Contains(key)))
        {
            string? meant = Array.Find(GroupKeys, known => Distance(key.ToLowerInvariant(), known.ToLowerInvariant()) <= 2);

            if (meant != null || usesGroupKeys)
            {
                throw Refuse(owner, $"has the unknown key '{key}'"
                    + (meant != null ? $". Did you mean '{meant}'?" : $". Known are {string.Join(", ", ProfileKeys)}"));
            }
        }
    }

    /// <summary>How many letters have to be added, dropped or changed to turn one word into the other.</summary>
    private static int Distance(string left, string right)
    {
        int[] row = [.. Enumerable.Range(0, right.Length + 1)];

        for (var i = 1; i <= left.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;

            for (var j = 1; j <= right.Length; j++)
            {
                int changed = diagonal + (left[i - 1] == right[j - 1] ? 0 : 1);
                diagonal = row[j];
                row[j] = Math.Min(changed, Math.Min(row[j], row[j - 1]) + 1);
            }
        }

        return row[^1];
    }

    /// <summary>Read a 'firstTime' list, whose entries are a path or an object with 'path' and 'round'.</summary>
    public static List<FirstTimeRule> ReadFirstTime(IEnumerable<object>? entries, string owner) =>
        [.. (entries ?? []).Select(entry => ReadFirstTimeEntry(entry, owner))];

    private static FirstTimeRule ReadFirstTimeEntry(object entry, string owner)
    {
        if (entry is not Dictionary<object, object> body)
        {
            return new FirstTimeRule(ReadPattern(entry, "firstTime", owner));
        }

        string path = ReadPattern(body.GetValueOrDefault("path"), "firstTime", owner);

        if (!body.TryGetValue("round", out object? rawRound))
        {
            return new FirstTimeRule(path);
        }

        if (!int.TryParse(rawRound?.ToString(), out int round) || round < 1)
        {
            throw Refuse(owner, $"has 'round: {rawRound}' for '{path}'. Write a whole number from 1 up");
        }

        return new FirstTimeRule(path, round);
    }

    private static List<string> ReadMembers(Dictionary<object, object> body, string owner)
    {
        List<string> members = [.. ReadStrings(body, "members", owner).Select(member => member.Trim())];

        foreach (string member in members.Where(member => !ProfileId.IsMatch(member)))
        {
            throw Refuse(owner, $"has the member '{member}', which is not an SPT profile ID. It is the name of the "
                + "player's file in 'user/profiles', without '.json': 24 letters and digits");
        }

        return members;
    }

    private static string ReadOnlyEntry(string entry, string owner)
    {
        string pattern = ReadPattern(entry, "only", owner);

        // 'Folder/' and 'Folder/**' name what is inside and not the folder, whose name would show.
        string whole = pattern;
        while (whole.EndsWith('/') || whole.EndsWith("/**", StringComparison.Ordinal))
        {
            whole = whole.EndsWith('/') ? whole[..^1] : whole[..^3];
        }

        Regex compiled = Glob.CreateNoEnd(whole);
        string? needed = NeededByEveryone.FirstOrDefault(path => compiled.IsMatch(path));
        if (whole.Length == 0 || needed != null)
        {
            throw Refuse(owner, $"has 'only: {pattern}', which covers '{needed}'. Every player needs that, so it "
                + "cannot belong to one group. Name the group's own mods instead");
        }

        return whole;
    }

    private static string ReadPattern(object? raw, string key, string owner)
    {
        string pattern = (raw as string ?? string.Empty).Trim();

        if (pattern.Length == 0)
        {
            throw Refuse(owner, $"has an entry in '{key}' without a path");
        }

        if (pattern.Contains('\\'))
        {
            throw Refuse(owner, $"has '{pattern}' in '{key}'. Write paths with forward slashes");
        }

        // None of these can match anything, which for 'only' would mean that everyone gets the file.
        if (pattern.StartsWith('/') || pattern.StartsWith("./", StringComparison.Ordinal)
            || pattern.StartsWith("../", StringComparison.Ordinal) || pattern.StartsWith("user/", StringComparison.OrdinalIgnoreCase)
            || DriveLetter.IsMatch(pattern))
        {
            throw Refuse(owner, $"has '{pattern}' in '{key}'. Write the path from the game folder, such as "
                + "'BepInEx/plugins/Mod' or 'SPT_Runtime/user/mods/Mod'");
        }

        return pattern;
    }

    private static bool ReadFlag(Dictionary<object, object> body, string key, string owner)
    {
        if (!body.TryGetValue(key, out object? raw))
        {
            return false;
        }

        return bool.TryParse(raw?.ToString(), out bool value)
            ? value
            : throw Refuse(owner, $"has '{key}: {raw}'. Write true or false");
    }

    private static List<string> ReadStrings(Dictionary<object, object> body, string key, string owner)
    {
        if (!body.TryGetValue(key, out object? raw) || raw is null or "")
        {
            return [];
        }

        return raw is List<object> list
            ? [.. list.Select(item => item?.ToString() ?? string.Empty)]
            : throw Refuse(owner, $"has '{key}: {raw}', which is not a list. Use '{key}: [...]'");
    }

    private static InvalidOperationException Refuse(string owner, string reason) =>
        new($"NarcoNet: {owner} {reason}.");
}
