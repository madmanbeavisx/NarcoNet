using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     Owns the game root, the mod folder and the server-directory alias. The single place that
///     turns a canonical config path into an on-disk one, and an on-disk path back into the
///     canonical form clients receive.
///
///     Singleton because detection runs once and every consumer must agree on the answer.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton)]
public class ServerPathService
{
    /// <summary>Overrides detection when set. For a layout we have not met.</summary>
    public const string ServerDirEnvVar = "NARCONET_SERVER_DIR";

    /// <summary>How the layout was worked out; logged once so a surprise is diagnosable.</summary>
    internal enum DetectionSource
    {
        ModFolder,
        WorkingDirectory,
    }

    internal readonly record struct Layout(ServerDirAlias Alias, string? ModFolder, DetectionSource Source);

    public ServerDirAlias Alias { get; }

    /// <summary>Absolute path of the mod's own folder, where config.yaml and the data dump live.</summary>
    public string ModFolder { get; }

    public string GameRoot => Alias.GameRoot;
    public string ActualServerDir => Alias.ActualServerDir;
    public bool IsAliased => Alias.IsAliased;

    public string ToDisk(string canonical) => Alias.ToDisk(canonical);
    public string ToCanonical(string disk) => Alias.ToCanonical(disk);
    public string ResolveFullPath(string canonical) => Alias.ResolveFullPath(canonical);
    public bool IsDiskSpelling(string path) => Alias.IsDiskSpelling(path);

    [UsedImplicitly]
    public ServerPathService(ILogger<ServerPathService> logger)
    {
        string cwd = Directory.GetCurrentDirectory();
        Layout layout = Detect(Environment.GetEnvironmentVariable(ServerDirEnvVar), TryGetAssemblyDirectory(), cwd);

        Alias = layout.Alias;
        ModFolder = layout.ModFolder ?? ScanForModFolder(cwd) ?? cwd;

        logger.LogDebug("Game root '{GameRoot}', server directory '{ServerDir}', mod folder '{ModFolder}' (via {Source})",
            GameRoot, ActualServerDir, ModFolder, layout.Source);

        if (IsAliased)
        {
            // Silent aliasing would be horrible to debug: an admin seeing SPT_Runtime paths in the
            // logs needs to know they are not what is being read from disk.
            logger.LogInformation(
                "NarcoNet: server directory is '{ActualDir}'; serving clients canonical '{CanonicalDir}' paths.",
                ActualServerDir, ServerDirAlias.CanonicalServerDir);

            if (Directory.Exists(Path.Combine(GameRoot, ServerDirAlias.CanonicalServerDir)))
            {
                logger.LogWarning(
                    "NarcoNet: the game root also contains a directory named '{CanonicalDir}', which is not the server " +
                    "directory this server is running from ('{ActualDir}'). It is shadowed and nothing will be read from it.",
                    ServerDirAlias.CanonicalServerDir, ActualServerDir);
            }
        }
    }

    private ServerPathService(ServerDirAlias alias, string modFolder)
    {
        Alias = alias;
        ModFolder = modFolder;
    }

    /// <summary>Fixed layout, for tests.</summary>
    internal static ServerPathService ForRoot(string gameRoot, string? serverDirName = null, string? modFolder = null)
    {
        var alias = new ServerDirAlias(gameRoot, serverDirName ?? ServerDirAlias.CanonicalServerDir);
        return new ServerPathService(
            alias, modFolder ?? Path.Combine(alias.GameRoot, alias.ActualServerDir, "user", "mods", "NarcoNet-Server"));
    }

    /// <summary>
    ///     Work out the game root and the real server directory name.
    ///
    ///     '&lt;gameRoot&gt;/&lt;serverDir&gt;/user/mods/&lt;ModFolder&gt;' is SPT's mod-loader contract rather than a
    ///     deployment convention — the server finds this mod by scanning exactly that shape — so up 3
    ///     is the server directory and up 4 the game root. It cannot be wrong in a process where the
    ///     mod is running. The 'user/mods' names are still checked, so an unexpected layout falls
    ///     back instead of guessing.
    ///
    ///     The working-directory fallback reproduces the pre-alias behaviour and still yields a name,
    ///     since the server's working directory is the server directory.
    /// </summary>
    internal static Layout Detect(string? envServerDir, string? modFolder, string cwd)
    {
        if (!string.IsNullOrWhiteSpace(modFolder) &&
            TrySplitModFolder(modFolder, out string serverDir, out string gameRoot))
        {
            return new Layout(
                new ServerDirAlias(gameRoot, envServerDir ?? Path.GetFileName(serverDir)),
                Path.GetFullPath(modFolder),
                DetectionSource.ModFolder);
        }

        string fullCwd = Path.GetFullPath(cwd);
        return new Layout(
            new ServerDirAlias(Path.Combine(fullCwd, ".."), envServerDir ?? Path.GetFileName(fullCwd)),
            null,
            DetectionSource.WorkingDirectory);
    }

    private static bool TrySplitModFolder(string modFolder, out string serverDir, out string gameRoot)
    {
        serverDir = gameRoot = string.Empty;

        var dir = new DirectoryInfo(Path.GetFullPath(modFolder));
        DirectoryInfo? mods = dir.Parent;
        DirectoryInfo? user = mods?.Parent;
        DirectoryInfo? server = user?.Parent;
        DirectoryInfo? root = server?.Parent;

        if (mods is null || user is null || server is null || root is null ||
            !mods.Name.Equals("mods", StringComparison.OrdinalIgnoreCase) ||
            !user.Name.Equals("user", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        serverDir = server.FullName;
        gameRoot = root.FullName;
        return true;
    }

    /// <summary>
    ///     NarcoNet deploys flat into its mod folder, so the assembly directory is the mod folder.
    ///     Empty for an assembly loaded from memory, which is why the caller has a fallback.
    /// </summary>
    private static string? TryGetAssemblyDirectory()
    {
        try
        {
            string location = typeof(ServerPathService).Assembly.Location;
            return string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Last resort when the assembly location is unavailable: find our folder by name.</summary>
    private static string? ScanForModFolder(string cwd)
    {
        try
        {
            string mods = Path.Combine(cwd, "user", "mods");
            return !Directory.Exists(mods)
                ? null
                : Directory.GetDirectories(mods, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(dir => Path.GetFileName(dir).Contains("narconet", StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
