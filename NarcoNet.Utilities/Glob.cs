using System.Text.RegularExpressions;

namespace NarcoNet.Utilities;

public static class Glob
{
    private const string DotPattern = @"\.";
    private const string RestPattern = "(.+)";
    private static readonly Regex DotRe = new(@"\.", RegexOptions.Compiled);

    private static readonly Regex RestRe = new(@"\*\*$", RegexOptions.Compiled);

    private static readonly Regex GlobRe = new(@"(?:\*\*\/|\*\*|\*)", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> GlobPatterns =
        new()
        {
            ["*"] = "([^/]+)", // no backslashes
            ["**"] = "(.+/)?([^/]+)", // short for "**/*"
            ["**/"] = "(.+/)?" // one or more directories
        };

    private static string MapToPattern(string str)
    {
        return GlobPatterns[str];
    }

    private static string Replace(string glob)
    {
        // A trailing / means "this directory and everything in it"
        if (glob.EndsWith("/"))
            glob += "**";

        return GlobRe.Replace(RestRe.Replace(DotRe.Replace(glob, DotPattern), RestPattern),
            match => MapToPattern(match.Value));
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

    public static Regex CreateNoEnd(object glob)
    {
        string pattern = glob is string[] globArray ? Join(globArray) : Replace((string)glob);
        return new Regex($"^{pattern}", Options);
    }
}
