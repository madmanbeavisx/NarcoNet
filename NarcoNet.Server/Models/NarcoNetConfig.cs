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

    private List<Regex>? _compiledExclusions;
    public List<Regex> CompiledExclusions =>
        _compiledExclusions ??= Exclusions.Select(Glob.CreateNoEnd).ToList();
}
