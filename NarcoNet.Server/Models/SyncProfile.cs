using System.Text.RegularExpressions;

using NarcoNet.Utilities;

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
    private List<Regex>? _compiledExclusions;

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
    ///     files within it, so a single cache would serve one client the other's file list.
    /// </summary>
    public string CacheKey => Name.Length == 0 ? "(base)" : Name.ToLowerInvariant();
}
