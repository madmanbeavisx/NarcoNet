using System.Text.Json;
using System.Text.Json.Nodes;

using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace NarcoNet.Server.Services;

/// <summary>
/// Service for loading and validating NarcoNet configuration
/// Supports both YAML (.yaml/.yml) and JSON (.json/.jsonc) formats
/// </summary>
[Injectable]
[UsedImplicitly]
public class ConfigService(ILogger<ConfigService> logger, ServerPathService paths)
{
    /// <summary>Gameroot-relative name of the SPT server directory (SPT 4.1 and later).</summary>
    internal const string ServerDirName = "SPT_Runtime";

    /// <summary>Name the server directory had up to SPT 4.0, before the SPT_Runtime rename.</summary>
    internal const string LegacyServerDirName = "SPT";

    /// <summary>Gameroot-relative name of the game's own data directory. Only single files inside
    /// it may be synced — see <see cref="RejectUnsafeGameDataPath"/>.</summary>
    internal const string GameDataDirName = "EscapeFromTarkov_Data";

    /// <summary>Glob metacharacters, which are valid in exclusions but never in a sync path.</summary>
    private static readonly char[] GlobCharacters = ['*', '?', '[', ']', '{', '}'];

    /// <summary>The third value 'enabled' accepts, alongside true and false.</summary>
    internal const string AutoKeyword = "auto";

    /// <summary>
    ///     The assemblies DynamicMaps installs outside BepInEx. Named here so the migration below can
    ///     recognise them in a config written before the template shipped them.
    /// </summary>
    internal static readonly string[] ManagedAssemblyPaths =
    [
        $"{GameDataDirName}/Managed/Unity.VectorGraphics.dll",
        $"{GameDataDirName}/Managed/Unity.InternalAPIEngineBridge.003.dll",
    ];

    /// <summary>
    ///     What the migration appends, comments included. A copy of the block at the end of the
    ///     syncPaths list in Config/header.yaml — <c>MigratedBlock_Matches_The_Template</c> holds the
    ///     two together.
    /// </summary>
    internal const string ManagedAssemblySyncPaths =
        """
          # ── Mods with assemblies outside BepInEx ──────────────────────────
          #
          # Some client mods also install .dll files into
          # EscapeFromTarkov_Data/Managed. Syncing BepInEx/plugins alone
          # delivers those mods HALF-INSTALLED: the plugin arrives, its
          # assemblies do not, and the client fails at startup in confusing
          # ways (freezes, infinite loading, no useful log output).
          #
          # Target such assemblies as INDIVIDUAL FILES, never the whole
          # Managed folder. A folder sync path whose server-side copy is
          # missing tells clients "the server has nothing here", and with
          # deleteRemovedFiles they will delete their own game assemblies.
          # NarcoNet refuses to start rather than serve one.
          #
          # The entries below are 'enabled: auto', so there is nothing to
          # switch on: put the files on the server at the same path relative
          # to the game root and they start syncing. A server that does not
          # have them advertises nothing and touches no client. If your
          # server does not sit inside a game install (e.g. Docker), create
          # EscapeFromTarkov_Data/Managed/ next to SPT_Runtime/ and put the
          # files there.

          # DynamicMaps — needs both of these alongside BepInEx/plugins/mpstark-dynamicmaps/
          - name: "(Optional) DynamicMaps — Unity.VectorGraphics"
            path: EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll
            enabled: auto            # On once the file is on the server
            enforced: false
            silent: false
            restartRequired: true    # Loaded by the game — only applies after a restart

          - name: "(Optional) DynamicMaps — Unity.InternalAPIEngineBridge.003"
            path: EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll
            enabled: auto            # On once the file is on the server
            enforced: false
            silent: false
            restartRequired: true    # Loaded by the game — only applies after a restart
        """;

    /// <summary>Name of the one-shot migration that appends the block above.</summary>
    internal const string ManagedAssembliesMigration = "dynamicmaps-managed-auto";

    /// <summary>Which one-shot config migrations have already run, in the mod's own data folder.</summary>
    internal const string AppliedMigrationsFileName = "applied-migrations.json";

    /// <summary>
    ///     Names of the template files embedded from Config/ at build time. Each must match the
    ///     LogicalName its EmbeddedResource carries in NarcoNet.Server.csproj.
    /// </summary>
    private const string HeaderResource = "NarcoNet.Server.Config.header.yaml";

    private const string ProfilesResource = "NarcoNet.Server.Config.profiles.yaml";

    private const string ExclusionsResource = "NarcoNet.Server.Config.exclusions.yaml";

    private const string SampleHeaderResource = "NarcoNet.Server.Config.sample-header.txt";

    /// <summary>
    ///     Read one of the templates embedded from Config/.
    ///
    ///     A file that is missing or moved fails the build (CS1566), so the only way to reach the
    ///     throw below is a LogicalName that disagrees with the csproj. ConfigResourceTests pins the
    ///     set of names so that lands as a test failure rather than a dead server.
    /// </summary>
    private static string ReadResource(string name)
    {
        using Stream stream = typeof(ConfigService).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException(
                $"NarcoNet: embedded config template '{name}' is missing — "
                + "its LogicalName in NarcoNet.Server.csproj does not match.");

        using StreamReader reader = new(stream);
        string text = reader.ReadToEnd();

        // The files end with a newline, the literals they replaced did not. Exactly one, so a
        // deliberate trailing blank line still survives.
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    /// <summary>
    /// The profiles section, kept separate so it can also be appended to an existing config
    /// that predates profiles. Splitting it here means the appended block and the shipped
    /// template can never drift apart.
    /// </summary>
    internal static readonly string DefaultProfilesSection = ReadResource(ProfilesResource);

    internal static readonly string DefaultConfigHeader = ReadResource(HeaderResource);

    internal static readonly string DefaultConfigExclusions = ReadResource(ExclusionsResource);

    /// <summary>
    /// The config written when a server has none yet.
    /// </summary>
    internal static readonly string DefaultYamlConfig =
        DefaultConfigHeader + "\n" + DefaultProfilesSection + "\n" + DefaultConfigExclusions;

    /// <summary>
    /// Load the NarcoNet configuration from file (supports YAML and JSON)
    /// </summary>
    public async Task<NarcoNetConfig> LoadConfigAsync(string modPath)
    {
        // Check for config files in order of preference: YAML first, then JSON
        string? configPath = FindConfigFile(modPath);

        if (configPath == null)
        {
            // Create default YAML config
            configPath = Path.Combine(modPath, "config.yaml");
            await File.WriteAllTextAsync(configPath, DefaultYamlConfig);
            CreatedFileAccess.Apply(configPath, logger);
        }

        await WriteSampleConfigAsync(modPath);
        await AddProfilesSectionIfAbsentAsync(configPath);
        await AddManagedAssemblyPathsIfAbsentAsync(configPath, modPath);

        ParsedConfig parsed = await LoadConfigFileAsync(configPath);
        (List<SyncPath> rawSyncPaths, List<string> exclusions, Dictionary<string, ProfileOverride> profiles) =
            (parsed.SyncPaths, parsed.Exclusions, parsed.Profiles);

        // Migrate old-format paths (with ../ prefix) to gameroot-relative paths
        MigrateOldFormatPaths(ref rawSyncPaths, ref exclusions);

        // Read once, used twice: 'auto' asks it whether a path has ever had files, and the
        // tombstones ask it what has been retired. Reading it after the tombstones rewrote it would
        // find every configured path stamped afresh and answer "served" for all of them.
        List<ServedPath> served = ReadServedPaths(modPath);

        // Before validation, so the missing-path warnings below see what each 'auto' path settled on.
        rawSyncPaths = ResolveAutoPaths(rawSyncPaths, served);

        // A profile's own 'syncPaths.add' entries settle the same way, against the same record.
        foreach (ProfileOverride profile in profiles.Values)
        {
            List<SyncPath> resolved = ResolveAutoPaths(profile.SyncPathsToAdd, served);
            profile.SyncPathsToAdd.Clear();
            profile.SyncPathsToAdd.AddRange(resolved);
        }

        ValidateConfig(rawSyncPaths, exclusions, profiles, configPath);

        ExcludeOwnGeneratedFiles(modPath, rawSyncPaths, exclusions);
        ExcludeTransientArtifacts(exclusions);
        ExcludeFikaServerSettings(rawSyncPaths, exclusions, profiles);
        ExcludeClientDataFolder(rawSyncPaths, exclusions);
        ExcludeClientSettingsFile(rawSyncPaths, exclusions);

        WarnAboutContradictoryChoices(rawSyncPaths);

        // Every configured path is served, including one that is off by default. Dropping those here
        // is what made opt-in impossible: a client was never told the path existed, so it had nothing
        // to switch on — and the walk never attributed the files to it, so an enclosing catch-all
        // picked them up and served them to everyone anyway.
        //
        // A path the admin has deleted, advertised once more as empty so clients uninstall it.
        // Joins the ordinary list and the sort: a retired path must still out-rank the catch-all
        // that encloses it, or the catch-all claims its slot and nothing is ever retired.
        List<SyncPath> tombstones = ResolveTombstones(modPath, rawSyncPaths, served);

        // Sorted longest-first, so a more specific path claims its files before the catch-all above it.
        var syncPaths = rawSyncPaths.Concat(tombstones).OrderByDescending(sp => sp.Path.Length).ToList();

        return new NarcoNetConfig
        {
            SyncPaths = syncPaths,
            Exclusions = exclusions,
            Profiles = profiles,
            StrictPaths = parsed.StrictPaths,
            Upload = parsed.Upload,
            ToDiskPath = paths.ToDisk,
            SelfUpdatePath = ResolveSelfUpdatePath(exclusions),
        };
    }

    /// <summary>
    ///     Read the served-paths record, work out what has been retired since, and write it back.
    ///
    ///     Every failure here returns no tombstones. That direction is deliberate: a missing or
    ///     corrupt record must only ever cost a removal, never cause one. Losing the file degrades
    ///     this to the behaviour NarcoNet had before retirement existed, which is a mod that lingers
    ///     on clients — annoying, and nothing worse.
    /// </summary>
    private List<SyncPath> ResolveTombstones(string modPath, List<SyncPath> configured, List<ServedPath> previous)
    {
        string recordPath = RecordPath(modPath);

        try
        {
            (List<SyncPath> tombstones, List<ServedPath> record) = ServedPaths.Resolve(
                previous,
                configured,
                path => PathExists(paths.ResolveFullPath(path)),
                DateTime.UtcNow);

            Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
            File.WriteAllText(recordPath, JsonSerializer.Serialize(record, RecordOptions));
            CreatedFileAccess.Apply(recordPath, logger);

            if (tombstones.Count > 0)
            {
                logger.LogInformation(
                    "NarcoNet: {Count} retired sync path(s) still advertised so clients can uninstall them: {Paths}. "
                    + "They stop being advertised {Days} days after they were last configured.",
                    tombstones.Count, string.Join(", ", tombstones.Select(sp => sp.Path)),
                    ServedPaths.RetentionPeriod.TotalDays);
            }

            return tombstones;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(
                "NarcoNet: could not process {File} ({Reason}). A mod removed from the config will linger on "
                + "clients until this works again — nothing will be deleted because of it.",
                ServedPaths.FileName, e.Message);
            return [];
        }
    }

    private static string RecordPath(string modPath) =>
        Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName, ServedPaths.FileName);

    /// <summary>
    ///     Read the served-paths record. An unreadable one reads as empty, which costs a retirement
    ///     and turns every 'auto' path back into a plain question about what is on disk now.
    /// </summary>
    private List<ServedPath> ReadServedPaths(string modPath)
    {
        string recordPath = RecordPath(modPath);

        try
        {
            return File.Exists(recordPath)
                ? JsonSerializer.Deserialize<List<ServedPath>>(File.ReadAllText(recordPath)) ?? []
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("NarcoNet: could not read {File} ({Reason}).", ServedPaths.FileName, e.Message);
            return [];
        }
    }

    /// <summary>
    ///     Settle every 'enabled: auto' path against what is on disk.
    ///
    ///     On where the path has files behind it. Off where it has none and this server has never
    ///     served it — the admin does not have that mod, so NarcoNet has nothing to say about it, and
    ///     a client that installed it itself is left alone.
    ///
    ///     A path this server HAS served stays on even with its files gone. That is a server which
    ///     has lost sight of its own files — a moved install, a wrong NARCONET_SERVER_DIR — and
    ///     switching it off there would uninstall the mod from every client. Left on, the empty
    ///     listing meets the client's full-wipe guard instead, which refuses it and says so.
    ///     Retiring a mod on purpose is done by deleting its entry, which is what tombstones are for.
    /// </summary>
    private List<SyncPath> ResolveAutoPaths(List<SyncPath> configured, List<ServedPath> served)
    {
        var resolved = new List<SyncPath>(configured.Count);

        foreach (SyncPath syncPath in configured)
        {
            if (!syncPath.Auto)
            {
                resolved.Add(syncPath);
                continue;
            }

            bool present = PathExists(paths.ResolveFullPath(syncPath.Path));
            bool servedBefore = ServedPaths.HasServed(served, syncPath.Path);

            logger.LogInformation(
                "NarcoNet: '{Path}' is 'enabled: auto' and resolved to {State} ({Reason}).",
                syncPath.Path,
                present || servedBefore ? "on" : "off",
                present ? "the files are here" : servedBefore ? "the files are gone but this server has served them" : "this server has never had them");

            // Once a server has served a path, disk stops being the question — see the summary.
            resolved.Add(servedBefore
                ? syncPath with { Enabled = true, Auto = false }
                : syncPath with { Enabled = present });
        }

        return resolved;
    }

    private static bool PathExists(string fullPath) => File.Exists(fullPath) || Directory.Exists(fullPath);

    /// <summary>Indented: an admin may want to read or clear this by hand.</summary>
    private static readonly JsonSerializerOptions RecordOptions = new() { WriteIndented = true };

    /// <summary>
    ///     'optional' asks for a player-facing checkbox; 'enforced' says the player gets no say.
    ///     Enforcement wins, so the checkbox never appears — say why rather than leaving the admin
    ///     to wonder. Advisory: the pair is contradictory, not dangerous.
    /// </summary>
    private void WarnAboutContradictoryChoices(List<SyncPath> syncPaths)
    {
        foreach (SyncPath syncPath in syncPaths.Where(sp => sp.Optional && sp.Enforced))
        {
            logger.LogWarning(
                "NarcoNet: sync path '{Name}' sets both 'optional' and 'enforced'. Enforced wins — it is shown "
                + "in the client's menu as always-synced, with no checkbox.",
                syncPath.Name);
        }
    }

    /// <summary>
    ///     The sync path an out-of-date client is served so it can replace itself, or null when this
    ///     server is in no position to offer one.
    ///
    ///     Both refusals matter. Without a copy of the plugin there is nothing to send; with an
    ///     exclusion covering it the walk returns nothing and the client is handed an empty folder,
    ///     which reads as "delete your NarcoNet". Either way the answer is not to gate at all —
    ///     an old client that syncs is better than one that cannot sync and cannot update.
    ///
    ///     Enforced and silent: the client must not be able to opt out of the one thing that gets it
    ///     current again, and there is nothing to prompt about when it is the only path on offer.
    /// </summary>
    private SyncPath? ResolveSelfUpdatePath(List<string> exclusions)
    {
        if (!ServerHoldsThePlugin())
        {
            logger.LogWarning(
                "NarcoNet: this server holds no copy of the client plugin at '{PluginDir}', so a client too old "
                + "for this configuration cannot be updated from here and is served the full configuration "
                + "instead. Host a copy there to have out-of-date clients update themselves.",
                PluginDirPath);
            return null;
        }

        if (ExcludesThePlugin(exclusions))
        {
            logger.LogWarning(
                "NarcoNet: '{PluginDir}' is excluded, so a client too old for this configuration cannot be "
                + "updated from here and is served the full configuration instead. Drop the exclusion to have "
                + "out-of-date clients update themselves.",
                PluginDirPath);
            return null;
        }

        return new SyncPath(
            Path: PluginDirPath,
            Name: "NarcoNet client plugin",
            Enabled: true,
            Enforced: true,
            Silent: true,
            RestartRequired: true);
    }

    /// <summary>
    /// Add the profiles section to a config written before profiles existed.
    ///
    /// Without this, the headless profile that protects a dedicated raid host would only ever reach
    /// brand-new servers — every existing one would keep sending its headless the full client mod
    /// set until somebody read a changelog.
    ///
    /// Appended as text rather than edited as a YAML tree: a round-trip through the serialiser
    /// discards every comment, and in this config the comments are the documentation. Top-level YAML
    /// keys are order-independent, so appending a self-contained block is valid and cannot damage
    /// anything already in the file.
    ///
    /// Only ever fires when the key is completely absent. Leaving a bare "profiles:" in the file is
    /// therefore a permanent opt-out — the key exists, so there is nothing to add.
    /// </summary>
    private async Task AddProfilesSectionIfAbsentAsync(string configPath)
    {
        string extension = Path.GetExtension(configPath).ToLowerInvariant();
        if (extension is not (".yaml" or ".yml"))
        {
            // Profiles are a YAML feature; never rewrite a JSON config.
            return;
        }

        try
        {
            string content = await File.ReadAllTextAsync(configPath);

            if (HasTopLevelKey(content, "profiles"))
            {
                return;
            }

            string backupPath = MakeBackup(configPath);
            CreatedFileAccess.Apply(backupPath, logger);

            string separator = content.EndsWith('\n') ? "\n" : "\n\n";
            await File.WriteAllTextAsync(configPath, content + separator + DefaultProfilesSection);

            logger.LogWarning(
                "NarcoNet: your config had no 'profiles' section, so one has been appended to '{ConfigPath}' " +
                "(previous file saved as '{BackupPath}'). It defines a 'headless' profile, which Fika headless " +
                "clients ask for automatically, so they stop receiving client-side mods they cannot use. Review it " +
                "and trim the example list to match your server. If you do not want profiles at all, leave an empty " +
                "'profiles:' key in the file and it will not be added again.",
                configPath, backupPath);
        }
        catch (Exception ex)
        {
            // Never fatal: an unwritable config is the admin's business, and the server runs fine
            // without profiles.
            logger.LogWarning(ex,
                "NarcoNet: could not add a 'profiles' section to '{ConfigPath}'. Continuing without it.", configPath);
        }
    }

    /// <summary>
    /// Append the Managed-assembly sync paths to a config written before the template carried them.
    ///
    /// A mod whose files land outside BepInEx is delivered half-installed without them, and the
    /// symptom — a client that freezes at startup — points nowhere near the config. Every existing
    /// server would have gone on shipping half a mod until somebody read a changelog.
    ///
    /// Safe to hand out unasked because the entries are 'enabled: auto': a server without those files
    /// advertises nothing and no client is asked to do anything.
    ///
    /// Runs once, ever. An admin who deletes the entries has said what they want, and re-adding them
    /// every start would also mint a config backup every start.
    /// </summary>
    private async Task AddManagedAssemblyPathsIfAbsentAsync(string configPath, string modPath)
    {
        try
        {
            List<string> applied = ReadAppliedMigrations(modPath);
            if (applied.Contains(ManagedAssembliesMigration, StringComparer.Ordinal))
            {
                return;
            }

            string extension = Path.GetExtension(configPath).ToLowerInvariant();
            if (extension is not (".yaml" or ".yml"))
            {
                // Appending to JSON would mean reformatting the admin's file. Rare enough to say so
                // and let them paste it in.
                logger.LogInformation(
                    "NarcoNet: '{ConfigPath}' is not YAML, so the sync paths for mods with assemblies in "
                    + "{Managed} were not added to it. The shipped config-sample.txt has them if you want them.",
                    configPath, $"{GameDataDirName}/Managed");

                RecordMigration(modPath, applied);
                return;
            }

            string content = await File.ReadAllTextAsync(configPath);

            // Parsed, never searched for as text: the block's own comments name these paths, so a
            // config that already carries it would otherwise look like one that does not.
            if (ConfiguredSyncPaths(content).Overlaps(ManagedAssemblyPaths))
            {
                RecordMigration(modPath, applied);
                return;
            }

            if (AppendSyncPathEntries(content, ManagedAssemblySyncPaths) is not { } migrated)
            {
                logger.LogInformation(
                    "NarcoNet: could not find where the sync paths end in '{ConfigPath}', so the entries for mods "
                    + "with assemblies in {Managed} were left out. Copy them from config-sample.txt if you want them.",
                    configPath, $"{GameDataDirName}/Managed");

                RecordMigration(modPath, applied);
                return;
            }

            string backupPath = MakeBackup(configPath);
            CreatedFileAccess.Apply(backupPath, logger);
            await File.WriteAllTextAsync(configPath, migrated);
            RecordMigration(modPath, applied);

            logger.LogWarning(
                "NarcoNet: added sync paths for the assemblies DynamicMaps installs in {Managed} to '{ConfigPath}' "
                + "(previous file saved as '{BackupPath}'). They are 'enabled: auto', so they sync once those files "
                + "are on the server and do nothing until then. This is done once — delete them and they stay gone.",
                $"{GameDataDirName}/Managed", configPath, backupPath);
        }
        catch (Exception ex)
        {
            // Never fatal: an unwritable config is the admin's business, and everything else syncs.
            logger.LogWarning(ex,
                "NarcoNet: could not add the Managed-assembly sync paths to '{ConfigPath}'. Continuing without them.",
                configPath);
        }
    }

    /// <summary>The 'path' of every entry in the config's syncPaths list.</summary>
    private static HashSet<string> ConfiguredSyncPaths(string yamlContent)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var stream = new YamlStream();
        stream.Load(new StringReader(yamlContent));

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            return paths;
        }

        YamlNode? syncPaths = root.Children
            .FirstOrDefault(pair => pair.Key is YamlScalarNode { Value: not null } key
                                    && string.Equals(key.Value, "syncPaths", StringComparison.OrdinalIgnoreCase))
            .Value;

        if (syncPaths is not YamlSequenceNode sequence)
        {
            return paths;
        }

        foreach (YamlNode entry in sequence)
        {
            switch (entry)
            {
                case YamlScalarNode { Value: { } plain }:
                    paths.Add(PathHelper.ToUnixPath(plain));
                    break;
                case YamlMappingNode mapping when mapping.Children
                    .FirstOrDefault(pair => pair.Key is YamlScalarNode { Value: "path" })
                    .Value is YamlScalarNode { Value: { } written }:
                    paths.Add(PathHelper.ToUnixPath(written));
                    break;
            }
        }

        return paths;
    }

    /// <summary>
    /// Put a block of entries at the end of the syncPaths list, as text.
    ///
    /// Text rather than a YAML round-trip for the reason <see cref="AddProfilesSectionIfAbsentAsync"/>
    /// gives: the serialiser drops every comment, and in this config the comments are the
    /// documentation. Placed after the last entry rather than before the next top-level key, so a
    /// comment banner introducing the next section keeps the section it introduces.
    ///
    /// The block is written at the template's two-space indent and shifted to whatever the file
    /// already uses, since a sequence with two indents is not a sequence.
    /// </summary>
    /// <returns>The migrated document, or null if there is no block sequence to append to.</returns>
    internal static string? AppendSyncPathEntries(string yamlContent, string block)
    {
        string newline = yamlContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        List<string> lines = [.. yamlContent.Split('\n').Select(line => line.TrimEnd('\r'))];

        int key = lines.FindIndex(line =>
            line.StartsWith("syncPaths:", StringComparison.OrdinalIgnoreCase));

        // A flow sequence ('syncPaths: []') or no key at all: nothing to append an entry to.
        if (key < 0 || lines[key]["syncPaths:".Length..].Trim().Length > 0)
        {
            return null;
        }

        int lastEntry = -1;
        var indent = -1;

        for (int i = key + 1; i < lines.Count; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            int lineIndent = line.Length - trimmed.Length;

            // A non-comment line at column zero that is not a list item is the next top-level key.
            if (lineIndent == 0 && !trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                break;
            }

            if (indent < 0 && trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                indent = lineIndent;
            }

            lastEntry = i;
        }

        if (lastEntry < 0)
        {
            // The key is there with no entries under it. Two spaces is what the template uses.
            lastEntry = key;
            indent = 2;
        }

        lines.InsertRange(lastEntry + 1, ["", .. Reindent(block, indent).Split('\n')]);

        return string.Join(newline, lines);
    }

    /// <summary>Shift a two-space-indented block to the indent the file's sequence already uses.</summary>
    private static string Reindent(string block, int indent)
    {
        if (indent == 2)
        {
            return block;
        }

        return string.Join('\n', block.Split('\n').Select(line =>
            line.Trim().Length == 0
                ? line
                : indent > 2
                    ? new string(' ', indent - 2) + line
                    : line[Math.Min(2 - indent, line.Length - line.TrimStart().Length)..]));
    }

    private static string MigrationsPath(string modPath) =>
        Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName, AppliedMigrationsFileName);

    /// <summary>
    /// Which one-shot config migrations have run. An unreadable record reads as empty, which costs a
    /// migration being offered twice rather than a config never getting one.
    /// </summary>
    private List<string> ReadAppliedMigrations(string modPath)
    {
        string path = MigrationsPath(modPath);

        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("NarcoNet: could not read {File} ({Reason}).", Path.GetFileName(path), e.Message);
            return [];
        }
    }

    private void RecordMigration(string modPath, List<string> applied)
    {
        string path = MigrationsPath(modPath);

        try
        {
            applied.Add(ManagedAssembliesMigration);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(applied, RecordOptions));
            CreatedFileAccess.Apply(path, logger);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Costs the migration being offered again next start, which is why it checks the config
            // for the paths as well as the record.
            logger.LogWarning("NarcoNet: could not write {File} ({Reason}).", Path.GetFileName(path), e.Message);
        }
    }

    /// <summary>
    /// Copy the config aside before modifying it, stamped with the time so that every previous
    /// version is kept rather than each backup overwriting the last.
    /// </summary>
    /// <returns>Path of the backup that was written.</returns>
    private static string MakeBackup(string configPath)
    {
        // UTC, so the name matches the timestamps in the server log rather than the host's timezone.
        // Sortable, so 'ls' shows them in order. '.bak' stays last so the usual glob still finds them.
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string backupPath = $"{configPath}.{stamp}.bak";

        // Two starts inside the same second would otherwise silently discard one of the versions.
        var attempt = 1;
        while (File.Exists(backupPath))
        {
            backupPath = $"{configPath}.{stamp}-{++attempt}.bak";
        }

        File.Copy(configPath, backupPath);
        return backupPath;
    }

    /// <summary>
    /// Whether the YAML document has the given key at the top level, present but empty included.
    /// Parsed rather than pattern-matched so a commented-out or nested occurrence never counts.
    /// </summary>
    private static bool HasTopLevelKey(string yamlContent, string key)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yamlContent));

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            return false;
        }

        return root.Children.Keys
            .OfType<YamlScalarNode>()
            .Any(k => string.Equals(k.Value, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Find config file (checks YAML first, then JSON)
    /// </summary>
    private static string? FindConfigFile(string modPath)
    {
        // Check YAML variants
        string yamlPath = Path.Combine(modPath, "config.yaml");
        if (File.Exists(yamlPath)) return yamlPath;

        string ymlPath = Path.Combine(modPath, "config.yml");
        if (File.Exists(ymlPath)) return ymlPath;

        // Check JSON variants
        string jsoncPath = Path.Combine(modPath, "config.jsonc");
        if (File.Exists(jsoncPath)) return jsoncPath;

        string jsonPath = Path.Combine(modPath, "config.json");
        return File.Exists(jsonPath) ? jsonPath : null;
    }

    /// <summary>Everything a config file states, before any of it is validated or defaulted.</summary>
    private sealed record ParsedConfig(
        List<SyncPath> SyncPaths,
        List<string> Exclusions,
        Dictionary<string, ProfileOverride> Profiles,
        bool StrictPaths,
        UploadSettings Upload);

    /// <summary>
    /// Load config file based on extension
    /// </summary>
    private async Task<ParsedConfig> LoadConfigFileAsync(string configPath)
    {
        string extension = Path.GetExtension(configPath).ToLowerInvariant();
        string configText = await File.ReadAllTextAsync(configPath);

        return extension switch
        {
            ".yaml" or ".yml" => ParseYamlConfig(configText),
            ".json" or ".jsonc" => LoadJsonConfig(configText),
            _ => throw new NotSupportedException($"Unsupported config format: {extension}")
        };
    }

    /// <summary>
    /// Load YAML configuration
    /// </summary>
    internal (List<SyncPath>, List<string>, Dictionary<string, ProfileOverride>) LoadYamlConfig(string yamlContent)
    {
        ParsedConfig parsed = ParseYamlConfig(yamlContent);

        return (parsed.SyncPaths, parsed.Exclusions, parsed.Profiles);
    }

    /// <summary>
    ///     The full YAML parse. <see cref="LoadYamlConfig"/> is the same thing without the settings
    ///     that are not sync lists, which is all most callers want.
    /// </summary>
    private ParsedConfig ParseYamlConfig(string yamlContent)
    {
        IDeserializer deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();

        YamlConfig config;
        try
        {
            config = deserializer.Deserialize<YamlConfig>(yamlContent);
        }
        catch (Exception) when (!yamlContent.Contains("\nsyncPaths:") && !yamlContent.StartsWith("syncPaths:"))
        {
            // Auto-fix: older config templates may be missing the 'syncPaths:' key (removed in v1.0.13)
            yamlContent = InsertSyncPathsKey(yamlContent);
            logger.LogWarning("NarcoNet config is missing 'syncPaths:' key — auto-fixed for this session. " +
                              "Please delete your config.yaml and restart the server to regenerate a clean template.");
            config = deserializer.Deserialize<YamlConfig>(yamlContent);
        }

        var syncPaths = new List<SyncPath>();
        var scoped = new List<string>();
        if (config.SyncPaths != null)
        {
            foreach (object item in config.SyncPaths)
            {
                (SyncPath syncPath, List<string> exclusions) = ParseYamlSyncPath(item);
                syncPaths.Add(syncPath);
                scoped.AddRange(exclusions);
            }
        }

        List<string> allExclusions = config.Exclusions ?? [];
        AppendExclusions(allExclusions, scoped);

        return new ParsedConfig(
            syncPaths,
            allExclusions,
            ParseYamlProfiles(config.Profiles),
            config.StrictPaths,
            new UploadSettings(config.Upload?.Enabled ?? false, config.Upload?.MaxArchiveSizeMb ?? 0));
    }

    /// <summary>
    /// Parse the optional 'profiles:' section. Each profile states only its differences from the
    /// base lists; see <see cref="ProfileResolver"/> for how those differences are applied.
    /// </summary>
    internal Dictionary<string, ProfileOverride> ParseYamlProfiles(Dictionary<object, object>? profilesNode)
    {
        var profiles = new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer);
        if (profilesNode == null)
        {
            return profiles;
        }

        foreach ((object rawName, object rawBody) in profilesNode)
        {
            string name = (rawName.ToString() ?? string.Empty).Trim();

            if (name.Length == 0)
                throw new InvalidOperationException("NarcoNet: a profile name in 'profiles' is empty.");

            if (name.Equals(ProfileResolver.ReservedBaseName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"NarcoNet: '{ProfileResolver.ReservedBaseName}' is a reserved profile name — it is the base " +
                    "configuration. Rename the profile, or move its entries into the top-level syncPaths/exclusions.");

            if (profiles.ContainsKey(name))
                throw new InvalidOperationException($"NarcoNet: profile '{name}' is defined more than once.");

            if (rawBody is not Dictionary<object, object> body)
            {
                // An empty profile is legitimate (inherits everything); anything else is a mistake.
                profiles[name] = new ProfileOverride();
                continue;
            }

            (List<object> syncAdd, List<string> syncRemove) = ReadAddRemove(body, "syncPaths", name);
            (List<object> exclAdd, List<string> exclRemove) = ReadAddRemove(body, "exclusions", name);

            // A sync path a profile adds may carry its own exclusions, exactly as in the base list.
            var addedPaths = new List<SyncPath>();
            List<string> addedExclusions = [.. exclAdd.Select(item => item.ToString() ?? string.Empty)];
            foreach (object item in syncAdd)
            {
                (SyncPath syncPath, List<string> scoped) = ParseYamlSyncPath(item);
                addedPaths.Add(syncPath);
                AppendExclusions(addedExclusions, scoped);
            }

            profiles[name] = new ProfileOverride
            {
                SyncPathsToAdd = addedPaths,
                SyncPathsToRemove = syncRemove,
                ExclusionsToAdd = addedExclusions,
                ExclusionsToRemove = exclRemove
            };
        }

        return profiles;
    }

    /// <summary>
    /// Read a profile's 'add' / 'remove' lists for one section, tolerating either being absent.
    /// </summary>
    private static (List<object> Add, List<string> Remove) ReadAddRemove(
        Dictionary<object, object> body, string section, string profileName)
    {
        var add = new List<object>();
        var remove = new List<string>();

        if (!body.TryGetValue(section, out object? rawSection))
        {
            return (add, remove);
        }

        if (rawSection is not Dictionary<object, object> sectionBody)
        {
            throw new InvalidOperationException(
                $"NarcoNet: profile '{profileName}' has a '{section}' entry that is not an object. " +
                $"Use '{section}: {{ add: [...], remove: [...] }}'.");
        }

        if (sectionBody.TryGetValue("add", out object? rawAdd) && rawAdd is List<object> addList)
        {
            add.AddRange(addList);
        }

        if (sectionBody.TryGetValue("remove", out object? rawRemove) && rawRemove is List<object> removeList)
        {
            remove.AddRange(removeList.Select(item => item.ToString() ?? string.Empty));
        }

        return (add, remove);
    }

    /// <summary>
    /// Parse a single YAML sync path entry, in either the plain string or the object form.
    /// Shared by the base 'syncPaths' list and a profile's 'syncPaths.add' list so both accept
    /// exactly the same shapes.
    /// </summary>
    /// <returns>
    /// The sync path, and the exclusions written on it, already anchored to it. Callers flatten
    /// those into the exclusion list they are building — see <see cref="AnchorExclusion"/>.
    /// </returns>
    private static (SyncPath SyncPath, List<string> Exclusions) ParseYamlSyncPath(object item)
    {
        switch (item)
        {
            case string pathStr:
                // Simple string format
                return (new SyncPath(
                    Path: pathStr,
                    Name: pathStr,
                    Enabled: true,
                    Enforced: false,
                    Silent: false,
                    RestartRequired: true
                ), []);
            case Dictionary<object, object> dict:
                {
                    // Object format
                    string? path = dict.TryGetValue("path", out object? p)
                        ? p.ToString()
                        : throw new InvalidOperationException("Missing 'path' in syncPath object");

                    (bool enabledValue, bool autoValue) = dict.TryGetValue("enabled", out object? e)
                        ? ReadEnabled(e, path!)
                        : (true, false);

                    var enforcedValue = false;
                    if (dict.TryGetValue("enforced", out object? enf))
                    {
                        enforcedValue = enf switch
                        {
                            bool b => b,
                            string s2 => bool.Parse(s2),
                            _ => false
                        };
                    }

                    var silentValue = false;
                    if (dict.TryGetValue("silent", out object? sil))
                    {
                        silentValue = sil switch
                        {
                            bool b => b,
                            string s2 => bool.Parse(s2),
                            _ => false
                        };
                    }

                    var restartValue = true;
                    if (dict.TryGetValue("restartRequired", out object? rr))
                    {
                        restartValue = rr switch
                        {
                            bool b => b,
                            string s2 => bool.Parse(s2),
                            _ => true
                        };
                    }

                    var optionalValue = false;
                    if (dict.TryGetValue("optional", out object? opt))
                    {
                        optionalValue = opt switch
                        {
                            bool b => b,
                            string s2 => bool.Parse(s2),
                            _ => false
                        };
                    }

                    return (new SyncPath(
                        Path: path!,
                        Name: dict.TryGetValue("name", out object? n) ? n.ToString() ?? path! : path!,
                        Enabled: enabledValue,
                        Enforced: enforcedValue,
                        Silent: silentValue,
                        RestartRequired: restartValue,
                        Optional: optionalValue,
                        Auto: autoValue
                    ), ReadScopedExclusions(dict, path!));
                }
            default:
                throw new InvalidOperationException(
                    $"NarcoNet: unsupported syncPath entry '{item}'. Use a path string or an object with a 'path' key.");
        }
    }

    /// <summary>Unwrap a JSON scalar to the bool or string <see cref="ReadEnabled" /> expects.</summary>
    private static object? JsonScalar(JsonNode node) => node.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => node.GetValue<string>(),
        _ => node.ToJsonString(),
    };

    /// <summary>
    /// Read the 'enabled' key, which is true, false, or 'auto'.
    ///
    /// 'auto' leaves the answer to the server: on where the path has files behind it, off where it
    /// has none. Written as a string, so it reaches here as one in YAML and in JSON alike.
    /// </summary>
    /// <returns>The value to start from, and whether the server decides it.</returns>
    private static (bool Enabled, bool Auto) ReadEnabled(object? raw, string path)
    {
        switch (raw)
        {
            case bool b:
                return (b, false);
            case string s when s.Trim().Equals(AutoKeyword, StringComparison.OrdinalIgnoreCase):
                return (false, true);
            case string s when bool.TryParse(s.Trim(), out bool parsed):
                return (parsed, false);
            default:
                throw new InvalidOperationException(
                    $"NarcoNet: sync path '{path}' has 'enabled: {raw}'. Write true, false, or '{AutoKeyword}'.");
        }
    }

    /// <summary>
    /// Read the optional 'exclusions' list written on a sync path itself.
    /// </summary>
    private static List<string> ReadScopedExclusions(Dictionary<object, object> dict, string syncPath)
    {
        if (!dict.TryGetValue("exclusions", out object? raw))
        {
            return [];
        }

        if (raw is not List<object> list)
        {
            throw new InvalidOperationException(
                $"NarcoNet: sync path '{syncPath}' has an 'exclusions' entry that is not a list.");
        }

        return [.. list.Select(item => AnchorExclusion(syncPath, item.ToString() ?? string.Empty))];
    }

    /// <summary>
    /// Put the sync path in front of an exclusion written on it, so the pattern cannot reach above
    /// the path its position claims it belongs to. Wildcards are untouched and keep their meaning
    /// below that point: on 'SPT_Runtime/user/mods', '**/logs' still matches a 'logs' folder at any
    /// depth under the server mods, and no longer one under BepInEx. A pattern already spelled with
    /// the full path is left alone, so both spellings work.
    ///
    /// Anchoring is what makes these exclusions worth writing on the path. They are flattened into
    /// the one exclusion list the rest of NarcoNet works with — clients receive a flat list, and
    /// patterns are never matched per sync path.
    /// </summary>
    internal static string AnchorExclusion(string syncPath, string exclusion)
    {
        string path = PathHelper.ToUnixPath(syncPath).Trim().TrimEnd('/');
        string pattern = PathHelper.ToUnixPath(exclusion).Trim();

        if (path.Length == 0 || pattern.Length == 0)
        {
            return pattern;
        }

        if (pattern.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            pattern.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))
        {
            return pattern;
        }

        return $"{path}/{pattern.TrimStart('/')}";
    }

    /// <summary>
    /// Append exclusions, skipping exact duplicates. Two sync paths can anchor to the same pattern,
    /// and the template ships one that the mod folder's own exclusion also produces.
    /// </summary>
    private static void AppendExclusions(List<string> exclusions, IEnumerable<string> additions)
    {
        foreach (string addition in additions)
        {
            if (addition.Length > 0 && !exclusions.Contains(addition, StringComparer.OrdinalIgnoreCase))
            {
                exclusions.Add(addition);
            }
        }
    }

    /// <summary>
    /// Load JSON configuration
    /// </summary>
    private ParsedConfig LoadJsonConfig(string jsonContent)
    {
        JsonNode? jsonNode = JsonNode.Parse(jsonContent);
        JsonArray? syncPathsNode = jsonNode?["syncPaths"]?.AsArray();
        JsonArray? exclusionsNode = jsonNode?["exclusions"]?.AsArray();

        var rawSyncPaths = new List<SyncPath>();
        var scoped = new List<string>();
        if (syncPathsNode != null)
        {
            foreach (JsonNode? node in syncPathsNode)
            {
                switch (node)
                {
                    case JsonValue when node.GetValueKind() == JsonValueKind.String:
                        {
                            // String path
                            var pathStr = node.GetValue<string>();
                            rawSyncPaths.Add(new SyncPath(
                                Path: pathStr,
                                Name: pathStr,
                                Enabled: true,
                                Enforced: false,
                                Silent: false,
                                RestartRequired: true
                            ));
                            break;
                        }
                    case JsonObject obj:
                        {
                            // Object path
                            string path = obj["path"]?.GetValue<string>() ?? throw new InvalidOperationException("Missing 'path' in syncPath object");
                            (bool enabled, bool auto) = obj["enabled"] is { } enabledNode
                                ? ReadEnabled(JsonScalar(enabledNode), path)
                                : (true, false);

                            rawSyncPaths.Add(new SyncPath(
                                Path: path,
                                Name: obj["name"]?.GetValue<string>() ?? path,
                                Enabled: enabled,
                                Enforced: obj["enforced"]?.GetValue<bool>() ?? false,
                                Silent: obj["silent"]?.GetValue<bool>() ?? false,
                                RestartRequired: obj["restartRequired"]?.GetValue<bool>() ?? true,
                                Optional: obj["optional"]?.GetValue<bool>() ?? false,
                                Auto: auto
                            ));

                            foreach (JsonNode? exclusion in obj["exclusions"]?.AsArray() ?? [])
                            {
                                if (exclusion is JsonValue)
                                {
                                    scoped.Add(AnchorExclusion(path, exclusion.GetValue<string>()));
                                }
                            }

                            break;
                        }
                }
            }
        }

        var exclusions = new List<string>();
        foreach (JsonNode? node in exclusionsNode ?? [])
        {
            if (node is JsonValue)
            {
                exclusions.Add(node.GetValue<string>());
            }
        }

        AppendExclusions(exclusions, scoped);

        // Profiles are YAML-only for now; a JSON config simply has none.
        JsonNode? upload = jsonNode?["upload"];

        return new ParsedConfig(
            rawSyncPaths,
            exclusions,
            new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer),
            jsonNode?["strictPaths"]?.GetValue<bool>() ?? false,
            new UploadSettings(
                upload?["enabled"]?.GetValue<bool>() ?? false,
                upload?["maxArchiveSizeMb"]?.GetValue<int>() ?? 0));
    }

    /// <summary>
    /// Validate the configuration
    /// </summary>
    private void ValidateConfig(
        List<SyncPath> syncPaths,
        List<string> exclusions,
        Dictionary<string, ProfileOverride> profiles,
        string configPath)
    {
        if (syncPaths == null)
            throw new InvalidOperationException($"NarcoNet: '{configPath}' 'syncPaths' is not an array. Please verify your config is correct and try again.");

        if (exclusions == null)
            throw new InvalidOperationException($"NarcoNet: '{configPath}' 'exclusions' is not an array. Please verify your config is correct and try again.");

        var uniquePaths = new HashSet<string>();

        // All paths are relative to game root, and canonical — they are resolved through the alias.
        string gameRoot = paths.GameRoot;

        foreach (SyncPath syncPath in syncPaths)
        {
            string path = syncPath.Path;

            if (string.IsNullOrEmpty(path))
                throw new InvalidOperationException($"NarcoNet: '{configPath}' 'syncPaths' is missing 'path'. Please verify your config is correct and try again.");

            if (Path.IsPathRooted(path))
                throw new InvalidOperationException($"NarcoNet: SyncPaths must be relative paths. Invalid path '{path}'");

            if (path.Contains(".."))
                throw new InvalidOperationException($"NarcoNet: SyncPaths must not contain '..'. Invalid path '{path}'. All paths should be relative to the game root folder.");

            // Sync paths are literal paths, not patterns — only 'exclusions' are globs. A wildcard
            // here resolves to a directory that cannot exist, so the path would silently sync
            // nothing rather than matching anything.
            int glob = path.IndexOfAny(GlobCharacters);
            if (glob >= 0)
                throw RefuseSyncPath(path, configPath,
                    $"it contains the wildcard character '{path[glob]}', and syncPaths are literal paths rather than patterns",
                    "List each folder or file explicitly. Wildcards are only supported in 'exclusions'.");

            // Resolve the full path from game root, through the server-directory alias
            string fullPath = paths.ResolveFullPath(path);

            // Check that the resolved path is within game root
            string relativePath = Path.GetRelativePath(gameRoot, fullPath);
            if (relativePath.StartsWith("..") || Path.IsPathRooted(relativePath))
                throw new InvalidOperationException($"NarcoNet: SyncPaths must stay within game root folder. Invalid path '{path}' resolves outside game root.");

            if (!uniquePaths.Add(path))
                throw new InvalidOperationException($"NarcoNet: SyncPaths must be unique. Duplicate path '{path}'");

            if (exclusions.Contains(path))
                throw new InvalidOperationException($"NarcoNet: '{path}' has been added as a sync path and is also in the 'exclusions' array.");

            RejectUnsafeGameDataPath(path, fullPath, configPath);

            // A sync path that resolves to nothing on disk is not fatal — it is simply skipped
            // when hashing — but it means the path silently syncs nothing, so say so loudly.
            // Disabled paths are expected to be absent (the template ships opt-in entries for
            // mods the admin may not have), so only warn about paths that are actually in use.
            // A path may target a single file as well as a directory.
            if (syncPath.Enabled && !Directory.Exists(fullPath) && !File.Exists(fullPath))
                WarnMissingPath("syncPaths", path, gameRoot);
        }

        ProtectClientPluginFolder(syncPaths, exclusions, profiles);

        WarnAboutUnmappableExclusions(exclusions);

        // Exclusions are glob patterns so we cannot check them for existence, but with no pre-4.1
        // directory on disk a literal 'SPT/' prefix is a dead pattern with a known replacement.
        if (!LegacyServerDirIsGone()) return;

        foreach (string exclusion in exclusions.Where(IsLegacyServerDirPath))
            WarnLegacyServerDirPath("exclusions", exclusion);
    }

    /// <summary>
    /// An exclusion is converted from canonical to on-disk form once at load, by rewriting its first
    /// path segment. A wildcard in that first segment cannot be matched against the server directory
    /// name, so the conversion leaves it alone and the pattern then matches nothing on an aliased
    /// server — which means the files it was meant to hold back get served instead. Exclusions guard
    /// profiles, logs and certs, so this must not be silent.
    /// </summary>
    private void WarnAboutUnmappableExclusions(List<string> exclusions)
    {
        if (!paths.IsAliased) return;

        foreach (string exclusion in exclusions)
        {
            string first = ServerDirAlias.FirstSegment(exclusion);

            // A leading '**' matches at any depth, so it needs no rewriting and is not at risk.
            if (first == "**" || first.IndexOfAny(GlobCharacters) < 0) continue;

            logger.LogWarning(
                "NarcoNet: exclusion '{Exclusion}' starts with a wildcard segment ('{Segment}'), which cannot be mapped "
                + "onto this server's '{ActualDir}' directory. It matches nothing there and the files it excludes will "
                + "be served instead. Write the first segment literally, e.g. '{CanonicalDir}/user/profiles'.",
                exclusion, first, paths.ActualServerDir, ServerDirAlias.CanonicalServerDir);
        }
    }

    /// <summary>
    /// Keep clients from deleting their own NarcoNet plugin.
    ///
    /// The plugin folder sits inside BepInEx/plugins, so it is a sync candidate like any other mod.
    /// Removals are "local files the server does not have", and the full-wipe guard only fires when a
    /// sync path is advertised as completely empty — which BepInEx/plugins never is. So if the folder
    /// is neither excluded nor present on the server, every client deletes the plugin, and NarcoNet is
    /// the thing that does the syncing: nothing can put it back. NarcoNetSync even survives the wipe,
    /// since it protects its own executable, so it keeps running and reporting success while restoring
    /// nothing.
    ///
    /// A server with no copy of the plugin has nothing to distribute, so "delete yours" is never the
    /// instruction it meant to send. Drop it rather than obey it — the same choice the full-wipe guard
    /// makes — and say so once.
    /// </summary>
    private void ProtectClientPluginFolder(
        List<SyncPath> syncPaths,
        List<string> exclusions,
        Dictionary<string, ProfileOverride> profiles)
    {
        // Nothing to protect against unless a sync path actually covers the folder.
        if (!syncPaths.Any(sp => Covers(sp.Path, PluginDirPath)))
        {
            return;
        }

        // A server that holds the plugin is distributing it on purpose, which is supported.
        if (ServerHoldsThePlugin())
        {
            return;
        }

        bool added = false;
        if (!ExcludesThePlugin(exclusions))
        {
            exclusions.Add(PluginDirPath);
            added = true;
        }

        // A profile can drop the exclusion again, which would re-open the hole for its clients. Any
        // removal that would stop protecting the plugin goes, whichever pattern it names.
        int stripped = profiles.Values.Sum(profile =>
            profile.ExclusionsToRemove.RemoveAll(removal => Glob.CreateNoEnd(removal).IsMatch(PluginProbeFile)));

        if (!added && stripped == 0)
        {
            return;
        }

        logger.LogWarning(
            "NarcoNet: '{PluginDir}' is inside a sync path but this server has no copy of it. Excluding it, so "
            + "clients keep the NarcoNet they have — without this they would delete it and could not sync again. "
            + "Host a copy at that path if you mean to distribute plugin updates.",
            PluginDirPath);
    }

    /// <summary>
    /// Exclude the files NarcoNet writes into its own mod folder.
    ///
    /// The hash dump carries a generation timestamp, so it changes on every hash computation. With
    /// the server mods synced, clients re-download it forever — in a path that can ask them to
    /// restart. Config backups are the same, one per config change, and they accumulate.
    ///
    /// Derived from the mod folder rather than shipped in the template: the folder name is whatever
    /// the admin installed the mod as, and a template line only ever reaches new configs.
    /// </summary>
    /// <summary>
    ///     Never serve the two markers NarcoNet leaves behind mid-operation, wherever they land.
    ///
    ///     A file that cannot be replaced in place is renamed aside and swept on the next start, and
    ///     a download in progress writes to its own name until complete. Both are real files inside
    ///     a synced tree for as long as the process that made them keeps running.
    ///
    ///     On Windows the server hits this as its normal path, not as an edge case: SPT maps the
    ///     server mods it loads, and the server is by definition running when asked to change them,
    ///     so every server mod DLL it replaces leaves a renamed file behind until the admin restarts.
    ///
    ///     BepInEx is no safer, only for a different reason — the server never loads those, but an
    ///     admin playing on the machine that hosts it has the game holding them open. Neither pattern
    ///     is anchored to a directory because anything can be mapped by some process.
    ///
    ///     Excluding rather than merely not serving them: an exclusion also stops a client with
    ///     deleteRemovedFiles from trying to delete its own, which on Windows fails anyway while the
    ///     file is still mapped.
    ///
    ///     Unconditional — these are NarcoNet's own invariants, not a choice an admin makes, and
    ///     they are not anchored to any one sync path.
    /// </summary>
    private void ExcludeTransientArtifacts(List<string> exclusions)
    {
        // Built from the constants the writers use, so a pattern cannot drift from what creates it.
        (string Pattern, string Probe)[] candidates =
        [
            ($"**/*{NarcoNetConstants.OldExtension}",
                $"{ServerDirName}/user/mods/SomeMod/SomeMod.dll{NarcoNetConstants.OldExtension}"),
            ($"**/*{NarcoNetConstants.PartExtension}",
                $"{ServerDirName}/user/mods/SomeMod/SomeMod.dll{NarcoNetConstants.PartExtension}"),
        ];

        foreach ((string pattern, string probe) in candidates)
        {
            if (exclusions.Any(e => Glob.CreateNoEnd(e).IsMatch(probe)))
            {
                continue;
            }

            exclusions.Add(pattern);
            logger.LogDebug("NarcoNet: excluding {Pattern}, which is NarcoNet's own transient state.", pattern);
        }
    }

    /// <summary>
    ///     Have clients leave Fika's server settings alone.
    ///
    ///     <see cref="SyncService"/> withholds them whatever this list says. The exclusion is for the
    ///     other end: a client reads a file the server does not list as one to delete, and on a
    ///     machine that is both client and host that would be the host's own settings.
    /// </summary>
    private void ExcludeFikaServerSettings(
        List<SyncPath> syncPaths, List<string> exclusions, Dictionary<string, ProfileOverride> profiles)
    {
        const string settings = NarcoNetConstants.FikaServerSettings;

        // A path only one profile adds reaches them just the same.
        IEnumerable<SyncPath> all = syncPaths.Concat(profiles.Values.SelectMany(profile => profile.SyncPathsToAdd));

        if (!all.Any(sp => Covers(sp.Path, settings) || Covers(settings, sp.Path)))
        {
            return;
        }

        if (!exclusions.Any(e => Glob.CreateNoEnd(e).IsMatch(settings)))
        {
            exclusions.Add(settings);
            logger.LogInformation(
                "NarcoNet: '{Settings}' is inside a sync path. It holds Fika's API key, so it is never shared.",
                settings);
        }

        foreach (ProfileOverride profile in profiles.Values)
        {
            profile.ExclusionsToRemove.RemoveAll(removal => Glob.CreateNoEnd(removal).IsMatch(settings));
        }
    }

    private void ExcludeOwnGeneratedFiles(string modPath, List<SyncPath> syncPaths, List<string> exclusions)
    {
        string relative = Path.GetRelativePath(paths.GameRoot, modPath);

        // The mod folder is normally under the game root; it is not when path detection fell back to
        // the working directory, and then no sync path can reach it anyway.
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return;
        }

        // Exclusions are config values, so they are written the way the config writes them.
        string modDir = paths.ToCanonical(PathHelper.ToUnixPath(relative)).TrimEnd('/');

        if (!syncPaths.Any(sp => Covers(sp.Path, modDir)))
        {
            return;
        }

        // Probes rather than pattern equality: an admin may already have excluded these under any
        // spelling, including the whole mod folder.
        (string Pattern, string Probe)[] candidates =
        [
            ($"{modDir}/{NarcoNetConstants.ServerDataDirectoryName}",
                $"{modDir}/{NarcoNetConstants.ServerDataDirectoryName}/NarcoNet_KnownFiles.txt"),
            ($"{modDir}/config.*.bak", $"{modDir}/config.yaml.19700101-000000.bak"),
            // Rewritten every start and changing with every NarcoNet release. Its contents are
            // identical between restarts, so it would not churn, but it is the server's reference
            // copy and there is nothing for a client to do with it.
            ($"{modDir}/{SampleConfigFileName}", $"{modDir}/{SampleConfigFileName}"),
        ];

        var added = new List<string>();
        foreach ((string pattern, string probe) in candidates)
        {
            if (exclusions.Any(e => Glob.CreateNoEnd(e).IsMatch(probe)))
            {
                continue;
            }

            exclusions.Add(pattern);
            added.Add(pattern);
        }

        if (added.Count == 0)
        {
            return;
        }

        logger.LogInformation(
            "NarcoNet: '{ModDir}' is inside a sync path. Excluding what NarcoNet generates there ({Patterns}), "
            + "which changes on every hash computation and would otherwise be pushed to every client each time.",
            modDir, string.Join(", ", added));
    }

    /// <summary>
    ///     Keep the client's own data folder out of every listing.
    ///
    ///     NarcoNet_Data is per-install state, not content: what NarcoNet installed here, updates
    ///     staged for the next restart, the player's exclusion list, the standalone client's
    ///     settings. None of that belongs to the server, and a sync path covering it turns every one
    ///     of those files into a local file the server does not have — a removal.
    ///
    ///     Both clients refuse it on their own side too. This is the half that stops it being
    ///     advertised at all, so an admin sees why rather than watching files come and go.
    /// </summary>
    private void ExcludeClientDataFolder(List<SyncPath> syncPaths, List<string> exclusions)
    {
        const string dataDir = NarcoNetConstants.DataDirectoryName;
        string probe = $"{dataDir}/InstalledFiles.json";

        if (!syncPaths.Any(sp => Covers(sp.Path, dataDir)))
        {
            return;
        }

        if (exclusions.Any(pattern => Glob.CreateNoEnd(pattern).IsMatch(probe)))
        {
            return;
        }

        exclusions.Add($"{dataDir}/");

        logger.LogWarning(
            "NarcoNet: a sync path covers '{DataDir}', which is where each client keeps its own NarcoNet state — "
            + "what it installed, staged updates, its settings. Excluding it: syncing it would delete those files "
            + "on every client, since the server has no copy of them. Remove the sync path to silence this.",
            dataDir);
    }

    /// <summary>The reference copy of the defaults, rewritten every start. Never read by NarcoNet.</summary>
    internal const string SampleConfigFileName = "config.yaml.sample";

    /// <summary>
    ///     Header on the sample. Says the three things an admin needs before touching it: what it is
    ///     for, that editing it achieves nothing, and that it will be overwritten.
    /// </summary>
    private static readonly string SampleConfigHeader = ReadResource(SampleHeaderResource);

    /// <summary>
    ///     Write the reference copy of the defaults beside the live config.
    ///
    ///     An existing config.yaml is never overwritten — an admin's sync paths and profiles are
    ///     irreplaceable — which also means they would never see an option a later release added.
    ///     This gives them something to diff against, and rewriting it unconditionally is what stops
    ///     it going stale and quietly describing a version nobody is running.
    ///
    ///     Best effort: a read-only mod folder costs a reference file, and nothing more. It must
    ///     never be the reason a server fails to start.
    /// </summary>
    private async Task WriteSampleConfigAsync(string modPath)
    {
        string samplePath = Path.Combine(modPath, SampleConfigFileName);

        try
        {
            await File.WriteAllTextAsync(samplePath, SampleConfigHeader + DefaultYamlConfig);
            CreatedFileAccess.Apply(samplePath, logger);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("NarcoNet: could not write {Sample} ({Reason}). Reference only; carrying on.",
                SampleConfigFileName, e.Message);
        }
    }

    /// <summary>
    ///     Keep the in-game plugin's own settings file out of every listing.
    ///
    ///     Unlike the data folder this is a single file, and it sits inside somewhere an admin may
    ///     legitimately sync: BepInEx/config holds every mod's settings, and distributing those is a
    ///     supported thing to want. Ours is not one of them — it stores the player's F12 sync-path
    ///     choices, and those decide what is installed. Replacing it would install mods a player
    ///     declined; deleting it, because the server has no copy, would reset every choice at once.
    /// </summary>
    private void ExcludeClientSettingsFile(List<SyncPath> syncPaths, List<string> exclusions)
    {
        if (!syncPaths.Any(sp => Covers(sp.Path, NarcoNetConstants.ClientConfigDirectory)))
        {
            return;
        }

        var added = new List<string>();
        foreach (string settings in NarcoNetConstants.PluginSettingsFiles)
        {
            if (exclusions.Any(pattern => Glob.CreateNoEnd(pattern).IsMatch(settings)))
            {
                continue;
            }

            exclusions.Add(settings);
            added.Add(settings);
        }

        if (added.Count == 0)
        {
            return;
        }

        logger.LogInformation(
            "NarcoNet: a sync path covers '{ConfigDir}', so NarcoNet's own settings file is excluded ({Files}). "
            + "It holds each player's sync-path choices; syncing it would hand everyone the same ones.",
            NarcoNetConstants.ClientConfigDirectory, string.Join(", ", added));
    }

    /// <summary>Gameroot-relative folder the client plugin installs into.</summary>
    private const string PluginDirPath = "BepInEx/plugins/" + NarcoNetConstants.PluginDirectoryName;

    /// <summary>
    /// A file inside the plugin folder, used to test exclusion patterns. Testing the folder itself
    /// would miss the trailing-slash spelling ('.../MadManBeavis-NarcoNet/'), which matches the files
    /// inside but not the bare directory.
    /// </summary>
    private const string PluginProbeFile = PluginDirPath + "/NarcoNet.dll";

    /// <summary>True when <paramref name="ancestor"/> is the path itself or a directory above it.</summary>
    private static bool Covers(string ancestor, string path)
    {
        string normalized = PathHelper.ToUnixPath(ancestor).Trim().TrimEnd('/');

        return normalized.Equals(path, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase);
    }

    private bool ExcludesThePlugin(List<string> exclusions) =>
        exclusions.Any(pattern => Glob.CreateNoEnd(pattern).IsMatch(PluginProbeFile));

    /// <summary>
    /// The folder must exist and hold at least one file. An empty folder advertises nothing, so
    /// clients delete their copy exactly as they would if it were missing.
    /// </summary>
    private bool ServerHoldsThePlugin()
    {
        string full = paths.ResolveFullPath(PluginDirPath);

        try
        {
            return Directory.Exists(full) &&
                   Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Refuse sync paths that would hand clients a whole game-owned directory.
    ///
    /// Removals are computed as "local files the server does not have" (Sync.GetRemovedFiles), so a
    /// directory sync path whose server-side copy is missing or partial tells every client that the
    /// rest of that directory was deleted. For a game-owned folder such as EscapeFromTarkov_Data
    /// that means the client deletes its own engine assemblies and the install is bricked. Servers
    /// very rarely sit inside a game install at all, so this misconfiguration is easy to make.
    ///
    /// Single files under EscapeFromTarkov_Data stay allowed — that is the supported way to ship a
    /// mod's extra assemblies (see the DynamicMaps entries in the config template) and it carries no
    /// mass-deletion surface, since the path covers exactly one file.
    /// </summary>
    private void RejectUnsafeGameDataPath(string path, string fullPath, string configPath)
    {
        string normalized = path.Replace('\\', '/').TrimEnd('/');

        if (normalized is "." or "")
            throw RefuseSyncPath(path, configPath,
                "it targets the game root itself, which would sync your entire game install",
                "Sync the specific folders you want to distribute, e.g. 'BepInEx/plugins'.");

        if (!normalized.Equals(GameDataDirName, StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith(GameDataDirName + "/", StringComparison.OrdinalIgnoreCase))
            return;

        // A path that exists as a directory, or that does not exist and does not even look like a
        // file, is a directory target — the dangerous shape. Anything else is a single file.
        bool isDirectoryTarget = Directory.Exists(fullPath) ||
                                 (!File.Exists(fullPath) && !Path.HasExtension(normalized));

        if (!isDirectoryTarget)
            return;

        throw RefuseSyncPath(path, configPath,
            "it would sync a whole game-owned directory to clients, which can delete their game files",
            $"Target individual files instead, e.g. '{GameDataDirName}/Managed/Unity.VectorGraphics.dll'. " +
            "See the '(Optional) DynamicMaps' entries in the config template for a working example.");
    }

    /// <summary>
    /// Log a refused sync path as a banner before throwing. SPT treats a mod load failure as fatal,
    /// so the server stops — the admin must be able to see which line of which file caused that
    /// without reading a stack trace.
    /// </summary>
    private InvalidOperationException RefuseSyncPath(string path, string configPath, string reason, string remedy)
    {
        logger.LogError(
            "\n" +
            "╔══════════════════════════════════════════════════════════════════════╗\n" +
            "║  NarcoNet: REFUSING TO START — UNSAFE SYNC PATH                      ║\n" +
            "╚══════════════════════════════════════════════════════════════════════╝\n" +
            "  Offending sync path : {Path}\n" +
            "  Config file         : {ConfigFile}\n" +
            "  Why                 : {Reason}.\n" +
            "  Fix                 : {Remedy}\n" +
            "  The server will not start until this sync path is removed or corrected.\n",
            path, configPath, reason, remedy);

        return new InvalidOperationException(
            $"NarcoNet: refusing to start — sync path '{path}' in '{configPath}' is unsafe: {reason}. {remedy}");
    }

    /// <summary>
    /// Warn that a configured sync path does not resolve to anything on disk, pointing at the
    /// SPT 4.1 server directory rename when that is the likely cause.
    /// </summary>
    private void WarnMissingPath(string section, string path, string gameRoot)
    {
        if (IsLegacyServerDirPath(path) && LegacyServerDirIsGone())
        {
            WarnLegacyServerDirPath(section, path);
            return;
        }

        logger.LogWarning(
            "NarcoNet: '{Path}' in '{Section}' does not exist under the game root ({GameRoot}) and will sync nothing.",
            path, section, gameRoot);
    }

    private void WarnLegacyServerDirPath(string section, string path) =>
        logger.LogWarning(
            "NarcoNet: '{Path}' in '{Section}' points at the pre-4.1 '{LegacyServerDir}' server directory, which no longer exists. SPT 4.1 renamed it to '{ServerDir}' — update this path to '{Suggestion}' or it will match nothing.",
            path, section, LegacyServerDirName, ServerDirName, ServerDirName + path[LegacyServerDirName.Length..]);

    /// <summary>
    /// True when no pre-4.1 'SPT' directory exists at the game root, so a config path rooted there
    /// is certainly dead.
    ///
    /// The 4.1 directory is not probed by name. It is called 'spt' under the official
    /// Docker image, so the old two-sided check ("SPT_Runtime present and SPT absent") was false
    /// there and these warnings never fired — exactly where a carried-over 4.0 config is likeliest.
    /// </summary>
    private bool LegacyServerDirIsGone() =>
        !Directory.Exists(Path.Combine(paths.GameRoot, LegacyServerDirName));

    /// <summary>
    /// True when the path is rooted at the pre-4.1 'SPT' server directory.
    /// </summary>
    private static bool IsLegacyServerDirPath(string path) =>
        path.StartsWith(LegacyServerDirName + "/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(LegacyServerDirName + @"\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Migrate old-format paths that used "../" prefix (server-CWD-relative) to
    /// gameroot-relative paths. Also migrates bare "user/" paths to "SPT_Runtime/user/".
    /// </summary>
    private void MigrateOldFormatPaths(ref List<SyncPath> syncPaths, ref List<string> exclusions)
    {
        bool migrated = false;

        // Migrate sync paths
        for (int i = 0; i < syncPaths.Count; i++)
        {
            string path = syncPaths[i].Path;
            string? newPath = MigrateSinglePath(path);
            if (newPath == null) continue;

            syncPaths[i] = syncPaths[i] with { Path = newPath, Name = syncPaths[i].Name == path ? newPath : syncPaths[i].Name };
            migrated = true;
        }

        // Migrate exclusions
        for (int i = 0; i < exclusions.Count; i++)
        {
            string? newExclusion = MigrateSinglePath(exclusions[i]);
            if (newExclusion == null) continue;

            exclusions[i] = newExclusion;
            migrated = true;
        }

        if (migrated)
        {
            logger.LogWarning("NarcoNet config uses deprecated '../' path format. Paths have been automatically migrated to gameroot-relative format. Please update your config file to use the new format (e.g., 'BepInEx/plugins' instead of '../BepInEx/plugins', 'SPT_Runtime/user/mods' instead of 'user/mods').");
        }
    }

    /// <summary>
    /// Migrate a single path from old format to new format.
    /// Returns null if no migration is needed.
    /// </summary>
    private static string? MigrateSinglePath(string path)
    {
        // Strip ../ or ..\ prefix
        if (path.StartsWith("../") || path.StartsWith(@"..\"))
        {
            return path.Substring(3);
        }

        // Bare "user/" paths need the server directory prefix (they were relative to the server CWD)
        if (path.StartsWith("user/") || path.StartsWith(@"user\"))
        {
            return ServerDirName + "/" + path;
        }

        return null;
    }

    /// <summary>
    /// Insert the missing 'syncPaths:' key before the first list item in the YAML content.
    /// Handles broken configs generated between v1.0.13 and the fix.
    /// </summary>
    private static string InsertSyncPathsKey(string yamlContent)
    {
        var lines = yamlContent.Split('\n').ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].TrimStart();
            // Stop at exclusions: — only insert before sync path items
            if (trimmed.StartsWith("exclusions:"))
                break;
            if (trimmed.StartsWith("- "))
            {
                lines.Insert(i, "syncPaths:");
                break;
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// YAML config structure for deserialization
    /// </summary>
    [UsedImplicitly]
    private class YamlConfig
    {
        // ReSharper disable UnusedAutoPropertyAccessor.Local
        public List<object>? SyncPaths { get; set; }
        public List<string>? Exclusions { get; set; }
        public Dictionary<object, object>? Profiles { get; set; }
        public bool StrictPaths { get; set; }
        public YamlUpload? Upload { get; set; }
        // ReSharper restore UnusedAutoPropertyAccessor.Local
    }

    private class YamlUpload
    {
        // ReSharper disable UnusedAutoPropertyAccessor.Local
        public bool Enabled { get; set; }
        public int MaxArchiveSizeMb { get; set; }
        // ReSharper restore UnusedAutoPropertyAccessor.Local
    }
}
