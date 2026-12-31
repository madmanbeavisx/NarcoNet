using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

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
                [.. baseSyncPaths], [.. baseExclusions], [])
            { ToDiskPath = toDiskPath };
        }

        if (profiles == null || !profiles.TryGetValue(name, out ProfileOverride? profile))
        {
            // Serve the base configuration rather than failing: an unattended container must keep
            // running. The caller warns, naming the value and the profiles that do exist.
            return new ResolvedProfile(name, ProfileOutcome.UnknownFallback,
                [.. baseSyncPaths], [.. baseExclusions], [])
            { ToDiskPath = toDiskPath };
        }

        var unmatched = new List<string>();

        List<SyncPath> syncPaths = ApplySyncPathOverrides(baseSyncPaths, profile, unmatched);
        List<string> exclusions = ApplyExclusionOverrides(baseExclusions, profile, unmatched);

        return new ResolvedProfile(name, ProfileOutcome.Applied, syncPaths, exclusions, unmatched)
        {
            ToDiskPath = toDiskPath,
        };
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
