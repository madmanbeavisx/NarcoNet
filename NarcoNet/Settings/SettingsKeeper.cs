using BepInEx.Configuration;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Settings;

/// <summary>One loaded mod's settings.</summary>
/// <param name="Mod">The loaded plugin's display name or GUID.</param>
/// <param name="File">In the folder BepInEx/config, with forward slashes.</param>
/// <param name="Config">The BepInEx configuration file held by the mod.</param>
public sealed record ModSettings(string Mod, string File, ConfigFile Config);

/// <summary>
///     Holds the server's settings in the running game. The patcher has already written the known ones
///     before the mods loaded; what a sync brings anew is applied here and stored for the patcher.
/// </summary>
public sealed class SettingsKeeper(string gameRoot, Func<IReadOnlyList<ModSettings>> mods, Action<string> log)
{
    private readonly string _storedFile = Path.Combine(gameRoot, NarcoNetConstants.DataDirectoryName, StoredRules.FileName);
    private readonly string _receivedFile = Path.Combine(gameRoot, NarcoNetConstants.DataDirectoryName, ReceivedValues.FileName);

    private readonly MenuMarks _marks = new(MenuMarks.DrawGreyed, log);

    /// <summary>The loaded mods, each with the number of settings it had when they were last looked at.</summary>
    private readonly Dictionary<ConfigFile, int> _seen = [];
    private readonly Dictionary<ConfigFile, SettingGuard> _guards = [];
    private SettingRules _rules = SettingRules.Empty;

    /// <summary>Guards the locked values of the stored rules, once all mods have loaded.</summary>
    public void Begin(string server, string player)
    {
        if (StoredRules.Load(_storedFile, log, out _).Of(server, player) is { } rules
            && !ServerSettingsTakeover.IsStillAtWork(gameRoot, rules.TakesOver))
        {
            Keep(rules);
        }
    }

    /// <summary>Stores the rules that a sync brought and applies them.</summary>
    /// <param name="server">The server ID that sent these rules.</param>
    /// <param name="address">Where the game reached the server.</param>
    /// <param name="player">The player profile ID these rules apply to.</param>
    /// <param name="rules">The setting rules received from the server.</param>
    /// <returns>
    ///     Whether something the owner changed gave a setting here another value, which some mods only
    ///     read at their start. A value that was merely put back does not count.
    /// </returns>
    public bool Take(string server, string address, string player, SettingRules rules)
    {
        StoredRules stored = StoredRules.Load(_storedFile, log, out _);
        HashSet<Decision> known = [.. (stored.Of(server, player) ?? SettingRules.Empty).Settings.Select(Decision.Of)];

        stored.Set(server, player, rules);
        stored.SetAddress(address, server);
        if (LaunchArguments.Read(Environment.GetCommandLineArgs()).Address is { } launched)
        {
            stored.SetAddress(launched, server);
        }

        bool isStored = stored.Save(_storedFile, log);
        if (ServerSettingsTakeover.IsStillAtWork(gameRoot, rules.TakesOver))
        {
            return false; // Its removal brings a restart, and the patcher then finds these rules.
        }

        bool isChanged = Apply(server, rules).Any(rule => !known.Contains(Decision.Of(rule)));

        // Without the record, the same rules would be new again after every restart.
        return isStored && isChanged;
    }

    /// <summary>Keeps settings that mods added since the last call.</summary>
    public void LookAgain()
    {
        if (_rules.Settings.Count == 0 && _rules.Files.Count == 0)
        {
            return;
        }

        foreach (ModSettings mod in mods())
        {
            if (mod.Config.Count != _seen.GetValueOrDefault(mod.Config))
            {
                Mark(mod);
                if (_guards.TryGetValue(mod.Config, out SettingGuard? guard))
                {
                    guard.KeepAll();
                }
            }
        }
    }

    /// <summary>Carries out the rules that have a value to give now.</summary>
    /// <returns>Those that changed a value.</returns>
    private List<SettingRule> Apply(string server, SettingRules rules)
    {
        ReceivedValues? received = ServerSettingsTakeover.LoadNotes(gameRoot, server, rules.TakesOver, log);
        int RoundOf(SettingRule rule) => received?.RoundOf(server, rule) ?? 0;
        List<SettingRule> due =
        [
            .. rules.Settings.Where(rule =>
                RuleApplier.IsDue(rule, RoundOf) && (rule.Rule != SettingRuleKind.Start || received is not null)),
        ];

        IReadOnlyList<ModSettings> loaded = mods();
        ILookup<string, ModSettings> byFile = loaded.ToLookup(mod => mod.File, StringComparer.OrdinalIgnoreCase);
        List<(SettingRule Rule, ConfigEntryBase Setting, string Before)> settings =
        [
            .. from rule in due
            let definition = BepInExSettings.Definition(rule)
            where definition is not null
            from mod in byFile[rule.File]
            where mod.Config.ContainsKey(definition)
            let setting = mod.Config[definition]
            select (rule, setting, setting.GetSerializedValue()),
        ];

        // A loaded mod keeps its settings in memory and would write its old value over one put in its
        // file, so a setting that it has not added yet waits: for LookAgain, or for the next start.
        (IReadOnlyList<SettingRule> done, IReadOnlyList<AppliedChange> changed) =
            new RuleApplier(Path.Combine(gameRoot, NarcoNetConstants.ClientConfigDirectory), log)
                .Apply([.. due.Where(rule => !byFile.Contains(rule.File))], RoundOf);
        List<SettingRule> given = [.. done];

        foreach ((SettingRule rule, ConfigEntryBase setting, _) in settings.Where(one => one.Rule.Rule == SettingRuleKind.Start))
        {
            if (Give(rule, setting))
            {
                given.Add(rule);
            }
        }

        Keep(rules, loaded);

        if (received is not null && given.Any(rule => rule.Rule == SettingRuleKind.Start))
        {
            received.Note(server, given);
            received.Save(_receivedFile, log);
        }

        return
        [
            .. changed.Select(change => change.Rule),
            .. settings.Where(one => one.Setting.GetSerializedValue() != one.Before).Select(one => one.Rule),
        ];
    }

    private bool Give(SettingRule rule, ConfigEntryBase setting)
    {
        try
        {
            setting.SetSerializedValue(setting.AsWritten(rule.Value!));
            if (!setting.ConfigFile.SaveOnConfigSet)
            {
                setting.ConfigFile.Save();
            }

            return true;
        }
        catch (Exception e)
        {
            log($"NarcoNet: the starting value of '{rule.Key}' in '{rule.File}' could not be set: {e.Message}");
            return false;
        }
    }

    private void Keep(SettingRules rules) => Keep(rules, mods());

    private void Keep(SettingRules rules, IReadOnlyList<ModSettings> loaded)
    {
        _rules = rules;
        ILookup<string, SettingRule> locked = rules.Settings
            .Where(rule => rule is { Rule: SettingRuleKind.Locked, Value: not null })
            .ToLookup(rule => rule.File, StringComparer.OrdinalIgnoreCase);

        foreach (ModSettings mod in loaded)
        {
            if (locked.Contains(mod.File) && !_guards.ContainsKey(mod.Config))
            {
                _guards.Add(mod.Config, new SettingGuard(mod, log));
            }

            Mark(mod);
        }

        foreach (SettingGuard guard in _guards.Values)
        {
            guard.Use([.. locked[guard.Mod.File]]);
        }
    }

    private void Mark(ModSettings mod)
    {
        _seen[mod.Config] = mod.Config.Count;

        // The player's own choice of what to sync always stays in reach.
        if (NarcoNetConstants.PluginSettingsFiles.Contains(
            $"{NarcoNetConstants.ClientConfigDirectory}/{mod.File}", StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        bool IsOfMod(string file) => file.Equals(mod.File, StringComparison.OrdinalIgnoreCase);
        _marks.Use(mod, [.. _rules.Settings.Where(rule => IsOfMod(rule.File))],
            _rules.Files.FirstOrDefault(rule => IsOfMod(rule.File))?.Menu ?? MenuChoice.Shown);
    }

    /// <summary>What the owner decided about a setting's value, without what the player sees of it.</summary>
    private readonly record struct Decision(string File, string Section, string Key, string? Value, SettingRuleKind Rule, int Round)
    {
        public static Decision Of(SettingRule rule) =>
            new(rule.File.ToLowerInvariant(), rule.Section, rule.Key, rule.Value, rule.Rule, rule.Round);
    }
}
