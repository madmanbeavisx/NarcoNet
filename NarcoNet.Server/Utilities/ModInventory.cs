using System.Text.Json;

using NarcoNet.Server.Services;

namespace NarcoNet.Server.Utilities;

/// <summary>Where a mod's files live, which is what decides whether a restart of what is needed.</summary>
internal enum ModKind
{
    /// <summary>Loaded by the game. BepInEx plugins and patchers.</summary>
    Client,

    /// <summary>Loaded by the SPT server.</summary>
    Server,

    /// <summary>Both halves of one mod.</summary>
    Mixed,

    /// <summary>Served, but belonging to no mod anything can name.</summary>
    Unattributed,
}

internal sealed record ModFileEntry(string Path, long Size);

/// <summary>
///     One mod as the server can describe it from what is on disk.
///
///     A mixed mod carries both versions rather than one. The halves are versioned independently and
///     can drift — a client on 1.1.7 against a server half still on 1.1.6 is a real afternoon lost —
///     and only the admin can say whether a difference is a problem or just two numbering schemes.
/// </summary>
internal sealed record InstalledMod(
    string Id,
    string Name,
    string? ClientVersion,
    string? ServerVersion,
    ModKind Kind,
    IReadOnlyList<ModFileEntry> Files)
{
    public long Size => Files.Sum(file => file.Size);

    /// <summary>The one to lead with. The plugin's, which is what players quote at each other.</summary>
    public string? Version => ClientVersion ?? ServerVersion;
}

/// <summary>
///     Turns the flat list of served files into the mods a player would recognise.
///
///     Everything here is inference from directory layout, because that is all there is: nothing on
///     disk states which files belong together. It gets the common shapes right and is honest about
///     the rest — a mod's stray assemblies beside the game's own cannot be attributed to it, and are
///     reported as belonging to nothing rather than guessed at.
/// </summary>
internal static class ModInventory
{
    private const string PluginsRoot = "BepInEx/plugins";
    private const string PatchersRoot = "BepInEx/patchers";

    private static string ServerModsRoot => $"{ConfigService.ServerDirName}/user/mods";

    /// <summary>The catch-all's id, fixed so a client can route to it.</summary>
    internal const string UnattributedId = "(unattributed)";

    public static IReadOnlyList<InstalledMod> Build(
        IEnumerable<ModFileEntry> files,
        Func<string, string> toDisk,
        Func<string, string?>? provenanceFor = null)
    {
        // Keyed by the directory a mod occupies, which is also what a client routes to.
        var groups = new Dictionary<string, List<ModFileEntry>>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<ModFileEntry>();

        foreach (ModFileEntry file in files)
        {
            string? group = GroupOf(file.Path);

            if (group == null)
            {
                loose.Add(file);
                continue;
            }

            if (!groups.TryGetValue(group, out List<ModFileEntry>? members))
            {
                members = [];
                groups[group] = members;
            }

            members.Add(file);
        }

        var mods = new List<InstalledMod>();

        // A client half and a server half sharing a folder name are one mod. Conventional enough to
        // be worth joining, and the only cross-root link that is not a guess.
        foreach ((string clientGroup, List<ModFileEntry> clientFiles) in
                 groups.Where(entry => !IsServerMod(entry.Key)).OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            string folder = LastSegment(clientGroup);
            string serverGroup = $"{ServerModsRoot}/{folder}";

            if (groups.TryGetValue(serverGroup, out List<ModFileEntry>? serverFiles))
            {
                groups.Remove(serverGroup);
                mods.Add(Describe(clientGroup, [.. clientFiles, .. serverFiles], ModKind.Mixed, toDisk));
                continue;
            }

            mods.Add(Describe(clientGroup, clientFiles, ModKind.Client, toDisk));
        }

        foreach ((string group, List<ModFileEntry> members) in
                 groups.Where(entry => IsServerMod(entry.Key)).OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            mods.Add(Describe(group, members, ModKind.Server, toDisk));
        }

        mods = [.. mods.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)];

        // Whatever an upload claimed lands under that archive's name; the rest is honestly nobody's.
        AddProvenanced(mods, loose, provenanceFor);

        if (loose.Count > 0)
        {
            mods.Add(new InstalledMod(
                UnattributedId, "Other synced files", null, null, ModKind.Unattributed,
                [.. loose.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)]));
        }

        return mods;
    }

    /// <summary>
    ///     Rescue files an upload claimed. Only ever consulted for files that group into nothing, so a
    ///     record that has gone stale can misplace a stray file and never override a real mod folder.
    /// </summary>
    private static void AddProvenanced(
        List<InstalledMod> mods, List<ModFileEntry> loose, Func<string, string?>? provenanceFor)
    {
        if (provenanceFor == null || loose.Count == 0)
        {
            return;
        }

        var claimed = new Dictionary<string, List<ModFileEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (ModFileEntry file in loose.ToList())
        {
            string? owner = provenanceFor(file.Path);
            if (string.IsNullOrEmpty(owner))
            {
                continue;
            }

            if (!claimed.TryGetValue(owner, out List<ModFileEntry>? members))
            {
                members = [];
                claimed[owner] = members;
            }

            members.Add(file);
            loose.Remove(file);
        }

        foreach ((string owner, List<ModFileEntry> members) in claimed.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            // Attached to the mod that upload also installed, when there is one, rather than sitting
            // beside it under the same name.
            InstalledMod? existing = mods.FirstOrDefault(mod =>
                mod.Name.Equals(owner, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                mods[mods.IndexOf(existing)] = existing with { Files = [.. existing.Files, .. members] };
                continue;
            }

            mods.Add(new InstalledMod(
                $"upload:{owner}", owner, null, null, ModKind.Unattributed,
                [.. members.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)]));
        }
    }

    /// <summary>
    ///     The directory that owns this file, or nothing when no rule claims it.
    ///
    ///     A loose assembly directly under plugins or patchers is a mod in its own right — plenty ship
    ///     as a single DLL. A loose file that is not an assembly is not.
    /// </summary>
    private static string? GroupOf(string path)
    {
        foreach (string root in new[] { PluginsRoot, PatchersRoot, ServerModsRoot })
        {
            if (!path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string remainder = path[(root.Length + 1)..];
            int slash = remainder.IndexOf('/');

            if (slash > 0)
            {
                return $"{root}/{remainder[..slash]}";
            }

            // Directly inside the root.
            return root == ServerModsRoot || !remainder.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? null
                : path;
        }

        return null;
    }

    private static bool IsServerMod(string group) =>
        group.StartsWith(ServerModsRoot + "/", StringComparison.OrdinalIgnoreCase);

    private static InstalledMod Describe(
        string group, List<ModFileEntry> files, ModKind kind, Func<string, string> toDisk)
    {
        List<ModFileEntry> ordered = [.. files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

        // A client mod carries its name and version in an attribute, a server one states them in its
        // package. A mixed mod is asked both, because it has both and they need not agree.
        (string? clientName, string? clientVersion) = kind == ModKind.Server
            ? (null, null)
            : ReadPlugin(ordered, toDisk);

        (string? serverName, string? serverVersion) = kind == ModKind.Client
            ? (null, null)
            : ReadPackage(ordered, toDisk);

        // The plugin's name leads, then the package's, then the folder it all sits in.
        string name = FirstNamed(clientName, serverName) ?? LastSegment(group);

        return new InstalledMod(group, name, clientVersion, serverVersion, kind, ordered);
    }

    private static (string? Name, string? Version) ReadPlugin(
        List<ModFileEntry> files, Func<string, string> toDisk)
    {
        foreach (ModFileEntry file in files.Where(f => f.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            if (PluginMetadata.Read(toDisk(file.Path)) is { } identity)
            {
                return (identity.Name, identity.Version);
            }
        }

        return (null, null);
    }

    private static (string? Name, string? Version) ReadPackage(
        List<ModFileEntry> files, Func<string, string> toDisk)
    {
        ModFileEntry? package = files.FirstOrDefault(file =>
            Path.GetFileName(file.Path).Equals("package.json", StringComparison.OrdinalIgnoreCase));

        if (package == null)
        {
            return (null, null);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(toDisk(package.Path)));
            JsonElement root = document.RootElement;

            return (
                root.TryGetProperty("name", out JsonElement name) ? name.GetString() : null,
                root.TryGetProperty("version", out JsonElement version) ? version.GetString() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                     or InvalidOperationException)
        {
            // A mod with a malformed package.json is still a mod; it just cannot say what it is.
            return (null, null);
        }
    }

    private static string? FirstNamed(params string?[] candidates) =>
        candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));

    private static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];
}
