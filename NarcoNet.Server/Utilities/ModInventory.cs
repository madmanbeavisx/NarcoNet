using System.Text.Json;

using NarcoNet.Server.Services;

namespace NarcoNet.Server.Utilities;

/// <summary>Where a mod's files live, which is what decides what needs restarting.</summary>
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

/// <summary>How much of what is claimed here is known rather than worked out.</summary>
internal enum Attribution
{
    /// <summary>NarcoNet installed all of it and wrote down what it was.</summary>
    Recorded,

    /// <summary>Deduced from where the files sit and what the assemblies declare.</summary>
    Inferred,

    /// <summary>Some of each: installed here, then added to by hand.</summary>
    Partial,
}

internal sealed record ModFileEntry(string Path, long Size);

/// <summary>
///     A version and the file it came out of.
///
///     The two travel together because a bare number cannot be checked. "Client" and "server" name a
///     side, not a location, and an admin looking at two numbers that disagree needs to know which
///     file to go and look at.
/// </summary>
internal sealed record VersionSource(string Version, string Path);

/// <summary>
///     One mod as the server can describe it.
///
///     A mixed mod carries both versions rather than one. The halves are versioned independently and
///     can drift — a client on 1.1.7 against a server half still on 1.1.6 is a real afternoon lost —
///     and only the admin can say whether a difference is a problem or two numbering schemes.
/// </summary>
internal sealed record InstalledMod(
    string Id,
    string Name,
    VersionSource? Client,
    VersionSource? Server,
    ModKind Kind,
    Attribution Attribution,
    IReadOnlyList<ModFileEntry> Files)
{
    public long Size => Files.Sum(file => file.Size);

    public string? ClientVersion => Client?.Version;

    public string? ServerVersion => Server?.Version;

    /// <summary>The one to lead with. The plugin's, which is what players quote at each other.</summary>
    public string? Version => ClientVersion ?? ServerVersion;
}

/// <summary>
///     Works out which mod each served file belongs to.
///
///     Three sources, in descending order of how much they actually know:
///
///     <list type="number">
///       <item>What an upload recorded. NarcoNet installed it, so this is not a guess.</item>
///       <item>
///         The <c>[BepInPlugin]</c> an assembly declares. BepInEx loads attributes, not folders, so
///         two attributed DLLs in one folder are two plugins however they are arranged on disk.
///       </item>
///       <item>The folder a file sits in, which is right often and misleading sometimes.</item>
///     </list>
///
///     What is left over belongs to nothing, and is said to. Every mod reports which of these it came
///     from, because a list that mixes knowledge and inference without saying which is which invites
///     an admin to trust the wrong half.
/// </summary>
internal static class ModInventory
{
    private const string PluginsRoot = "BepInEx/plugins";
    private const string PatchersRoot = "BepInEx/patchers";

    private static string ServerModsRoot => $"{ConfigService.ServerDirName}/user/mods";

    /// <summary>The catch-all's id, fixed so a client can route to it.</summary>
    internal const string UnattributedId = "(unattributed)";

    /// <summary>One file, and who it turned out to belong to.</summary>
    private sealed record Attributed(ModFileEntry File, string Owner, string? JoinKey, bool Recorded);

    public static IReadOnlyList<InstalledMod> Build(
        IEnumerable<ModFileEntry> files,
        Func<string, string> toDisk,
        Func<string, string?>? provenanceFor = null)
    {
        var attributed = new List<Attributed>();
        var unclaimed = new List<ModFileEntry>();
        var toInfer = new List<ModFileEntry>();

        // 1. Anything an upload wrote down. Believed without qualification.
        foreach (ModFileEntry file in files)
        {
            string? recorded = provenanceFor?.Invoke(file.Path);

            if (string.IsNullOrEmpty(recorded))
            {
                toInfer.Add(file);
            }
            else
            {
                attributed.Add(new Attributed(file, recorded, JoinKey: null, Recorded: true));
            }
        }

        // A file nobody recorded, sitting in a folder an upload did fill, most likely belongs to
        // whatever filled it — a config written on first run, or something copied in beside it.
        Dictionary<string, string> recordedFolders = DominantOwnerPerFolder(attributed);

        // 2. and 3. Everything else, from what the assemblies say and where the files sit.
        Infer(toInfer, toDisk, recordedFolders, attributed, unclaimed);

        List<InstalledMod> mods = Assemble(attributed, toDisk);

        if (unclaimed.Count > 0)
        {
            mods.Add(new InstalledMod(
                UnattributedId, "Other synced files", null, null, ModKind.Unattributed, Attribution.Inferred,
                [.. unclaimed.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)]));
        }

        return mods;
    }

    /// <summary>
    ///     Who owns most of each folder, according to the record. Ties are not worth resolving: the
    ///     answer is only ever a fallback for files nothing else can place.
    /// </summary>
    private static Dictionary<string, string> DominantOwnerPerFolder(List<Attributed> attributed) =>
        attributed
            .Where(entry => entry.Recorded && FolderOf(entry.File.Path) != null)
            .GroupBy(entry => FolderOf(entry.File.Path)!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                folder => folder.Key,
                folder => folder
                    .GroupBy(entry => entry.Owner, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(owner => owner.Count())
                    .First().Key,
                StringComparer.OrdinalIgnoreCase);

    private static void Infer(
        List<ModFileEntry> files,
        Func<string, string> toDisk,
        Dictionary<string, string> recordedFolders,
        List<Attributed> attributed,
        List<ModFileEntry> unclaimed)
    {
        var byFolder = new Dictionary<string, List<ModFileEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (ModFileEntry file in files)
        {
            string? folder = FolderOf(file.Path);

            if (folder == null)
            {
                unclaimed.Add(file);
                continue;
            }

            if (!byFolder.TryGetValue(folder, out List<ModFileEntry>? members))
            {
                members = [];
                byFolder[folder] = members;
            }

            members.Add(file);
        }

        foreach ((string folder, List<ModFileEntry> members) in byFolder)
        {
            string joinKey = LastSegment(folder);

            recordedFolders.TryGetValue(folder, out string? recorded);

            if (IsServerMod(folder))
            {
                string package = recorded ?? ReadServerMod(members, toDisk).Name ?? joinKey;
                attributed.AddRange(members.Select(file => new Attributed(file, package, joinKey, Recorded: false)));

                continue;
            }

            InferClientFolder(joinKey, members, toDisk, recorded, attributed);
        }
    }

    /// <summary>
    ///     A plugin folder, which BepInEx sees as however many attributed assemblies it holds.
    ///
    ///     One is the ordinary case and takes the whole folder. Several means an addon built on top of
    ///     its host — each assembly is its own mod, and the files around them go to the one the folder
    ///     is named after, which is the best that can be said without a record of who put them there.
    /// </summary>
    private static void InferClientFolder(
        string joinKey,
        List<ModFileEntry> members,
        Func<string, string> toDisk,
        string? recordedOwner,
        List<Attributed> attributed)
    {
        var plugins = new Dictionary<string, PluginIdentity>(StringComparer.OrdinalIgnoreCase);

        foreach (ModFileEntry file in members.Where(IsAssembly))
        {
            if (PluginMetadata.Read(toDisk(file.Path)) is { } identity)
            {
                plugins[file.Path] = identity;
            }
        }

        // An assembly that declares itself is that plugin whatever else is going on around it, so
        // only the files with nothing to say fall back — to whoever the record says filled this
        // folder, then to the single plugin in it, then to the folder's own name.
        string fallback = recordedOwner
                          ?? (plugins.Count == 1 ? plugins.Values.First().Name : PrimaryOf(plugins, joinKey))
                          ?? joinKey;

        foreach (ModFileEntry file in members)
        {
            string owner = plugins.TryGetValue(file.Path, out PluginIdentity? own) ? own.Name : fallback;

            attributed.Add(new Attributed(file, owner, joinKey, Recorded: false));
        }
    }

    /// <summary>The plugin the folder is named after, when one of them is.</summary>
    private static string? PrimaryOf(Dictionary<string, PluginIdentity> plugins, string folderName) =>
        plugins.FirstOrDefault(entry =>
                Path.GetFileNameWithoutExtension(entry.Key).Equals(folderName, StringComparison.OrdinalIgnoreCase)
                || entry.Value.Guid.Equals(folderName, StringComparison.OrdinalIgnoreCase))
            .Value?.Name;

    /// <summary>
    ///     Turn the per-file answers into mods, joining a client half to a server half that shares a
    ///     folder name — the one cross-root link that is convention rather than guesswork.
    /// </summary>
    private static List<InstalledMod> Assemble(List<Attributed> attributed, Func<string, string> toDisk)
    {
        List<List<Attributed>> groups =
        [
            .. attributed
                .GroupBy(entry => entry.Owner, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.ToList()),
        ];

        groups = Join(groups);

        return
        [
            .. groups
                .Select(group => Describe(group, toDisk))
                .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static List<List<Attributed>> Join(List<List<Attributed>> groups)
    {
        var joined = new List<List<Attributed>>();
        var taken = new HashSet<int>();

        for (var i = 0; i < groups.Count; i++)
        {
            if (!taken.Add(i))
            {
                continue;
            }

            List<Attributed> group = groups[i];
            string? key = group.Select(entry => entry.JoinKey).FirstOrDefault(k => k != null);

            if (key != null && group.Any(entry => !IsServerMod(entry.File.Path)))
            {
                for (int j = i + 1; j < groups.Count; j++)
                {
                    bool matches = groups[j].Any(entry =>
                        entry.JoinKey != null
                        && entry.JoinKey.Equals(key, StringComparison.OrdinalIgnoreCase)
                        && IsServerMod(entry.File.Path));

                    if (matches && taken.Add(j))
                    {
                        group = [.. group, .. groups[j]];
                    }
                }
            }

            joined.Add(group);
        }

        return joined;
    }

    private static InstalledMod Describe(List<Attributed> group, Func<string, string> toDisk)
    {
        List<ModFileEntry> files =
            [.. group.Select(entry => entry.File).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

        bool client = files.Any(file => !IsServerMod(file.Path));
        bool server = files.Any(file => IsServerMod(file.Path));

        ModKind kind = client && server ? ModKind.Mixed : server ? ModKind.Server : ModKind.Client;

        string owner = OwnerOf(group);

        VersionSource? clientVersion = client ? ReadPlugin(files, toDisk, owner) : null;
        VersionSource? serverVersion = server ? ReadServerMod(files, toDisk).Source : null;

        bool anyRecorded = group.Any(entry => entry.Recorded);
        bool allRecorded = group.All(entry => entry.Recorded);

        Attribution attribution = allRecorded
            ? Attribution.Recorded
            : anyRecorded
                ? Attribution.Partial
                : Attribution.Inferred;

        // The directory the mod occupies, which is unique and is what a client routes to.
        string id = FolderOf(files[0].Path) ?? files[0].Path;

        return new InstalledMod(id, owner, clientVersion, serverVersion, kind, attribution, files);
    }

    /// <summary>
    ///     The name a group goes by.
    ///
    ///     Groups start out one per owner, so every entry agrees and the first will do. The exception
    ///     is a joined group, where a client half has absorbed a server half that calls itself
    ///     something else — "Fika" and "fika-server". The client's name wins, being the one players
    ///     quote, and it is first because only a group holding a client file ever absorbs another.
    /// </summary>
    private static string OwnerOf(List<Attributed> group) => group[0].Owner;

    /// <summary>
    ///     The version of the assembly that is actually this mod, when one of them says so. Matched on
    ///     the name the group carries, so an addon sharing a folder reports its own and not its host's.
    /// </summary>
    private static VersionSource? ReadPlugin(List<ModFileEntry> files, Func<string, string> toDisk, string owner)
    {
        VersionSource? any = null;

        foreach (ModFileEntry file in files.Where(IsAssembly))
        {
            if (PluginMetadata.Read(toDisk(file.Path)) is not { } identity)
            {
                continue;
            }

            if (identity.Name.Equals(owner, StringComparison.OrdinalIgnoreCase))
            {
                return new VersionSource(identity.Version, file.Path);
            }

            any ??= new VersionSource(identity.Version, file.Path);
        }

        return any;
    }

    /// <summary>
    ///     What a server mod says about itself.
    ///
    ///     Its assembly, because SPT server mods have been .NET assemblies since 4.0 — a package.json
    ///     is a 3.x thing and there is not one to read. Only the assemblies under the server root are
    ///     asked, so a mixed mod's client half does not answer for its server half; the two are
    ///     versioned separately and the whole point of reporting both is that they can disagree.
    ///
    ///     Which assembly is the mod matters as much as what it says: a folder holds the libraries the
    ///     mod vendors as well, and the first one found is as likely to be YamlDotNet as the mod. Only
    ///     an assembly that identifies itself as the mod answers, and if none does the mod goes
    ///     unversioned rather than borrowing a dependency's version.
    /// </summary>
    private static (string? Name, VersionSource? Source) ReadServerMod(
        List<ModFileEntry> files, Func<string, string> toDisk)
    {
        List<ModFileEntry> assemblies = [.. files.Where(entry => IsAssembly(entry) && IsServerMod(entry.Path))];

        ModFileEntry? mod = assemblies.FirstOrDefault(file => PluginMetadata.DeclaresModMetadata(toDisk(file.Path)))
                            // A mod whose metadata type is somewhere this cannot see it, so fall back to
                            // the convention every one of them follows anyway.
                            ?? assemblies.FirstOrDefault(file => NamesItsFolder(file.Path));

        if (mod != null && PluginMetadata.ReadAssembly(toDisk(mod.Path)) is { } identity)
        {
            return (identity.Name, new VersionSource(identity.Version, mod.Path));
        }

        // A 3.x mod on a server that still carries one.
        return ReadLegacyPackage(files, toDisk);
    }

    /// <summary>Whether a file is the one its folder is named after, give or take separators.</summary>
    private static bool NamesItsFolder(string path)
    {
        string? folder = Path.GetDirectoryName(path);

        return folder != null
               && Simplify(Path.GetFileNameWithoutExtension(path)) == Simplify(LastSegment(folder.Replace('\\', '/')));
    }

    /// <summary>"NarcoNet.Server" and "NarcoNet-Server" are one name written two ways.</summary>
    private static string Simplify(string name) =>
        name.Replace(".", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();

    /// <summary>The name and version a server mod used to state, before 4.0 made them assemblies.</summary>
    private static (string? Name, VersionSource? Source) ReadLegacyPackage(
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

            string? version = root.TryGetProperty("version", out JsonElement stated) ? stated.GetString() : null;

            return (
                root.TryGetProperty("name", out JsonElement name) ? name.GetString() : null,
                version == null ? null : new VersionSource(version, package.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                     or InvalidOperationException)
        {
            // A mod with a malformed package.json is still a mod; it just cannot say what it is.
            return (null, null);
        }
    }

    /// <summary>
    ///     The directory that owns this file, or nothing when no rule claims it. A loose assembly
    ///     directly under plugins or patchers is its own mod — plenty ship as a single DLL.
    /// </summary>
    private static string? FolderOf(string path)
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

            return root == ServerModsRoot || !IsAssembly(path) ? null : path;
        }

        return null;
    }

    private static bool IsAssembly(ModFileEntry file) => IsAssembly(file.Path);

    private static bool IsAssembly(string path) => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    private static bool IsServerMod(string path) =>
        path.StartsWith(ServerModsRoot + "/", StringComparison.OrdinalIgnoreCase);

    private static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];
}
