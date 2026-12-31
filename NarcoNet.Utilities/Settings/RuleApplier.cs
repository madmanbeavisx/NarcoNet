using System.Text;

namespace NarcoNet.Utilities.Settings;

/// <summary>A rule that gave a setting another value than it had.</summary>
public sealed record AppliedChange(SettingRule Rule);

/// <summary>
///     Puts the server's values into the settings files. A file that cannot be read or written is left
///     as it is, and the others are still done: nothing here may keep the game from starting.
/// </summary>
/// <param name="configFolder">BepInEx/config</param>
/// <param name="log">Receives warnings when a setting or file is skipped.</param>
public sealed class RuleApplier(string configFolder, Action<string> log)
{
    private const string TemporaryExtension = ".narconet.tmp";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Mark = [0xEF, 0xBB, 0xBF];

    /// <summary>Writes locked values, and starting values that are due.</summary>
    /// <param name="rules">The server's setting rules to consider.</param>
    /// <param name="roundOf">The round of a starting value that the player already got, or 0.</param>
    /// <returns>
    ///     The rules that were carried out, and those that changed a value that was there. A setting that
    ///     the file did not have yet is no change, since no mod can have read it.
    /// </returns>
    public (IReadOnlyList<SettingRule> Done, IReadOnlyList<AppliedChange> Changed) Apply(
        IReadOnlyList<SettingRule> rules, Func<SettingRule, int> roundOf)
    {
        var done = new List<SettingRule>();
        var changed = new List<AppliedChange>();

        IEnumerable<IGrouping<string, SettingRule>> files = rules
            .Where(rule => IsDue(rule, roundOf) && IsAllowed(rule))
            .GroupBy(rule => rule.File, StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<string, SettingRule> file in files)
        {
            try
            {
                List<AppliedChange> different = Change(Inside(file.Key), [.. file]);
                done.AddRange(file);
                changed.AddRange(different);
            }
            catch (Exception e)
            {
                log($"NarcoNet: the settings file '{file.Key}' was left as it is: {e.Message}");
            }
        }

        return (done, changed);
    }

    /// <summary>Whether a rule has a value to write now.</summary>
    public static bool IsDue(SettingRule rule, Func<SettingRule, int> roundOf) =>
        rule.Value is not null
        && (rule.Rule == SettingRuleKind.Locked || (rule.Rule == SettingRuleKind.Start && rule.Round > roundOf(rule)));

    private bool IsAllowed(SettingRule rule)
    {
        if (CfgText.IsName(rule.Section) && CfgText.IsName(rule.Key))
        {
            return true;
        }

        log($"NarcoNet: '{rule.Key}' in '{rule.Section}' of '{rule.File}' was left out. BepInEx does not take such a name.");
        return false;
    }

    private static List<AppliedChange> Change(string file, IReadOnlyList<SettingRule> rules)
    {
        byte[] before = File.Exists(file) ? File.ReadAllBytes(file) : [];
        bool hasMark = before.AsSpan().StartsWith(Mark);
        string old = Utf8.GetString(hasMark ? before.AsSpan(Mark.Length) : before);

        Dictionary<(string, string), string> values =
            new CfgText(old).Entries.ToDictionary(entry => (entry.Section, entry.Key), entry => entry.Value);
        string text = rules.Aggregate(old, (now, rule) => new CfgText(now).With(rule.Section, rule.Key, rule.Value!));

        if (text != old)
        {
            Replace(file, [.. hasMark ? Mark : [], .. Utf8.GetBytes(text)]);
        }

        return [.. rules
            .Where(rule => values.TryGetValue((rule.Section, rule.Key), out string? had) && had != rule.Value!.Trim())
            .Select(rule => new AppliedChange(rule))];
    }

    /// <summary>The rules come from the server, so their paths must not lead out of the folder.</summary>
    private string Inside(string path)
    {
        string[] parts = path.Split('/', '\\');
        if (path.Contains(':') || parts.Any(part => part.TrimEnd('.', ' ').Length == 0))
        {
            throw new IOException("Its path is not allowed.");
        }

        return Path.Combine([configFolder, .. parts]);
    }

    /// <summary>Written beside it first, so that a file is never half there.</summary>
    internal static void Replace(string file, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + TemporaryExtension;
        try
        {
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
