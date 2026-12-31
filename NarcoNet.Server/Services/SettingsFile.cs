using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     The rules in settings.yaml, read again whenever the file changes. A mistake keeps the last rules
///     that could be read, so that saving half of it does not take a lock away from anyone.
/// </summary>
[Injectable(InjectionType.Singleton)]
public class SettingsFile(ILogger<SettingsFile> logger, ServerPathService paths)
{
    public const string FileName = "settings.yaml";

    private readonly Lock _gate = new();
    private SettingsConfig? _config;
    private (DateTime Written, long Length)? _read;
    private (DateTime Written, long Length)? _reported;

    /// <summary>
    ///     The rules as they are now. Without the file there are none. Null only when there is a file
    ///     that could never be read.
    /// </summary>
    /// <param name="profiles">The names of the profiles in config.yaml.</param>
    public virtual SettingsConfig? Current(IReadOnlyCollection<string> profiles)
    {
        lock (_gate)
        {
            var file = new FileInfo(Path.Combine(paths.ModFolder, FileName));
            (DateTime, long) version = file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;

            if (_read == version)
            {
                return _config;
            }

            try
            {
                _config = file.Exists ? Read(file.FullName, profiles) : SettingsConfig.Empty;
                _read = version;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Report(version, e.Message);
            }

            return _config;
        }
    }

    private SettingsConfig Read(string path, IReadOnlyCollection<string> profiles)
    {
        string text = File.ReadAllText(path);
        if (text.Length == 0 && _config is not null)
        {
            // What an editor leaves for a moment while it saves.
            throw new InvalidOperationException("the file is empty. Delete it if there should be no rules");
        }

        SettingsConfig config = SettingsReader.Read(text, profiles);
        if (config.UnknownGroups.Count > 0)
        {
            logger.LogWarning(
                "NarcoNet: {File} has rules for {Groups}, which config.yaml does not have. They are left out. "
                + "A new group counts after a restart of the server.",
                FileName, string.Join(", ", config.UnknownGroups.Select(name => $"'{name}'")));
        }

        return config;
    }

    private void Report((DateTime, long) version, string reason)
    {
        if (_reported == version)
        {
            return;
        }

        _reported = version;
        logger.LogError(
            "NarcoNet: could not read {File}: {Reason} {Consequence}",
            FileName, reason,
            _config is null
                ? "Players keep the rules they had until this is corrected."
                : "The last rules that could be read stay in use.");
    }
}
