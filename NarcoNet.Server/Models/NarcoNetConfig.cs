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
    ///     Named profiles, keyed case-insensitively. Empty when the config defines none, in which
    ///     case every client resolves to the base lists above.
    /// </summary>
    public Dictionary<string, ProfileOverride> Profiles { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Canonical to on-disk path mapping, set when the server directory is aliased. Exclusions
    ///     are config values, so they are converted once rather than per walked file.
    /// </summary>
    public Func<string, string>? ToDiskPath { get; init; }

    private List<Regex>? _compiledExclusions;

    /// <summary>Compiled in on-disk space, since that is what the directory walk produces.</summary>
    public List<Regex> CompiledExclusions =>
        _compiledExclusions ??= Exclusions
            .Select(e => ToDiskPath is null ? e : ToDiskPath(e))
            .Select(Glob.CreateNoEnd)
            .ToList();
}
