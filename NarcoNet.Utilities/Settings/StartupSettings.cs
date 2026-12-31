namespace NarcoNet.Utilities.Settings;

/// <summary>What happens before the mods load: they find the server's values when they read their settings.</summary>
public static class StartupSettings
{
    /// <summary>
    ///     Writes the values for the player and server the game is started for. Never throws, and does
    ///     nothing if the game is started without the launcher or for a server that was never synced.
    /// </summary>
    /// <param name="gameRoot">The folder with BepInEx and NarcoNet_Data.</param>
    /// <param name="arguments">The command-line arguments the game was launched with.</param>
    /// <param name="log">Receives warnings if stored settings cannot be applied.</param>
    public static void Apply(string gameRoot, IReadOnlyList<string> arguments, Action<string> log)
    {
        try
        {
            if (LaunchArguments.Read(arguments) is not { Address: { } address, Player: { } player })
            {
                return;
            }

            string data = Path.Combine(gameRoot, NarcoNetConstants.DataDirectoryName);
            StoredRules stored = StoredRules.Load(Path.Combine(data, StoredRules.FileName), log, out _);
            if (stored.ServerAt(address) is not { } server || stored.Of(server, player) is not { } rules
                || ServerSettingsTakeover.IsStillAtWork(gameRoot, rules.TakesOver))
            {
                return;
            }

            Apply(gameRoot, server, rules, Path.Combine(data, ReceivedValues.FileName), log);
        }
        catch (Exception e)
        {
            log($"NarcoNet: the server's settings could not be used: {e.Message}");
        }
    }

    private static void Apply(string gameRoot, string server, SettingRules sent, string receivedFile, Action<string> log)
    {
        IReadOnlyList<SettingRule> rules = sent.Settings;
        ReceivedValues? received = ServerSettingsTakeover.LoadNotes(gameRoot, server, sent.TakesOver, log);
        if (received is null)
        {
            rules = [.. rules.Where(rule => rule.Rule != SettingRuleKind.Start)];
        }

        var applier = new RuleApplier(Path.Combine(gameRoot, NarcoNetConstants.ClientConfigDirectory), log);
        (IReadOnlyList<SettingRule> done, _) = applier.Apply(rules, rule => received?.RoundOf(server, rule) ?? 0);

        if (received is not null && done.Any(rule => rule.Rule == SettingRuleKind.Start))
        {
            received.Note(server, done);
            received.Save(receivedFile, log);
        }
    }
}
