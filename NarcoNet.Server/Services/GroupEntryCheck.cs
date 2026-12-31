using System.Text.RegularExpressions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

namespace NarcoNet.Server.Services;

/// <summary>
///     Finds 'only' and 'firstTime' entries that name nothing on this server.
///
///     Reported and not refused, because the mod may be installed later. It has to be said, though:
///     an 'only' entry with a typo leaves the mod it was meant for open to everyone.
/// </summary>
public static class GroupEntryCheck
{
    private static readonly char[] Wildcards = ['*', '?', '[', '{'];

    /// <summary>Deeper than any mod, and an end to a folder that links to itself.</summary>
    private const int MaxDepth = 20;

    /// <summary>One sentence for each entry that matches nothing.</summary>
    public static List<string> Problems(NarcoNetConfig config, ServerPathService paths)
    {
        var problems = new List<string>();

        foreach ((string name, ProfileOverride profile) in config.Profiles)
        {
            problems.AddRange(Unmatched(profile.Only).Select(entry =>
                $"profile '{name}' has 'only: {entry}', which matches nothing on this server. If it is a typo, "
                + $"EVERYONE gets the mod it was meant for.{Suggest(entry)}"));
            problems.AddRange(FirstTime(profile.FirstTimeToAdd, $"profile '{name}'"));
        }

        problems.AddRange(FirstTime(config.FirstTime, "the config"));

        return problems;

        IEnumerable<string> FirstTime(IEnumerable<FirstTimeRule> rules, string owner) =>
            Unmatched(rules.Select(rule => rule.Path)).Select(entry =>
                $"{owner} has 'firstTime: {entry}', which matches nothing on this server. If it is a typo, the file "
                + $"it was meant for replaces the players' own at every start.{Suggest(entry)}");

        IEnumerable<string> Unmatched(IEnumerable<string> entries) => entries.Where(entry => !Matches(entry, paths));

        string Suggest(string entry) => Matches(entry + ".dll", paths) ? $" Did you mean '{entry}.dll'?" : string.Empty;
    }

    private static bool Matches(string entry, ServerPathService paths)
    {
        // Searched from the last folder that is spelled out, and by the same rule that withholds the
        // file: unlike the disk of a Linux server, it does not look at case.
        int wildcard = entry.IndexOfAny(Wildcards);
        int end = (wildcard < 0 ? entry : entry[..wildcard]).LastIndexOf('/');
        string parent = end < 0 ? string.Empty : entry[..end];

        string root = parent.Length == 0 ? paths.GameRoot : paths.ResolveFullPath(parent);
        if (!Directory.Exists(root))
        {
            return false;
        }

        Regex pattern = Glob.CreateNoEnd(entry);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = wildcard >= 0,
            MaxRecursionDepth = MaxDepth,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
        };

        return Directory.EnumerateFileSystemEntries(root, "*", options).Any(found =>
        {
            string below = PathHelper.ToUnixPath(Path.GetRelativePath(root, found));

            return pattern.IsMatch(parent.Length == 0 ? paths.ToCanonical(below) : $"{parent}/{below}");
        });
    }
}
