using System.Text;
using System.Text.RegularExpressions;

namespace NarcoNet.Utilities;

public static class Glob
{
    /// <summary>Trailing '**' means everything below this point, across directories.</summary>
    private const string RestPattern = "(.+)";

    /// <summary>Longest first, so '**/' is never read as '**' followed by a literal slash.</summary>
    private static readonly string[] Tokens = ["**/", "**", "*"];

    private static readonly Dictionary<string, string> GlobPatterns =
        new()
        {
            ["*"] = "([^/]+)", // one path segment
            ["**"] = "(.+/)?([^/]+)", // short for "**/*"
            ["**/"] = "(.+/)?" // one or more directories
        };

    /// <summary>
    ///     Translate one glob into the body of a regular expression.
    ///
    ///     Everything that is not a glob token is a literal and is escaped. Only '.' used to be, so a
    ///     pattern naming a folder the way it is actually spelled on disk — 'Mod (1)', 'C++ Stuff',
    ///     'Mod [beta]' — had its punctuation compiled as regex. That either threw at startup or,
    ///     worse, matched something else: an exclusion that quietly matches the wrong path serves the
    ///     file it was meant to hold back.
    /// </summary>
    private static string Replace(string glob)
    {
        RejectBackslashes(glob);

        // A trailing / means "this directory and everything in it"
        if (glob.EndsWith("/"))
            glob += "**";

        // Taken off before scanning. A trailing '**' crosses directories, which is not what the
        // scanner's '**' (short for '**/*') means.
        bool rest = glob.EndsWith("**");
        if (rest)
            glob = glob.Substring(0, glob.Length - 2);

        var pattern = new StringBuilder();
        var literal = new StringBuilder();

        var index = 0;
        while (index < glob.Length)
        {
            string? token = MatchToken(glob, index);
            if (token == null)
            {
                literal.Append(glob[index]);
                index++;
                continue;
            }

            pattern.Append(Regex.Escape(literal.ToString()));
            literal.Clear();
            pattern.Append(GlobPatterns[token]);
            index += token.Length;
        }

        pattern.Append(Regex.Escape(literal.ToString()));

        if (rest)
            pattern.Append(RestPattern);

        return pattern.ToString();
    }

    /// <summary>The glob token starting at <paramref name="index"/>, or null when it is a literal.</summary>
    private static string? MatchToken(string glob, int index)
    {
        foreach (string token in Tokens)
        {
            if (index + token.Length <= glob.Length &&
                string.CompareOrdinal(glob, index, token, 0, token.Length) == 0)
            {
                return token;
            }
        }

        return null;
    }

    /// <summary>
    ///     Patterns are written with forward slashes; paths are normalised to them before matching.
    ///     A backslash in a pattern therefore matches nothing, whatever it was meant to say. Rejected
    ///     rather than escaped to a literal: silently excluding nothing is the failure mode that
    ///     looks exactly like working.
    /// </summary>
    private static void RejectBackslashes(string glob)
    {
        if (glob.IndexOf('\\') < 0)
        {
            return;
        }

        throw new ArgumentException(
            $"Pattern '{glob}' contains a backslash. Patterns must use forward slashes — paths are " +
            "normalised to them before matching, so a backslash can never match.",
            nameof(glob));
    }

    private static string Join(string[] globs)
    {
        return $"(({string.Join(")|(", Array.ConvertAll(globs, Replace))}))";
    }

    /// <summary>
    ///     Patterns match without regard to case. Everywhere else NarcoNet compares paths with
    ///     OrdinalIgnoreCase, mirroring the case-insensitive filesystem the game runs on, and a
    ///     pattern that fails only on case looks identical to one that works — it just silently
    ///     excludes nothing. The shipped headless list contained 'BepInEx/Plugins/...' with a capital
    ///     P and had therefore never matched anything.
    /// </summary>
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.IgnoreCase;

    public static Regex Create(object glob)
    {
        string pattern = glob is string[] globArray ? Join(globArray) : Replace((string)glob);
        return new Regex($"^{pattern}$", Options);
    }

    /// <summary>
    ///     Anchored at the start, then a separator or the end of the path: a pattern matches the path
    ///     it names and everything under it. 'BepInEx/plugins/spt' covers that folder, not a sibling
    ///     named 'SPTHelloWorld'. Write 'spt*' for the sibling.
    /// </summary>
    public static Regex CreateNoEnd(object glob)
    {
        string pattern = glob is string[] globArray ? Join(globArray) : Replace((string)glob);
        return new Regex($"^{pattern}($|/)", Options);
    }
}
