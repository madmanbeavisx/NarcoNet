namespace NarcoNet.Server.Utilities;

/// <summary>One plugin a client would receive, and the file it comes from.</summary>
internal sealed record ServedPlugin(string Guid, string Version, string Path);

/// <summary>
///     Which BepInEx plugins a machine populated only from this server would end up with.
///
///     Read from the listing clients sync against, so a file the server holds but does not serve is
///     absent here — which is the answer for a fresh install, whatever the server's own disk looks
///     like. SPT's own plugins are the standing example: <c>BepInEx/plugins/spt</c> is excluded from
///     sync, and clients have it from their SPT install rather than from us.
///
///     Provenance does not come into it. BepInEx reads the file, so a plugin the admin dropped in by
///     hand counts exactly as much as one NarcoNet installed.
/// </summary>
internal static class ServedPlugins
{
    /// <summary>Where BepInEx looks. An attributed assembly anywhere else is never loaded as one.</summary>
    private const string PluginsRoot = "BepInEx/plugins/";

    public static IReadOnlyList<ServedPlugin> In(
        IEnumerable<ModFileEntry> files, Func<string, string> toDisk)
    {
        var found = new List<ServedPlugin>();

        foreach (ModFileEntry file in files)
        {
            if (!IsPluginCandidate(file.Path))
            {
                continue;
            }

            if (PluginMetadata.Read(toDisk(file.Path)) is { } identity)
            {
                found.Add(new ServedPlugin(identity.Guid, identity.Version, file.Path));
            }
        }

        return found;
    }

    private static bool IsPluginCandidate(string path) =>
        path.StartsWith(PluginsRoot, StringComparison.OrdinalIgnoreCase)
        && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
}
