using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet.Server.Models;

/// <summary>
///     Configuration for NarcoNet mod synchronization
/// </summary>
public record NarcoNetConfig
{
    public required List<SyncPath> SyncPaths { get; init; }
    public required List<string> Exclusions { get; init; }

    /// <summary>
    ///     Refuse to sync while two files on the server differ only in case, instead of serving one
    ///     and warning about the rest. Only reachable on a case-sensitive server filesystem.
    /// </summary>
    public bool StrictPaths { get; init; }

    /// <summary>Whether mods may be installed over the API, and the ceiling on an archive.</summary>
    public UploadSettings Upload { get; init; } = UploadSettings.Disabled;

    /// <summary>
    ///     Named profiles, keyed case-insensitively. Empty when the config defines none, in which
    ///     case every client resolves to the base lists above.
    /// </summary>
    public Dictionary<string, ProfileOverride> Profiles { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Profile names as written in the file. A player in two groups gets the first.</summary>
    public IReadOnlyList<string> ProfileOrder { get; init; } = [];

    /// <summary>Files every client is given once and then owns.</summary>
    public List<FirstTimeRule> FirstTime { get; init; } = [];

    /// <summary>
    ///     Canonical to on-disk path mapping, set when the server directory is aliased. Exclusions
    ///     are config values, so they are converted once rather than per walked file.
    /// </summary>
    public Func<string, string>? ToDiskPath { get; init; }

    /// <summary>
    ///     The sync paths served to a client too old for the rest of the configuration: NarcoNet's own
    ///     folders, so the client can replace itself and come back current.
    ///
    ///     Empty when this server cannot actually hand the plugin over — it holds no copy, or an
    ///     exclusion covers it. Serving an out-of-date client an empty list would leave it unable to
    ///     sync and unable to fix that, forever, so where self-update is impossible the client is
    ///     served the full configuration instead and the server says so loudly.
    /// </summary>
    public IReadOnlyList<SyncPath> SelfUpdatePaths { get; init; } = [];

    private List<Regex>? _compiledExclusions;

    /// <summary>Compiled in on-disk space, since that is what the directory walk produces.</summary>
    public List<Regex> CompiledExclusions =>
        _compiledExclusions ??= Exclusions
            .Select(e => ToDiskPath is null ? e : ToDiskPath(e))
            .Select(Glob.CreateNoEnd)
            .ToList();
}
