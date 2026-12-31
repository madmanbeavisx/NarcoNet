using System.Collections.Concurrent;
using System.Text.RegularExpressions;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Server.Models;

/// <summary>
///     A named profile's differences from the base configuration. Profiles inherit the base sync
///     paths and exclusions and state only what changes, so adding an exclusion for everyone does
///     not have to be repeated in every profile.
/// </summary>
public sealed record ProfileOverride
{
    /// <summary>
    ///     Sync paths to append. An entry whose path already exists in the base list replaces that
    ///     entry in place, which is how a profile overrides attributes (e.g. silent for a headless).
    /// </summary>
    public List<SyncPath> SyncPathsToAdd { get; init; } = [];

    /// <summary>Paths to drop from the inherited sync paths, matched by path string.</summary>
    public List<string> SyncPathsToRemove { get; init; } = [];

    public List<string> ExclusionsToAdd { get; init; } = [];

    public List<string> ExclusionsToRemove { get; init; } = [];

    /// <summary>Everyone in Fika's own admin list is in this group.</summary>
    public bool FikaAdmins { get; init; }

    /// <summary>SPT profile IDs of the players in this group.</summary>
    public List<string> Members { get; init; } = [];

    /// <summary>
    ///     Files for this group alone. Unlike an exclusion, nobody else is told they exist or can
    ///     download them.
    /// </summary>
    public List<string> Only { get; init; } = [];

    /// <summary>First-time rules for this profile. One whose path the base has replaces it.</summary>
    public List<FirstTimeRule> FirstTimeToAdd { get; init; } = [];

    public List<string> FirstTimeToRemove { get; init; } = [];

    /// <summary>
    ///     The server decides who has this profile, so a client cannot ask for it by name.
    /// </summary>
    public bool IsGroup => FikaAdmins || Members.Count > 0;

    public bool IsEmpty =>
        SyncPathsToAdd.Count == 0 && SyncPathsToRemove.Count == 0 &&
        ExclusionsToAdd.Count == 0 && ExclusionsToRemove.Count == 0 &&
        FirstTimeToAdd.Count == 0 && FirstTimeToRemove.Count == 0 &&
        Only.Count == 0 && !IsGroup;
}

/// <summary>
///     How a client's requested profile name was resolved. Callers log on this, so an admin can
///     tell "the headless profile was applied" from "the headless profile was silently missed".
/// </summary>
public enum ProfileOutcome
{
    /// <summary>No profile was requested; the client gets the base configuration.</summary>
    Base,

    /// <summary>The requested profile exists and its overrides were applied.</summary>
    Applied,

    /// <summary>A profile was requested but is not defined; the base configuration was served.</summary>
    UnknownFallback
}

/// <summary>
///     The effective configuration for one client, after applying a profile to the base lists.
/// </summary>
/// <param name="Name">
///     The profile that was asked for, or empty when none was. Preserved verbatim even when
///     unknown, so the warning can quote what the client actually sent.
/// </param>
/// <param name="Outcome">How the name was resolved; callers log on this.</param>
/// <param name="SyncPaths">Effective sync paths for this client.</param>
/// <param name="Exclusions">Effective exclusion patterns for this client.</param>
/// <param name="UnmatchedRemovals">
///     Entries a profile asked to remove that matched nothing. Almost always a typo, and the only
///     way an admin finds out that a removal silently did nothing.
/// </param>
public sealed record ResolvedProfile(
    string Name,
    ProfileOutcome Outcome,
    List<SyncPath> SyncPaths,
    List<string> Exclusions,
    List<string> UnmatchedRemovals)
{
    /// <summary>
    ///     Patterns compiled so far. A profile is resolved per request, and the config names only a
    ///     handful of these.
    /// </summary>
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    private List<Regex>? _compiledExclusions;

    /// <summary>
    ///     Whether the server could say who is asking. False means "no group" may only be because
    ///     the client did not say, so nothing a group gave may be taken away.
    /// </summary>
    public bool PlayerKnown { get; init; }

    /// <summary>What belongs to other groups. Never sent to a client: the names alone give it away.</summary>
    public List<string> Withheld { get; init; } = [];

    /// <summary>What belongs to this client's own group.</summary>
    public List<string> GroupOnly { get; init; } = [];

    /// <summary>Files this client is given once and then owns.</summary>
    public List<FirstTimeRule> FirstTime { get; init; } = [];

    /// <summary>
    ///     Set for a client from before first-time files. It would take them for ordinary ones and
    ///     replace the player's copy, so it is told there is nothing to compare.
    /// </summary>
    public bool HoldsBackFirstTimeFiles { get; init; }

    /// <summary>The rules for this player's settings, or null when settings.yaml could never be read.</summary>
    public SettingRules? Settings { get; init; } = SettingRules.Empty;

    /// <summary>Which content of settings.yaml <see cref="Settings"/> comes from.</summary>
    public string SettingsVersion { get; init; } = string.Empty;

    /// <summary>Whether a file, by the path clients know it under, is for another group only.</summary>
    public bool IsWithheld(string canonicalPath) =>
        MatchesAny(Withheld, canonicalPath) && !MatchesAny(GroupOnly, canonicalPath);

    /// <summary>Add what this client has to know about a file besides its contents.</summary>
    public ModFile Mark(string canonicalPath, ModFile file) =>
        file.Directory
            ? file
            : file with { Group = MatchesAny(GroupOnly, canonicalPath), Once = RoundOf(canonicalPath) };

    /// <summary>
    ///     The round of a first-time file, or zero. NarcoNet itself never is one: it would stop
    ///     updating, and a client that is too old is not served anything else.
    /// </summary>
    private int RoundOf(string path) =>
        path.StartsWith(OwnPluginFolder, StringComparison.OrdinalIgnoreCase)
            ? 0
            : FirstTime.Where(rule => MatchesAny([rule.Path], path)).Select(rule => rule.Round).DefaultIfEmpty().Max();

    private const string OwnPluginFolder = "BepInEx/plugins/" + NarcoNetConstants.PluginDirectoryName + "/";

    private static bool MatchesAny(List<string> patterns, string path) =>
        patterns.Exists(pattern => Patterns.GetOrAdd(pattern, Glob.CreateNoEnd).IsMatch(path));

    /// <summary>
    ///     Canonical to on-disk path mapping, set when the server directory is aliased. Exclusions
    ///     are config values, so they are converted once here rather than per walked file.
    ///     <see cref="Exclusions"/> itself stays canonical — it is what clients receive.
    /// </summary>
    public Func<string, string>? ToDiskPath { get; init; }

    /// <summary>
    ///     Exclusion patterns compiled once per resolved profile. Profiles differ in their
    ///     exclusions, so these cannot be shared with the base config the way they used to be.
    ///     Compiled in on-disk space, since that is what the directory walk produces.
    /// </summary>
    public List<Regex> CompiledExclusions =>
        _compiledExclusions ??= Exclusions
            .Select(e => ToDiskPath is null ? e : ToDiskPath(e))
            .Select(Glob.CreateNoEnd)
            .ToList();

    /// <summary>
    ///     Key under which this profile's hashes are cached. The base configuration and every named
    ///     profile get their own entry — two profiles may share a sync path yet exclude different
    ///     files within it, so a single cache would serve one client the other's file list. A name that
    ///     was refused shares the base entry, or asking for a group would return its cached listing.
    ///
    ///     Rules for settings take files out of the listing, so a change to them needs a new one.
    /// </summary>
    public string CacheKey => (Outcome == ProfileOutcome.Applied ? Name.ToLowerInvariant() : "(base)") + SettingsVersion;
}
