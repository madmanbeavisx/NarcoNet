using System.Text.Json;

using Microsoft.Extensions.Logging;

using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     The players Fika's own settings name as admins.
///
///     Read from the file, so NarcoNet needs no reference to Fika, and read again whenever it
///     changes. A file that cannot be read keeps the last list: Fika rewrites it while the server
///     runs, and a half-written one must not take the admins' mods away.
/// </summary>
[Injectable(InjectionType.Singleton)]
public class FikaAdminList(ILogger<FikaAdminList> logger, ServerPathService paths)
{
    private static readonly JsonDocumentOptions Lenient = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Lock _gate = new();
    private IReadOnlySet<string>? _admins;
    private (DateTime Written, long Length)? _read;
    private (DateTime Written, long Length)? _reported;

    /// <summary>The admins' profile IDs, or null when no list could ever be read.</summary>
    public virtual IReadOnlySet<string>? Current()
    {
        lock (_gate)
        {
            var file = new FileInfo(paths.ResolveFullPath($"{NarcoNetConstants.FikaServerSettings}/fika.jsonc"));
            (DateTime, long) version = file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;

            if (_read == version)
            {
                return _admins;
            }

            try
            {
                _admins = Parse(File.ReadAllText(file.FullName));
                _read = version;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or KeyNotFoundException)
            {
                Report(version, file.FullName, e.Message);
            }

            return _admins;
        }
    }

    private static HashSet<string> Parse(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text, Lenient);

        return document.RootElement.GetProperty("server").GetProperty("adminIds").EnumerateArray()
            .Select(id => id.GetString() ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void Report((DateTime, long) version, string file, string reason)
    {
        if (_reported == version)
        {
            return;
        }

        _reported = version;
        logger.LogWarning(
            "NarcoNet: could not read the admins from Fika's settings '{File}' ({Reason}). {Consequence}",
            file, reason,
            _admins is null
                ? "Nobody gets a 'fikaAdmins' profile until this works."
                : "The last list that could be read stays in use.");
    }
}
