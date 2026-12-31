using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Server.Services;

/// <summary>
///     Resolves a client's requested profile name into the effective sync paths and exclusions.
///
///     Pure and static: resolution decides what every client is allowed to see and download, so it
///     must be exhaustively testable without a server, a config file or a request. Logging, caching
///     and HTTP live in the callers.
/// </summary>
public static class ProfileResolver
{
    /// <summary>
    ///     Reserved: the base configuration is not a profile. Defining a profile with this name is a
    ///     config error, since it would silently compete with the base lists.
    /// </summary>
    public const string ReservedBaseName = "default";

    /// <summary>The profile a Fika headless client asks for by itself.</summary>
    public const string HeadlessName = "headless";

    public static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    ///     Apply the named profile to the base configuration.
    /// </summary>
    /// <param name="requestedName">
    ///     Profile requested by the client. Null, empty or whitespace means "no profile", which is
    ///     how every pre-profile client behaves and must stay indistinguishable from the old behaviour.
    /// </param>
    /// <param name="baseSyncPaths">Sync paths from the config, shared by every client.</param>
    /// <param name="baseExclusions">Exclusion patterns from the config, shared by every client.</param>
    /// <param name="profiles">
    ///     Profiles defined in the config, keyed case-insensitively. Null when none are defined.
    /// </param>
    /// <param name="toDiskPath">
    ///     Canonical to on-disk path mapping, passed through to the resolved profile so exclusions
    ///     compile in the space the directory walk produces. Null means identity, which is every
    ///     install whose server directory is already named canonically.
    /// </param>
    public static ResolvedProfile Resolve(
        string? requestedName,
        IReadOnlyList<SyncPath> baseSyncPaths,
        IReadOnlyList<string> baseExclusions,
        IReadOnlyDictionary<string, ProfileOverride>? profiles,
        Func<string, string>? toDiskPath = null)
    {
        string name = (requestedName ?? string.Empty).Trim();

        if (name.Length == 0)
        {
            return new ResolvedProfile(string.Empty, ProfileOutcome.Base,
                [.. baseSyncPaths], KeepOwnFoldersTogether(baseExclusions), [])
            { ToDiskPath = toDiskPath };
        }

        if (profiles == null || !profiles.TryGetValue(name, out ProfileOverride? profile))
        {
            // Serve the base configuration rather than failing: an unattended container must keep
            // running. The caller warns, naming the value and the profiles that do exist.
            return new ResolvedProfile(name, ProfileOutcome.UnknownFallback,
                [.. baseSyncPaths], KeepOwnFoldersTogether(baseExclusions), [])
            { ToDiskPath = toDiskPath };
        }

        var unmatched = new List<string>();

        List<SyncPath> syncPaths = ApplySyncPathOverrides(baseSyncPaths, profile, unmatched);
        List<string> exclusions = ApplyExclusionOverrides(baseExclusions, profile, unmatched);

        return new ResolvedProfile(name, ProfileOutcome.Applied, syncPaths, KeepOwnFoldersTogether(exclusions), unmatched)
        {
            ToDiskPath = toDiskPath,
        };
    }

    /// <summary>
    ///     Work out what one client is served, from who they are and what they ask for.
    ///
    ///     A headless asks for its profile itself, and must get it: with a player's mods it cannot
    ///     host. After that the player's group decides, then a requested profile that is not a group.
    ///     Asking for a group by name is refused like an unknown name.
    /// </summary>
    public static ResolvedProfile Resolve(string? requestedName, PlayerIdentity player, NarcoNetConfig config)
    {
        string requested = (requestedName ?? string.Empty).Trim();

        bool headless = NameComparer.Equals(requested, HeadlessName) && config.Profiles.ContainsKey(requested);
        string name = headless ? requested : player.Group ?? requested;

        // Without the groups nobody can be handed one by naming it.
        IReadOnlyDictionary<string, ProfileOverride> offered = config.Profiles
            .Where(entry => !entry.Value.IsGroup || (!headless && NameComparer.Equals(entry.Key, player.Group)))
            .ToDictionary(entry => entry.Key, entry => entry.Value, NameComparer);

        ResolvedProfile resolved = Resolve(name, config.SyncPaths, config.Exclusions, offered, config.ToDiskPath);
        ProfileOverride profile = resolved.Outcome == ProfileOutcome.Applied ? offered[name] : new ProfileOverride();

        var unmatched = new List<string>(resolved.UnmatchedRemovals);

        resolved = resolved with
        {
            PlayerKnown = player.Known,
            GroupOnly = profile.Only,
            Withheld = [.. config.Profiles.Values.Where(other => other != profile).SelectMany(other => other.Only)],
            FirstTime = ApplyFirstTimeOverrides(config.FirstTime, profile, unmatched),
            UnmatchedRemovals = unmatched,
        };

        // A file the config names as a sync path is served whatever the exclusions say, and the path
        // itself names the mod, so a withheld one goes. One that leads to a file of this group stays.
        return resolved with
        {
            SyncPaths =
            [
                .. resolved.SyncPaths.Where(syncPath => !resolved.IsWithheld(NormalizePath(syncPath.Path))
                    || resolved.GroupOnly.Exists(own => own.StartsWith(
                        NormalizePath(syncPath.Path) + "/", StringComparison.OrdinalIgnoreCase))),
            ],
        };
    }

    /// <summary>
    ///     Add the player's rules for settings. A file with a value from the server is no longer
    ///     compared as a whole: that would take back the player's other settings. It goes on the
    ///     exclusion list, since a client removes what the server does not list.
    /// </summary>
    /// <param name="profile">The resolved profile to enrich with settings rules.</param>
    /// <param name="settings">Null when settings.yaml could never be read.</param>
    public static ResolvedProfile WithSettings(ResolvedProfile profile, SettingsConfig? settings)
    {
        // Without knowing which files have rules, none can be compared.
        SettingRules? rules = settings?.For(profile.Outcome == ProfileOutcome.Applied ? profile.Name : null);
        List<string> files = rules is null ? [NarcoNetConstants.ClientConfigDirectory] : [.. FilesWithValues(rules)];

        profile = profile with { Settings = rules, SettingsVersion = settings is null ? "?" : settings.Version };

        return files.Count == 0
            ? profile
            : profile with
            {
                Exclusions = [.. profile.Exclusions, .. files.Where(file => !profile.Exclusions.Exists(e => SameExclusion(e, file)))],
                SyncPaths = [.. profile.SyncPaths.Where(syncPath => !files.Exists(
                    file => (NormalizePath(syncPath.Path) + "/").StartsWith(file + "/", StringComparison.OrdinalIgnoreCase)))],
            };
    }

    /// <summary>The settings files that get a value from the server, by the path clients know them under.</summary>
    public static IEnumerable<string> FilesWithValues(SettingRules rules) => rules.Settings
        .Where(rule => rule.Rule != SettingRuleKind.Own)
        .Select(rule => $"{NarcoNetConstants.ClientConfigDirectory}/{rule.File}")
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static List<FirstTimeRule> ApplyFirstTimeOverrides(
        IReadOnlyList<FirstTimeRule> baseRules, ProfileOverride profile, List<string> unmatched)
    {
        var result = new List<FirstTimeRule>(baseRules);

        foreach (string removal in profile.FirstTimeToRemove)
        {
            if (result.RemoveAll(rule => SameExclusion(rule.Path, removal)) == 0)
            {
                unmatched.Add($"firstTime.remove: '{removal}'");
            }
        }

        foreach (FirstTimeRule addition in profile.FirstTimeToAdd)
        {
            result.RemoveAll(rule => SameExclusion(rule.Path, addition.Path));
            result.Add(addition);
        }

        return result;
    }

    /// <summary>
    ///     The plugin and its patcher belong together, and the plugin's folder decides for both. A
    ///     config from before the patcher only names that one.
    /// </summary>
    private static List<string> KeepOwnFoldersTogether(IReadOnlyList<string> exclusions)
    {
        List<string> result = [.. exclusions];
        if (ResolvedProfile.MatchesAny(result, NarcoNetConstants.PluginFile)
            && !ResolvedProfile.MatchesAny(result, NarcoNetConstants.PatcherFile))
        {
            result.Add(NarcoNetConstants.PatcherPath);
        }

        return result;
    }

    private static List<SyncPath> ApplySyncPathOverrides(
        IReadOnlyList<SyncPath> basePaths, ProfileOverride profile, List<string> unmatched)
    {
        var result = new List<SyncPath>(basePaths);

        foreach (string removal in profile.SyncPathsToRemove)
        {
            int removed = result.RemoveAll(sp => SamePath(sp.Path, removal));
            if (removed == 0)
            {
                unmatched.Add($"syncPaths.remove: '{removal}'");
            }
        }

        foreach (SyncPath addition in profile.SyncPathsToAdd)
        {
            // An addition whose path already exists replaces it *in place*. That is what makes
            // per-profile attribute overrides work without separate syntax, and keeping the
            // position stable means the served order does not shuffle between profiles.
            int existing = result.FindIndex(sp => SamePath(sp.Path, addition.Path));
            if (existing >= 0)
            {
                result[existing] = addition;
            }
            else
            {
                result.Add(addition);
            }
        }

        return result;
    }

    private static List<string> ApplyExclusionOverrides(
        IReadOnlyList<string> baseExclusions, ProfileOverride profile, List<string> unmatched)
    {
        var result = new List<string>(baseExclusions);

        foreach (string removal in profile.ExclusionsToRemove)
        {
            int removed = result.RemoveAll(e => SameExclusion(e, removal));
            if (removed == 0)
            {
                unmatched.Add($"exclusions.remove: '{removal}'");
            }
        }

        foreach (string addition in profile.ExclusionsToAdd)
        {
            // Exclusions are glob patterns, so only an exact duplicate is redundant; anything else
            // may legitimately overlap.
            if (!result.Any(e => SameExclusion(e, addition)))
            {
                result.Add(addition);
            }
        }

        return result;
    }

    /// <summary>
    ///     Sync paths are compared the way they are written: separator- and case-insensitively, with
    ///     a trailing slash ignored, so 'BepInEx\patchers/' removes 'BepInEx/patchers'.
    /// </summary>
    private static bool SamePath(string left, string right) =>
        NormalizePath(left).Equals(NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Exclusions are patterns rather than paths: normalise separators but keep everything else
    ///     intact, since '*' and trailing slashes are meaningful in a glob.
    /// </summary>
    private static bool SameExclusion(string left, string right) =>
        PathHelper.ToUnixPath(left).Trim()
            .Equals(PathHelper.ToUnixPath(right).Trim(), StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string path) =>
        PathHelper.ToUnixPath(path).Trim().TrimEnd('/');
}
