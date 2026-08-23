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

    private const string DefaultConfigHeader = """
                                             # ╔══════════════════════════════════════════════════════════════════════╗
                                             # ║                    NarcoNet Configuration                            ║
                                             # ║          Sync mods & plugins from SPT server to clients              ║
                                             # ╚══════════════════════════════════════════════════════════════════════╝
                                             #
                                             # SPT 4.1 Folder Structure:
                                             #   C:\SPT\                  <- Game root (EscapeFromTarkov.exe)
                                             #   ├── BepInEx\             <- Client-side mods (synced to clients)
                                             #   │   ├── plugins\         <- Client plugins
                                             #   │   ├── patchers\        <- Client patchers
                                             #   │   └── config\          <- Client configs
                                             #   └── SPT_Runtime\         <- Server directory
                                             #       ├── SPT.Server.exe
                                             #       └── user\mods\       <- Server-side mods
                                             #
                                             # NOTE: SPT 4.1 renamed the server directory from 'SPT' to 'SPT_Runtime'.
                                             #       If you carried a config over from SPT 4.0, update any 'SPT/...'
                                             #       paths to 'SPT_Runtime/...' — the old ones no longer match anything
                                             #       and the affected paths will silently sync nothing.
                                             #
                                             # NOTE: always write 'SPT_Runtime', including in exclusions, even if your
                                             #       server's directory is called something else. The official Docker
                                             #       image installs to /opt/spt, and NarcoNet translates for you — so
                                             #       one config file works on Windows and in a container alike.
                                             #       Set NARCONET_SERVER_DIR if you need to override the detection.
                                             #
                                             # Path Reference Rules:
                                             #   - All paths are relative to the game root folder (where EscapeFromTarkov.exe lives)
                                             #   - Use forward slashes only
                                             #
                                             # Examples:
                                             #   "BepInEx/plugins"           -> C:\SPT\BepInEx\plugins
                                             #   "SPT_Runtime/user/mods"     -> C:\SPT\SPT_Runtime\user\mods
                                             #   "BepInEx/config"            -> C:\SPT\BepInEx\config

                                             syncPaths:
                                               # Client-side mods (in game root)
                                               - BepInEx/plugins
                                               - BepInEx/patchers

                                               # ── Syncing mod settings (BepInEx/config) ──
                                               #
                                               # Off by default, because most of what lives there is personal: keybinds,
                                               # HUD placement, graphics toggles. Handing everyone the host's copy is
                                               # rarely what anyone wants.
                                               #
                                               # It is worth turning on when a mod only behaves if the whole server
                                               # agrees on its settings — bot difficulty, loot tables, raid timers. Two
                                               # ways to do it, and the second is almost always the better one.
                                               #
                                               # NarcoNet's own settings file is never synced either way. It holds each
                                               # player's sync-path choices, so sharing it would hand everyone the same
                                               # ones. Excluded automatically; you do not need to list it.
                                               #
                                               # 1. Individual files — recommended. Name only the settings that have to
                                               #    match, and every other config stays the player's own:
                                               #
                                               # - name: "SAIN difficulty"
                                               #   path: BepInEx/config/SAIN.cfg
                                               #   optional: true          # on by default, but a player may untick it
                                               #   restartRequired: true   # BepInEx reads settings once, at startup
                                               #
                                               # 2. The whole folder — blunt. Every mod's settings become the host's,
                                               #    and a player's own edits are replaced on the next sync. Use the
                                               #    per-path exclusions to carve out anything personal:
                                               #
                                               # - name: "Mod settings"
                                               #   path: BepInEx/config
                                               #   optional: true
                                               #   restartRequired: true
                                               #   exclusions:
                                               #     - BepInEx.cfg                     # BepInEx itself, per-machine
                                               #     - com.fika.core.cfg               # Fika, holds per-player values
                                               #
                                               # Either way: a file you sync and later delete from the server is
                                               # removed from clients too, so the mod falls back to its own defaults
                                               # rather than keeping the last settings you sent.

                                               # Server-side mods
                                               - name: "(Optional) Server mods"
                                                 path: SPT_Runtime/user/mods
                                                 # false = OPT-IN: offered to players, unticked, in the F12 menu. It is
                                                 # still advertised, so a player can switch it on for themselves; set it
                                                 # to true to sync it to everyone by default. To withhold a path from
                                                 # players entirely, comment it out rather than disabling it.
                                                 enabled: false
                                                 optional: false          # If true, on by default but the player may untick it
                                                 enforced: false          # If true, client cannot opt out via local exclusions
                                                 silent: false            # If true, updates without showing UI
                                                 restartRequired: false   # If true, prompts client to restart after update
                                                 # A sync path may carry its own exclusions. Each one gets the path put in
                                                 # front of it, so 'NarcoNet-Server/data' here means
                                                 # 'SPT_Runtime/user/mods/NarcoNet-Server/data'. Wildcards keep their
                                                 # usual meaning below that point: '**/logs' matches a 'logs' folder at
                                                 # any depth under SPT_Runtime/user/mods — mod1/logs, mod1/src/logs — and
                                                 # a 'logs' anywhere else, such as BepInEx/plugins/mod1/logs, is left
                                                 # alone. Identical to writing the full pattern in the 'exclusions'
                                                 # section further down; it just stays next to the path it belongs to.
                                                 exclusions:
                                                   # NarcoNet's own diagnostic dump and config backups. Regenerated
                                                   # constantly, so without this every client re-downloads them forever.
                                                   # NarcoNet excludes these itself, under whatever name the mod folder
                                                   # actually has — the entries are here to be seen, not to be needed.
                                                   - NarcoNet-Server/data
                                                   - NarcoNet-Server/config.*.bak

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
                                               #
                                               # BEFORE enabling any entry below, the file must exist ON THE
                                               # SERVER at the same path relative to the game root. If your
                                               # server does not sit inside a game install (e.g. Docker), create
                                               # EscapeFromTarkov_Data/Managed/ next to SPT_Runtime/ and put the
                                               # files there. Enabling an entry whose server-side file is missing
                                               # will DELETE that file on every client that has it.

                                               # DynamicMaps — needs both of these alongside BepInEx/plugins/mpstark-dynamicmaps/
                                               - name: "(Optional) DynamicMaps — Unity.VectorGraphics"
                                                 path: EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll
                                                 enabled: false           # Set to true once the file exists on the server
                                                 enforced: false
                                                 silent: false
                                                 restartRequired: true    # Loaded by the game — only applies after a restart

                                               - name: "(Optional) DynamicMaps — Unity.InternalAPIEngineBridge.003"
                                                 path: EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll
                                                 enabled: false           # Set to true once the file exists on the server
                                                 enforced: false
                                                 silent: false
                                                 restartRequired: true    # Loaded by the game — only applies after a restart

                                             """;

    /// <summary>
    /// The profiles section, kept separate so it can also be appended to an existing config
    /// that predates profiles. Splitting it here means the appended block and the shipped
    /// template can never drift apart.
    /// </summary>
    internal const string DefaultProfilesSection = """
                                             # ═══════════════════════════════════════════════════════════════════════
                                             # PROFILES
                                             # ═══════════════════════════════════════════════════════════════════════
                                             #
                                             # A profile lets one kind of client sync a different set of files. A client
                                             # picks one with the NARCONET_PROFILE environment variable, e.g. in
                                             # docker-compose.yml:
                                             #
                                             #   environment:
                                             #     - NARCONET_PROFILE=headless
                                             #
                                             # A Fika headless with no NARCONET_PROFILE set asks for "headless"
                                             # automatically, so the profile below applies with no client-side setup.
                                             #
                                             # KEEP THE "headless" PROFILE. A raid host refuses to sync without it,
                                             # because the configuration above is a player's mod list and some of it
                                             # stops a headless hosting raids. There is no way to skip this check —
                                             # what goes in the profile is your business, but there has to be one.
                                             #
                                             # Profiles INHERIT everything above and state only their differences, so an
                                             # exclusion added for every client does not have to be repeated here.
                                             # "default" is reserved — it is the configuration above.
                                             #
                                             # The server lists its profiles at startup and logs which one each client
                                             # used, so "docker logs" shows whether your headless got this one. You can
                                             # also check with:  curl -k https://<server>:6969/narconet/profiles

                                             profiles:
                                               headless:
                                                 exclusions:
                                                   add:
                                                     # ── Required ─────────────────────────────────────────────────────
                                                     # A headless has these files; your server does not. Anything a
                                                     # client holds that the server lacks counts as deleted, and
                                                     # 'Delete Removed Files' is ON by default — so without an
                                                     # exclusion they are removed and the headless can no longer host
                                                     # raids.
                                                     #
                                                     # They are also in the shared exclusions above, which is what
                                                     # protects a headless today. Repeated here so the headless stays
                                                     # safe if you ever trim that shared list (they look Fika-specific,
                                                     # and a non-Fika server is tempted to drop them). Duplicates are
                                                     # collapsed, so this costs nothing.
                                                     - BepInEx/plugins/Fika/Fika.Headless*
                                                     - BepInEx/plugins/Fika/LICENSE-HEADLESS*

                                                     # FILES YOU DO NOT WANT TO EXCLUDE FROM THE HEADLESS BECAUSE THEY
                                                     # ARE NEEDED...
                                                     # DO NOT EXCLUDE THOSE or the mod will not work with Fika
                                                     # - BepInEx/plugins/SamSWAT.TimeWeatherChanger
                                                     # - BepInEx/plugins/SamSWAT.TimeWeatherChanger.Fika

                                                     # ── Examples ─────────────────────────────────────────────────────
                                                     # Client-side mods a dedicated raid host has no use for: UI, HUD,
                                                     # visual and quality-of-life plugins. This list comes from a real
                                                     # server and is only a starting point — trim it, or add to it, to
                                                     # match the mods you actually run.
                                                     #
                                                     # Check these against your own BepInEx/plugins from time to time.
                                                     # Mod authors rename folders — DynamicMaps became
                                                     # 'mpstark-dynamicmaps' — and an entry naming a folder that no
                                                     # longer exists silently excludes nothing, which is how a client
                                                     # plugin ends up on a headless. Case does not matter; the name does.
                                                     - BepInEx/plugins/AirFilterQOLClientMod.dll
                                                     - BepInEx/plugins/AllQuestsCheckmarks/
                                                     - BepInEx/plugins/AmandsSense/
                                                     - BepInEx/plugins/BorkelRNVG/
                                                     - BepInEx/plugins/BringBackConcussion.dll
                                                     - BepInEx/plugins/CaliberUnderName.dll
                                                     - BepInEx/plugins/CloudSix/
                                                     - BepInEx/plugins/com.swiftxp.spt.showmethemoney/
                                                     - BepInEx/plugins/com.swiftxp.spt.showmethemoney.quicksell/
                                                     - BepInEx/plugins/ContinuousHealing.dll
                                                     - BepInEx/plugins/Deminvincibility.dll
                                                     - BepInEx/plugins/DrakiaXYZ-GildedKeyStorage-Client.dll
                                                     - BepInEx/plugins/mpstark-dynamicmaps
                                                     - SPT_Runtime/user/mods/mpstark-dynamicmaps   # only matters if you sync server mods
                                                     - BepInEx/plugins/flir.*
                                                     - BepInEx/plugins/dvize.GTFO
                                                     - BepInEx/plugins/flir.IncreaseLookDirection/
                                                     - BepInEx/plugins/FOVFix.dll
                                                     - BepInEx/plugins/Gaylatea-UseLooseLoot.dll
                                                     - BepInEx/plugins/HallOfFameImprovements.dll
                                                     - BepInEx/plugins/HandsAreNotBusy.dll
                                                     - BepInEx/plugins/headshotdarkness/
                                                     - BepInEx/plugins/HealingAutoCancel.dll
                                                     - BepInEx/plugins/HollywoodFX/
                                                     - BepInEx/plugins/HollywoodGraphics/
                                                     - BepInEx/plugins/MedEffectsHUD/
                                                     - BepInEx/plugins/MoxoPixel.MenuOverhaul/
                                                     - BepInEx/plugins/SkillDistribution-Client.dll
                                                     - BepInEx/plugins/SPTPropaneRemover.dll
                                                     - BepInEx/plugins/Tetris.DeHazardifier.dll
                                                     - BepInEx/plugins/Tosox.ChamberAmmoInfo.dll
                                                     - BepInEx/plugins/Tosox.DynamicItemWeights/
                                                     - BepInEx/plugins/Tosox.DynamicItemWeights.dll
                                                     - BepInEx/plugins/Tyfon.HideoutInProgress.dll
                                                     - BepInEx/plugins/VisualAssist/
                                                     - BepInEx/plugins/DrakiaXYZ-QuestTracker
                                                     - BepInEx/plugins/IcyClawz.MunitionsExpert.dll
                                                     - BepInEx/plugins/Kaeno-TraderScrolling.dll
                                                     - BepInEx/Plugins/NerfBotGrenades.dll
                                                     - BepInEx/plugins/Terkoiz.Skipper.dll
                                                     - BepInEx/plugins/ChouUn.Iof.dll
                                                     - BepInEx/plugins/acidphantasm-stattrack/
                                                     - BepInEx/plugins/InteractableExfilsAPI/

                                             """;

    private const string DefaultConfigExclusions = """
                                             # Exclusions prevent specific files/patterns from being synced
                                             #
                                             # Glob Pattern Examples:
                                             #   **/*.log           - All .log files in any subdirectory
                                             #   **/cache           - All 'cache' folders anywhere
                                             #   **/node_modules    - All 'node_modules' folders (recursive)
                                             #   SPT_Runtime/user/mods/*/logs - 'logs' folder in any immediate subdirectory
                                             #   **/*.{js,map}      - All .js and .map files anywhere
                                             #   mod-name/**        - Everything inside 'mod-name' folder
                                             #
                                             # Special Characters:
                                             #   *    - Matches any characters except /
                                             #   **   - Matches any characters including / (recursive)
                                             #   ?    - Matches exactly one character
                                             #   [abc] - Matches any character in brackets
                                             #   {a,b} - Matches any pattern in braces
                                             #
                                             # All paths are relative to the game root folder
                                             exclusions:
                                               # SPT Core (never sync)
                                               - BepInEx/plugins/spt
                                               - BepInEx/patchers/spt-prepatch.dll
                                               # NarcoNet's own plugin. Excluded, so clients update it
                                               # themselves. Comment out to push updates from the server —
                                               # that needs a copy here, and without one NarcoNet puts the
                                               # exclusion back so clients never lose what they sync with.
                                               - BepInEx/plugins/MadManBeavis-NarcoNet

                                               # sain auto generates those files and modifies them
                                               - BepInEx/plugins/SAIN/BotTypes.json
                                               - BepInEx/plugins/SAIN/EditorDefaults.json
                                               - BepInEx/plugins/SAIN/Presets/ConfigSettings.json
                                               - BepInEx/plugins/SAIN/Default Bot Config Values/Santa Claus.json

                                               # Fika Headless
                                               - BepInEx/plugins/Fika/Fika.Headless*
                                               - BepInEx/plugins/Fika/LICENSE-HEADLESS*

                                               # Common client mod data folders
                                               - BepInEx/plugins/DrakiaXYZ-QuestTracker/config/*
                                               - BepInEx/plugins/DanW-SPTQuestingBots/log
                                               - BepInEx/plugins/kmyuhkyuk-EFTApi/cache

                                               # Common server mod data folders
                                               - SPT_Runtime/user/mods/SPT-Realism/ProfileBackups
                                               - SPT_Runtime/user/mods/fika-server/types
                                               - SPT_Runtime/user/mods/fika-server/cache
                                               - SPT_Runtime/user/mods/zzDrakiaXYZ-LiveFleaPrices/config
                                               - SPT_Runtime/user/mods/ExpandedTaskText/src/**/cache.json
                                               - SPT_Runtime/user/mods/leaves-loot_fuckery/output
                                               - SPT_Runtime/user/mods/zz_guiltyman-addmissingquestweaponrequirements/log.log
                                               - SPT_Runtime/user/mods/zz_guiltyman-addmissingquestweaponrequirements/user/logs
                                               - SPT_Runtime/user/mods/acidphantasm-progressivebotsystem/logs

                                               # Admin/Dev exclusions (use .nosync marker files)
                                               - "**/*.nosync"              # Any file ending in .nosync
                                               - "**/*.nosync.txt"          # Any .nosync.txt file

                                               # Development files (recursive patterns)
                                               - SPT_Runtime/user/mods/**/.git          # All .git folders in server mods
                                               - SPT_Runtime/user/mods/**/node_modules  # All node_modules folders
                                               - SPT_Runtime/user/mods/**/*.js          # All JavaScript files (recursive)
                                               - SPT_Runtime/user/mods/**/*.js.map      # All source maps (recursive)
                                               - SPT_Runtime/user/mods/**/*.ts          # All TypeScript source files
                                               - "**/src/**/*.ts"               # All TS files in any 'src' folder

                                               # Log files (pattern matching)
                                               - "**/*.log"                 # All .log files anywhere
                                               - "**/logs/**"               # All files in any 'logs' folder
                                               - "**/log/**"                # All files in any 'log' folder

                                               # Cache and temporary files
                                               - "**/cache/**"              # All files in any 'cache' folder
                                               - "**/temp/**"               # All files in any 'temp' folder
                                               - "**/*.tmp"                 # All temporary files
                                               - "**/*.cache"               # All cache files

                                               # Windows metadata
                                               - "**/*:Zone.Identifier"     # Windows download zone markers

                                             # ═══════════════════════════════════════════════════════════════════════
                                             # GLOB PATTERN QUICK REFERENCE
                                             # ═══════════════════════════════════════════════════════════════════════
                                             #
                                             # Pattern Matching Wildcards:
                                             #   *        Matches any characters EXCEPT / (single directory level)
                                             #   **       Matches any characters INCLUDING / (multiple directory levels)
                                             #   ?        Matches exactly ONE character
                                             #   [abc]    Matches any character in brackets: a, b, or c
                                             #   [a-z]    Matches any character in range: a through z
                                             #   {a,b}    Matches either pattern: a OR b
                                             #
                                             # Real-World Examples:
                                             #
                                             #   *.dll                        # Only .dll files in root (not subdirectories)
                                             #   **/*.dll                     # All .dll files recursively in any subdirectory
                                             #   SPT_Runtime/user/mods/*/config.json  # config.json in immediate subdirectories only
                                             #   SPT_Runtime/user/mods/**/config.json # config.json in any nested subdirectory
                                             #   **/{logs,cache}              # Any folder named 'logs' OR 'cache' anywhere
                                             #   **/*.{log,txt}               # All .log OR .txt files anywhere
                                             #   mod-??.dll                   # Matches: mod-01.dll, mod-ab.dll (2 chars)
                                             #   config-[0-9].json            # Matches: config-0.json through config-9.json
                                             #   !important.dll               # Negation - INCLUDE this file (override exclusion)
                                             #
                                             # Common Use Cases:
                                             #
                                             #   Exclude all logs:             - "**/*.log"
                                             #   Exclude specific mod:         - "SPT_Runtime/user/mods/problem-mod/**"
                                             #   Exclude all node_modules:     - "**/node_modules/**"
                                             #   Exclude TypeScript sources:   - "**/*.ts"
                                             #   Exclude development folders:  - "**/{.git,node_modules,src}/**"
                                             #   Exclude backup files:         - "**/*.{bak,backup,old}"
                                             #   Exclude cache anywhere:       - "**/cache/**"
                                             #
                                             # Pro Tips:
                                             #   - Use quotes around patterns with special chars: "**/*.{js,ts}"
                                             #   - All paths are relative to the game root folder
                                             #   - Test patterns carefully - they match anywhere in the path
                                             #   - More specific patterns = better performance
                                             #   - Order doesn't matter - all patterns are checked
                                             # ═══════════════════════════════════════════════════════════════════════
                                             """;


    /// <summary>
    /// The config written when a server has none yet.
    /// </summary>
    internal const string DefaultYamlConfig =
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

        (List<SyncPath> rawSyncPaths, List<string> exclusions, Dictionary<string, ProfileOverride> profiles) =
            await LoadConfigFileAsync(configPath);

        // Migrate old-format paths (with ../ prefix) to gameroot-relative paths
        MigrateOldFormatPaths(ref rawSyncPaths, ref exclusions);

        ValidateConfig(rawSyncPaths, exclusions, profiles, configPath);

        ExcludeOwnGeneratedFiles(modPath, rawSyncPaths, exclusions);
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
        List<SyncPath> tombstones = ResolveTombstones(modPath, rawSyncPaths);

        // Sorted longest-first, so a more specific path claims its files before the catch-all above it.
        var syncPaths = rawSyncPaths.Concat(tombstones).OrderByDescending(sp => sp.Path.Length).ToList();

        return new NarcoNetConfig
        {
            SyncPaths = syncPaths,
            Exclusions = exclusions,
            Profiles = profiles,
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
    private List<SyncPath> ResolveTombstones(string modPath, List<SyncPath> configured)
    {
        string recordPath = Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName, ServedPaths.FileName);

        try
        {
            List<ServedPath> previous = [];
            if (File.Exists(recordPath))
            {
                previous = JsonSerializer.Deserialize<List<ServedPath>>(File.ReadAllText(recordPath)) ?? [];
            }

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
    /// brand new servers — every existing one would keep sending its headless the full client mod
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

    /// <summary>
    /// Load config file based on extension
    /// </summary>
    private async Task<(List<SyncPath> syncPaths, List<string> exclusions, Dictionary<string, ProfileOverride> profiles)>
        LoadConfigFileAsync(string configPath)
    {
        string extension = Path.GetExtension(configPath).ToLowerInvariant();
        string configText = await File.ReadAllTextAsync(configPath);

        return extension switch
        {
            ".yaml" or ".yml" => LoadYamlConfig(configText),
            ".json" or ".jsonc" => LoadJsonConfig(configText),
            _ => throw new NotSupportedException($"Unsupported config format: {extension}")
        };
    }

    /// <summary>
    /// Load YAML configuration
    /// </summary>
    internal (List<SyncPath>, List<string>, Dictionary<string, ProfileOverride>) LoadYamlConfig(string yamlContent)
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

        return (syncPaths, allExclusions, ParseYamlProfiles(config.Profiles));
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

                    var enabledValue = true;
                    if (dict.TryGetValue("enabled", out object? e))
                    {
                        enabledValue = e switch
                        {
                            bool b => b,
                            string s2 => bool.Parse(s2),
                            _ => true
                        };
                    }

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
                        Optional: optionalValue
                    ), ReadScopedExclusions(dict, path!));
                }
            default:
                throw new InvalidOperationException(
                    $"NarcoNet: unsupported syncPath entry '{item}'. Use a path string or an object with a 'path' key.");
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
    private (List<SyncPath>, List<string>, Dictionary<string, ProfileOverride>) LoadJsonConfig(string jsonContent)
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
                            rawSyncPaths.Add(new SyncPath(
                                Path: path,
                                Name: obj["name"]?.GetValue<string>() ?? path,
                                Enabled: obj["enabled"]?.GetValue<bool>() ?? true,
                                Enforced: obj["enforced"]?.GetValue<bool>() ?? false,
                                Silent: obj["silent"]?.GetValue<bool>() ?? false,
                                RestartRequired: obj["restartRequired"]?.GetValue<bool>() ?? true,
                                Optional: obj["optional"]?.GetValue<bool>() ?? false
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
        return (rawSyncPaths, exclusions, new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer));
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
    private const string SampleConfigHeader = """
                                              # ─────────────────────────────────────────────────────────────────────────
                                              #  NarcoNet — SAMPLE CONFIG.  This file is a reference, not your settings.
                                              #
                                              #  NarcoNet never reads this file. Editing it does nothing, and it is
                                              #  rewritten from scratch every time the server starts.
                                              #
                                              #  It is the complete, documented set of options for the version you have
                                              #  installed. Your real settings are in config.yaml next to it, which is
                                              #  never overwritten — so options added in a later NarcoNet release would
                                              #  otherwise be invisible to you. Compare the two after an update to see
                                              #  what is new, and copy across anything you want.
                                              # ─────────────────────────────────────────────────────────────────────────

                                              """;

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
        // ReSharper restore UnusedAutoPropertyAccessor.Local
    }
}
