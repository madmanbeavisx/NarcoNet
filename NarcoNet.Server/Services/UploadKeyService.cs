using System.Security.Cryptography;
using System.Text;

using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     The key an admin must present to install mods over the API.
///
///     Kept in a file rather than the config so it is never in something an admin pastes for help,
///     and so losing it costs a restart rather than an edit. Delete the file and the next start
///     mints another and says so — that is the whole rotation story, and it is enough for a
///     credential only ever held by the person who administers the server.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton)]
[UsedImplicitly]
public class UploadKeyService(ILogger<UploadKeyService> logger)
{
    /// <summary>Sits in the data folder, which is never served — see ConfigService and SyncService.</summary>
    internal const string FileName = "upload-key.txt";

    /// <summary>256 bits. Long enough that guessing is not a threat worth rate-limiting against.</summary>
    private const int KeyBytes = 32;

    private string? _key;

    /// <summary>Whether this server will consider an upload at all.</summary>
    public bool Enabled => _key != null;

    /// <summary>
    ///     Load the key, or mint one, or neither when upload is off.
    ///
    ///     Fails closed: if the key cannot be persisted, upload stays disabled rather than running on
    ///     one held only in memory. That would work until the next restart and then silently stop,
    ///     which is worse than never having started.
    /// </summary>
    public void Initialize(string modPath, UploadSettings upload)
    {
        _key = null;

        if (!upload.Enabled)
        {
            return;
        }

        string path = Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName, FileName);

        if (TryRead(path, out string? existing))
        {
            _key = existing;

            // Not the key itself. An admin who still has the file does not need it read back, and
            // server logs get pasted into help threads.
            logger.LogInformation(
                "NarcoNet: mod upload is enabled. The key is in '{Path}'.", path);

            return;
        }

        if (!TryCreate(path, out string? created))
        {
            logger.LogError(
                "NarcoNet: mod upload is enabled but the key could not be written to '{Path}', so uploads "
                + "are refused. Make the data folder writable and restart.", path);

            return;
        }

        _key = created;

        // Printed once, on the run that created it, because there is no other way for the admin to
        // learn it. Every later start only points at the file.
        logger.LogInformation(
            "NarcoNet: mod upload is enabled and a new key was generated:\n"
            + "    {Key}\n"
            + "  Saved to '{Path}'. Back it up and keep it out of screenshots — it installs mods on "
            + "every client that syncs. Delete the file to have another minted on the next start.",
            created, path);
    }

    /// <summary>
    ///     Whether the presented key is this server's.
    ///
    ///     Compared in constant time: a byte-by-byte comparison that stops at the first difference
    ///     tells a caller how much of a guess was right, which is enough to find the rest.
    /// </summary>
    public bool Matches(string? presented)
    {
        if (_key == null || string.IsNullOrEmpty(presented))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(_key));
    }

    private bool TryRead(string path, out string? key)
    {
        key = null;

        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            string text = File.ReadAllText(path).Trim();

            // An empty or whitespace file is treated as absent, so truncating it is a way to rotate.
            if (text.Length == 0)
            {
                return false;
            }

            key = text;

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NarcoNet: could not read the upload key from '{Path}' ({Reason}).", path, e.Message);

            return false;
        }
    }

    private bool TryCreate(string path, out string? key)
    {
        key = null;

        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
                CreatedFileAccess.Apply(directory, logger, isDirectory: true);
            }

            string generated = Generate();
            File.WriteAllText(path, generated + "\n");
            CreatedFileAccess.ApplyToSecret(path, logger);

            key = generated;

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("NarcoNet: could not write the upload key to '{Path}' ({Reason}).", path, e.Message);

            return false;
        }
    }

    /// <summary>
    ///     Base64url, so the key survives a URL, a header and a shell without quoting. Written out
    ///     rather than taken from Base64Url.EncodeToString to keep the encoding obvious.
    /// </summary>
    private static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}
