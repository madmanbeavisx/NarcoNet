using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace NarcoNet.Server.Utilities;

/// <summary>One file in an archive that this server would not be able to load.</summary>
internal sealed record Incompatible(string Path, string Reason);

/// <summary>
///     Whether the assemblies in an upload would run on this SPT.
///
///     Each half is asked the way the thing that loads it asks, because the two declare
///     compatibility differently and mean different things by it:
///
///     A server mod carries a <c>SptVersion</c> range — "~4.1.0" — and SPT refuses to load one whose
///     range its own version does not satisfy (ModValidator.ValidateSptVersion). That is a hard
///     answer, so it can be checked exactly.
///
///     A client plugin carries only <c>[BepInDependency("com.sptushonka.core", "5.0.0")]</c>, and BepInEx
///     reads that as a floor rather than a target: the dependency must be present at that version or
///     later. Asking for 5.0.0 and running on 5.0.3 is the rule working, not a mismatch. So what is
///     worth reporting is a plugin asking for an SPT *newer* than this one, or for the plugin names
///     SPT used before 5.0, both of which BepInEx would refuse outright.
/// </summary>
internal static class SptCompatibility
{
    /// <summary>
    ///     The SPT plugins a mod can depend on, all stamped with the SPT version by the modules'
    ///     Directory.Build.props. A dependency on anything else is another mod's business.
    /// </summary>
    private static readonly string[] SptPlugins =
    [
        "com.sptushonka.core",
        "com.sptushonka.custom",
        "com.sptushonka.singleplayer",
        "com.sptushonka.debugging",
        "com.SPT.core",
        "com.SPT.custom",
        "com.SPT.singleplayer",
        "com.SPT.debugging",
    ];

    /// <summary>
    ///     What the same plugins were called up to 4.1. SPT 5.0 has nothing under these names, so a
    ///     plugin that requires one was built for the Mono client and cannot load.
    /// </summary>
    private const string RetiredSptPrefix = "com.SPT.";

    /// <summary>The first SPT whose client is IL2CPP and whose plugins carry the new names.</summary>
    private const int FirstRenamedMajor = 5;

    /// <summary>
    ///     What in this set would not load here.
    ///
    ///     <paramref name="assemblies"/> is each candidate's game-root-relative path and its bytes,
    ///     read from the archive rather than from disk: this runs before anything is installed, which
    ///     is the only moment the answer is worth having.
    /// </summary>
    public static IReadOnlyList<Incompatible> Check(
        Version? spt, IEnumerable<(string Path, byte[] Bytes)> assemblies)
    {
        var found = new List<Incompatible>();

        if (spt == null)
        {
            // Nothing to compare against. Reporting everything as suspect would be worse than
            // reporting nothing, since the admin cannot act on either.
            return found;
        }

        foreach ((string path, byte[] bytes) in assemblies)
        {
            string? reason = ServerMod(path) ? ServerRefusal(spt, bytes) : PluginRefusal(spt, bytes);

            if (reason != null)
            {
                found.Add(new Incompatible(path, reason));
            }
        }

        return found;
    }

    /// <summary>A server mod's declared range, which SPT enforces.</summary>
    private static string? ServerRefusal(Version spt, byte[] bytes)
    {
        DeclaredMod? declared = ModMetadataReader.Read(bytes);

        if (declared?.SptVersion == null)
        {
            return null;
        }

        try
        {
            if (new Range(declared.SptVersion).IsSatisfied(spt))
            {
                return null;
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            // A range this cannot parse is one it cannot judge.
            return null;
        }

        return $"targets SPT {declared.SptVersion}, and this server is {spt}. SPT will not load it.";
    }

    /// <summary>A plugin asking for an SPT newer than this one, which BepInEx refuses.</summary>
    private static string? PluginRefusal(Version spt, byte[] bytes)
    {
        foreach (PluginDependency dependency in PluginMetadata.ReadDependencies(bytes))
        {
            if (spt.Major >= FirstRenamedMajor && dependency.Hard
                && dependency.Guid.StartsWith(RetiredSptPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return $"needs {dependency.Guid}, which SPT 4.x had and SPT {spt} does not. It was built for an "
                       + "older SPT, and BepInEx will not load it.";
            }

            if (dependency.Minimum == null || !SptPlugins.Contains(dependency.Guid, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!Version.TryParse(dependency.Minimum, out Version? minimum) || minimum == null)
            {
                continue;
            }

            // Only ever too new. A floor below this version is the floor doing its job.
            if (spt < minimum)
            {
                return $"needs {dependency.Guid} {dependency.Minimum} or later, and this server is {spt}. "
                       + "BepInEx will not load it.";
            }
        }

        return null;
    }

    private static bool ServerMod(string path) =>
        path.StartsWith("SPT_Runtime/user/mods/", StringComparison.OrdinalIgnoreCase);
}
