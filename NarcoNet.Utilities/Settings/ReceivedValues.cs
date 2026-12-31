using System.Text;
using System.Text.Json;

namespace NarcoNet.Utilities.Settings;

/// <summary>
///     Which starting values this PC was given, by which server and in which round. Not apart per
///     account, since all accounts on a PC share the mods' settings files.
/// </summary>
public sealed class ReceivedValues
{
    public const string FileName = "SettingsReceived.json";

    private const int CurrentFormat = 1;

    private readonly Dictionary<string, Dictionary<Setting, int>> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _takenOver = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Reads the list. A damaged one counts as empty. Null means that it cannot be read or written now:
    ///     no starting value may be given then, since it would be given again at every start.
    /// </summary>
    public static ReceivedValues? Load(string path, Action<string> log)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return new ReceivedValues();
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var reader = new StreamReader(file);
            text = reader.ReadToEnd();
        }
        catch (Exception e)
        {
            log($"NarcoNet: starting values have to wait, the list of those you got cannot be opened: {e.Message}");
            return null;
        }

        try
        {
            var received = new ReceivedValues();
            received.Take(SettingsJson.Read<Stored>(text));
            return received;
        }
        catch (Exception e)
        {
            log($"NarcoNet: the list of the starting values you got is damaged and starts anew: {e.Message}");
            return new ReceivedValues();
        }
    }

    public bool Save(string path, Action<string> log)
    {
        var stored = new Stored(CurrentFormat,
            _servers.ToDictionary(server => server.Key, server => server.Value
                .Select(given => new Given(given.Key.File, given.Key.Section, given.Key.Key, given.Value)).ToList()),
            [.. _takenOver]);
        try
        {
            RuleApplier.Replace(path, Encoding.UTF8.GetBytes(SettingsJson.Write(stored)));
            return true;
        }
        catch (Exception e)
        {
            log($"NarcoNet: could not note the starting values you got: {e.Message}");
            return false;
        }
    }

    /// <summary>The round in which the server gave this starting value, or 0.</summary>
    public int RoundOf(string server, SettingRule rule) =>
        _servers.GetValueOrDefault(server)?.GetValueOrDefault(Setting.Of(rule)) ?? 0;

    /// <summary>Notes the starting values among these rules as given.</summary>
    public void Note(string server, IEnumerable<SettingRule> done)
    {
        foreach (SettingRule rule in done.Where(rule => rule.Rule == SettingRuleKind.Start))
        {
            Note(server, Setting.Of(rule), rule.Round);
        }
    }

    /// <summary>Whether the notes of this SPT Server Manager's Server Settings were taken over before.</summary>
    public bool HasTakenOver(string manager) => _takenOver.Contains(manager);

    public void NoteTakenOver(string manager) => _takenOver.Add(manager);

    private void Note(string server, Setting setting, int round)
    {
        if (!_servers.TryGetValue(server, out Dictionary<Setting, int>? given))
        {
            _servers[server] = given = [];
        }

        given[setting] = Math.Max(round, given.GetValueOrDefault(setting));
    }

    private void Take(Stored stored)
    {
        foreach ((string server, List<Given> given) in stored.Servers ?? [])
        {
            foreach (Given one in given)
            {
                Note(server, new Setting(one.File.ToLowerInvariant(), one.Section, one.Key), one.Round);
            }
        }

        _takenOver.UnionWith(stored.TakenOver ?? []);
    }

    /// <summary>File names compare without regard to case, names inside a file with it, as for BepInEx.</summary>
    private readonly record struct Setting(string File, string Section, string Key)
    {
        public static Setting Of(SettingRule rule) => new(rule.File.ToLowerInvariant(), rule.Section, rule.Key);
    }

    private sealed record Given(string File, string Section, string Key, int Round);

    private sealed record Stored(int Format, Dictionary<string, List<Given>>? Servers, List<string>? TakenOver);
}
