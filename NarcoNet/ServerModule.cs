using System.Net;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

using SPTushonka.Common.Http;

namespace NarcoNet;

/// <summary>
///     Handles communication with the NarcoNet server
/// </summary>
public class ServerModule
{
    private readonly HttpClient _httpClient;

    /// <summary>
    ///     The profile the server says it actually applied, captured from the response header.
    ///     Empty when the server served the base configuration, and also when the server is older
    ///     than profiles and therefore sends no such header — which is the answer we want in both
    ///     cases: "this client's profile is not being honoured server-side".
    /// </summary>
    internal string AppliedProfile { get; private set; } = string.Empty;

    /// <summary>Whether the server could tell which player is asking. False for one that cannot say.</summary>
    internal bool PlayerKnown { get; private set; }

    /// <summary>What tells this server from another. Empty for one that is older than groups.</summary>
    internal string ServerId { get; private set; } = string.Empty;

    /// <summary>Where the server is. SPT knows, except in tests.</summary>
    internal string Host { get => field ?? RequestHandler.Host; init; }

    public ServerModule(string pluginVersion, string? profile = null, string? playerId = null)
    {
        var handler = new HttpClientHandler
        {
            // Otherwise .NET puts its own, empty, cookie store in place of the header below.
            UseCookies = false,

            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,

            // SPT serves HTTPS with a certificate it signs itself, one per install, so there is no
            // chain to check. SPT's own client accepts it the same way.
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        _httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _httpClient.DefaultRequestHeaders.Add("narconet-version", pluginVersion);

        // A default header, so it reaches every endpoint including /narconet/fetch/ — that one
        // decides which files this client may download, so it has to know the profile too.
        if (!string.IsNullOrWhiteSpace(profile))
        {
            _httpClient.DefaultRequestHeaders.Add("narconet-profile", profile!.Trim());
        }

        // The way SPT's own client says who is playing, and on every request for the same reason.
        if (!string.IsNullOrWhiteSpace(playerId))
        {
            _httpClient.DefaultRequestHeaders.Add("Cookie", $"PHPSESSID={playerId!.Trim()}");
        }
    }

    private async Task<string> GetJsonTask(string jsonPath)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
#if NARCONET_DEBUG_LOGGING
            NarcoPlugin.Logger.LogDebug($"GetJsonTask: Requesting {Host}{jsonPath}");
#endif
            HttpResponseMessage response = await _httpClient.GetAsync($"{Host}{jsonPath}", cts.Token);
            CaptureAnswer(response);
            response.EnsureSuccessStatusCode();
            string jsonResponse = await response.Content.ReadAsStringAsync();
            return jsonResponse;
        }
        catch (Exception e)
        {
            NarcoPlugin.Logger.LogError($"Request failed for {jsonPath}");
            NarcoPlugin.Logger.LogError($"  Exception Type: {e.GetType().FullName}");
            NarcoPlugin.Logger.LogError($"  Message: {(string.IsNullOrEmpty(e.Message) ? "<empty>" : e.Message)}");
            NarcoPlugin.Logger.LogError($"  URL: {Host}{jsonPath}");

            if (e is HttpRequestException)
            {
#if NARCONET_DEBUG_LOGGING
                NarcoPlugin.Logger.LogDebug($"  HTTP Request Exception Details: {e}");
#endif
            }

            if (e.InnerException != null)
            {
                NarcoPlugin.Logger.LogError($"  Inner Exception: {e.InnerException.GetType().FullName}");
                NarcoPlugin.Logger.LogError($"  Inner Message: {(string.IsNullOrEmpty(e.InnerException.Message) ? "<empty>" : e.InnerException.Message)}");
            }

            NarcoPlugin.Logger.LogError($"  Stack Trace: {e.StackTrace}");
            throw;
        }
    }

    private void CaptureAnswer(HttpResponseMessage response)
    {
        AppliedProfile = Header("narconet-profile-applied");
        PlayerKnown = Header("narconet-player") == "known";
        ServerId = Header("narconet-server-id");

        string Header(string name) =>
            response.Headers.TryGetValues(name, out var values)
                ? values.FirstOrDefault()?.Trim() ?? string.Empty
                : string.Empty;
    }

    /// <summary>
    ///     Fetch one file and put it in place.
    ///
    ///     <paramref name="expectedHash"/> is the hash the server advertised it under, checked
    ///     against what actually arrived before the file is installed. Empty skips the check — per
    ///     the contract that means the server could not read the file, so there is nothing to
    ///     compare against.
    /// </summary>
    internal async Task DownloadFile(string file, string path, SemaphoreSlim limiter, CancellationToken cancellationToken, IProgress<(long bytesDownloaded, long totalBytes)>? byteProgress = null, string expectedHash = "")
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // file is already gameroot-relative with forward slashes. Contained against the download
        // directory rather than the game root: for a restart-required path that directory is the
        // staging area, and a file must not climb out of it either.
        if (!InstallPath.TryResolve(path, file.Replace('\\', '/'), out string downloadPath))
        {
            NarcoPlugin.Logger.LogError(InstallPath.RefusalMessage(file, path));
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(downloadPath)!);

        var retryCount = 0;

        await limiter.WaitAsync(cancellationToken);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Written to a scratch file beside the destination and renamed over it only once the
                // whole body has arrived. Disposed on every way out of the attempt — a retry, the
                // throw after the last one, cancellation — which drops the part file unless it was
                // committed.
                using var download = AtomicFile.Begin(downloadPath);

                try
                {
                    // URL-encode the file path to preserve ../ and other special characters
                    string encodedPath = Uri.EscapeDataString(file.Replace("\\", "/"));

                    // Use SendAsync with ResponseHeadersRead to get headers before streaming
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"{Host}/narconet/fetch/{encodedPath}");
                    using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    response.EnsureSuccessStatusCode();

                    // Prefer X-Uncompressed-Length (sent by server for gzip responses) for
                    // accurate progress; fall back to Content-Length for uncompressed responses.
                    long totalBytes = -1;
                    if (response.Headers.TryGetValues("X-Uncompressed-Length", out var uncompressedValues) &&
                        long.TryParse(uncompressedValues.FirstOrDefault(), out long uncompressedLength))
                    {
                        totalBytes = uncompressedLength;
                    }
                    else
                    {
                        totalBytes = response.Content.Headers.ContentLength ?? -1;
                    }

                    if (byteProgress != null && totalBytes > 0)
                    {
                        byteProgress.Report((0, totalBytes));
                    }

                    using (Stream responseStream = await response.Content.ReadAsStreamAsync())
                    using (FileStream filestream = new(LongPath.ForOpen(download.PartPath), FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                    {
                        // Manual read loop with per-read activity timeout (30s).
                        // If no data arrives for 30s the download is considered stalled.
                        byte[] buffer = new byte[81920];
                        long bytesDownloaded = 0;
                        int bytesRead;
                        do
                        {
                            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                            {
                                readCts.CancelAfter(TimeSpan.FromSeconds(30));
                                bytesRead = await responseStream.ReadAsync(buffer, 0, buffer.Length, readCts.Token);
                            }
                            if (bytesRead > 0)
                            {
                                await filestream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
                                bytesDownloaded += bytesRead;
                                if (byteProgress != null && totalBytes > 0)
                                {
                                    byteProgress.Report((bytesDownloaded, totalBytes));
                                }
                            }
                        } while (bytesRead > 0);
                        NarcoPlugin.Logger.LogInfo($"Downloaded: {file} ({bytesDownloaded} bytes)");
                    }

                    // The stream closed above, so the body is on disk in full.
                    await VerifyOrThrow(download.PartPath, file, expectedHash);

                    // Only now does the destination change.
                    download.Commit();

                    return;
                }
                catch (Exception e)
                {
                    if (e is OperationCanceledException && cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    retryCount++;
                    await Task.Delay(1000 * retryCount, cancellationToken);
                    switch (retryCount)
                    {
                        case >= 1 and <= 5:
                            int retryTime = 2 * retryCount;
                            NarcoPlugin.Logger.LogDebug(
                                $"Download failed for '{file}', retrying in {retryTime} seconds (Attempt {retryCount}/5)");
#if NARCONET_DEBUG_LOGGING
                            NarcoPlugin.Logger.LogDebug($"  Exception: {e.GetType().FullName}: {(string.IsNullOrEmpty(e.Message) ? "<empty>" : e.Message)}");
#endif
                            break;
                        case > 5:
                            NarcoPlugin.Logger.LogError($"Download failed for '{file}' after {retryCount} attempts");
                            NarcoPlugin.Logger.LogError($"  Exception Type: {e.GetType().FullName}");
                            NarcoPlugin.Logger.LogError($"  Message: {(string.IsNullOrEmpty(e.Message) ? "<empty>" : e.Message)}");

                            if (e.InnerException != null)
                            {
                                NarcoPlugin.Logger.LogError($"  Inner Exception: {e.InnerException.GetType().FullName}");
                                NarcoPlugin.Logger.LogError($"  Inner Message: {(string.IsNullOrEmpty(e.InnerException.Message) ? "<empty>" : e.InnerException.Message)}");
                            }

                            NarcoPlugin.Logger.LogError($"  Stack Trace: {e.StackTrace}");
                            throw;
                    }
                }
            }
        }
        finally
        {
            limiter.Release();
        }
    }

    /// <summary>
    ///     Check what arrived against what was advertised, and throw if they differ.
    ///
    ///     Thrown rather than returned so it lands in the retry loop: a body mangled in transit is
    ///     exactly the case a retry fixes, and each attempt writes to a part file of its own. The
    ///     part file is discarded either way, so a run of bad attempts leaves nothing behind and the
    ///     install keeps the copy it already had.
    ///
    ///     Hashed from disk rather than accumulated during the read loop: what matters is the
    ///     contents of the file about to be installed, and re-reading it also catches a short write.
    /// </summary>
    private static async Task VerifyOrThrow(string partPath, string file, string expectedHash)
    {
        (bool matches, string actual) = await FileHash.Verify(partPath, expectedHash);
        if (matches)
        {
            return;
        }

        throw new IOException(
            $"'{file}' does not match what the server advertised (expected {expectedHash}, got {actual}). " +
            "The download was discarded rather than installed.");
    }

    internal async Task<string> GetNarcoNetVersion()
    {
        return Json.Deserialize<string>(await GetJsonTask("/narconet/version"));
    }

    internal async Task<List<SyncPath>> GetLocalSyncPaths()
    {
        return Json.Deserialize<List<SyncPath>>(await GetJsonTask("/narconet/syncpaths"));
    }

    internal async Task<List<string>> GetListExclusions()
    {
        return Json.Deserialize<List<string>>(await GetJsonTask("/narconet/exclusions"));
    }

    /// <summary>
    ///     What the server decides about this player's settings. Null when it does not know who is
    ///     asking, is too old to have settings, or sends something damaged: nothing changes then.
    /// </summary>
    internal async Task<SettingRules?> GetSettings()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using HttpResponseMessage response = await _httpClient.GetAsync($"{Host}/narconet/settings", timeout.Token);

        // Not captured like the other answers: one from an older server says nothing about the player.
        bool isKnown = response.IsSuccessStatusCode
            && response.Headers.TryGetValues("narconet-settings", out IEnumerable<string>? values)
            && values.FirstOrDefault()?.Trim() == "known";

        return isKnown ? SettingRules.Read(await response.Content.ReadAsStringAsync(timeout.Token)) : null;
    }

    internal async Task<Dictionary<string, Dictionary<string, ModFile>>> GetRemoteHashes(List<SyncPath> paths)
    {
        if (paths.Count == 0)
        {
            NarcoPlugin.Logger.LogWarning("No sync paths provided");
            return new Dictionary<string, Dictionary<string, ModFile>>();
        }

        try
        {
            string queryString = string.Join("&path=", paths.Select(path => Uri.EscapeDataString(path.Path.Replace(@"\", "/"))));
#if NARCONET_DEBUG_LOGGING
            NarcoPlugin.Logger.LogDebug($"GetRemoteHashes: Requesting hashes for {paths.Count} paths");
            NarcoPlugin.Logger.LogDebug($"  Query: /narconet/hashes?path={queryString}");
#endif
            string json = await GetJsonTask($"/narconet/hashes?path={queryString}");

#if NARCONET_DEBUG_LOGGING
            NarcoPlugin.Logger.LogDebug($"GetRemoteHashes: Received JSON response ({json.Length} bytes)");
#endif

            var rawData =
                Json.Deserialize<Dictionary<string, Dictionary<string, ModFile>>>(json);

            return rawData.ToDictionary(
                item => item.Key,
                item => new Dictionary<string, ModFile>(item.Value, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            NarcoPlugin.Logger.LogError($"Failed to get remote hashes");
            NarcoPlugin.Logger.LogError($"  Exception Type: {e.GetType().FullName}");
            NarcoPlugin.Logger.LogError($"  Message: {(string.IsNullOrEmpty(e.Message) ? "<empty>" : e.Message)}");

            if (e.InnerException != null)
            {
                NarcoPlugin.Logger.LogError($"  Inner Exception: {e.InnerException.GetType().FullName}");
                NarcoPlugin.Logger.LogError($"  Inner Message: {(string.IsNullOrEmpty(e.InnerException.Message) ? "<empty>" : e.InnerException.Message)}");
            }

            NarcoPlugin.Logger.LogError($"  Stack Trace: {e.StackTrace}");
            throw;
        }
    }

}
