using System.IO.Compression;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers.Http;

namespace NarcoNet.Server.Services;

/// <summary>
///     HTTP listener for NarcoNet mod synchronization endpoints
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton, TypePriority = OnLoadOrder.Preload + 1)]
public class NarcoNetHttpListener(
    ILogger<NarcoNetHttpListener> logger,
    SyncService syncService,
    MimeTypeHelper mimeTypeHelper)
    : IHttpListener
{
    /// <summary>
    ///     Header a client uses to say which profile it is. Sent on every request by
    ///     <c>ServerModule</c>, which is what makes it reach the download endpoint too — that one
    ///     decides which files a client may fetch, so it must see the profile as well.
    /// </summary>
    internal const string ProfileHeader = "narconet-profile";

    /// <summary>
    ///     Echoed on every response: the profile that was actually applied, or empty when the client
    ///     was served the base configuration. Lets a client tell "my profile was honoured" from
    ///     "the server ignored me", which an old server (no such header) also answers correctly.
    /// </summary>
    internal const string ProfileAppliedHeader = "narconet-profile-applied";

    private NarcoNetConfig? _config;
    private volatile bool _isInitialized;
    private string? _modVersion;

    /// <summary>Profiles already logged once, so a busy server does not repeat itself per request.</summary>
    private readonly HashSet<string> _announcedProfiles = new(ProfileResolver.NameComparer);

    public bool CanHandle(HttpContext context)
    {
        return context.Request.Path.StartsWithSegments("/narconet");
    }

    public async Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default)
    {
        if (!_isInitialized || _config == null)
        {
            var errorMsg = $"NarcoNet: Not initialized (_isInitialized={_isInitialized}, _config={(_config == null ? "null" : "not null")})";
            logger.LogWarning(errorMsg);
            context.Response.StatusCode = 500;

            byte[] errorBytes = System.Text.Encoding.UTF8.GetBytes(errorMsg);
            context.Response.ContentType = "text/plain";
            await context.Response.Body.WriteAsync(errorBytes);
            await context.Response.StartAsync();
            await context.Response.CompleteAsync();
            return;
        }

        // Abort on either a client disconnect or a graceful server shutdown
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, cancellationToken);
        CancellationToken requestToken = requestCts.Token;

        try
        {
            string path = context.Request.Path.Value ?? "";
#if NARCONET_DEBUG_LOGGING
            logger.LogDebug("NarcoNet request received: {RequestMethod} {Path}", context.Request.Method, path);
#endif

            // Resolved once per request and passed to every handler, so a client can never be
            // described by one profile and served files by another.
            ResolvedProfile profile = ResolveRequestProfile(context);
            context.Response.Headers[ProfileAppliedHeader] =
                profile.Outcome == ProfileOutcome.Applied ? profile.Name : string.Empty;

            switch (path)
            {
                case "/narconet/version":
                    await HandleGetVersion(context);
                    break;
                case "/narconet/syncpaths":
                    await HandleGetSyncPaths(context, profile);
                    break;
                case "/narconet/exclusions":
                    await HandleGetExclusions(context, profile);
                    break;
                case "/narconet/profiles":
                    await HandleGetProfiles(context);
                    break;
                case "/narconet/hashes":
                    await HandleGetHashes(context, profile, requestToken);
                    break;
                default:
                    {
                        if (path.StartsWith("/narconet/fetch/"))
                        {
                            await HandleFetchModFile(context, profile, requestToken);
                        }
                        else
                        {
                            context.Response.StatusCode = 404;
                            await context.Response.WriteAsync("NarcoNet: Unknown route");
                        }

                        break;
                    }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected — already logged by the specific handler
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error handling request [{Method} {Path}]", context.Request.Method, context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsync($"NarcoNet: Error handling [{context.Request.Method} {context.Request.Path}]:\n{ex}");
            }
        }
    }

    public void Initialize(NarcoNetConfig config, string modVersion)
    {
        logger.LogDebug("HttpListener.Initialize() called with version {Version}", modVersion);
        _config = config;
        _modVersion = modVersion;
        _isInitialized = true;
        logger.LogDebug("HttpListener initialized successfully (_isInitialized={IsInit})", _isInitialized);
    }

    private async Task HandleGetVersion(HttpContext context)
    {
        string json = JsonSerializer.Serialize(_modVersion);
        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(jsonBytes);
        await context.Response.StartAsync();
        await context.Response.CompleteAsync();
    }

    /// <summary>
    ///     Work out which profile this request belongs to, and report it once per distinct profile so
    ///     an admin can confirm from the server log that a headless really did get its profile —
    ///     otherwise a typo in a container's environment is invisible.
    /// </summary>
    private ResolvedProfile ResolveRequestProfile(HttpContext context)
    {
        string requested = context.Request.Headers.TryGetValue(ProfileHeader, out StringValues raw)
            ? raw.ToString()
            : string.Empty;

        ResolvedProfile profile = ProfileResolver.Resolve(
            requested, _config!.SyncPaths, _config.Exclusions, _config.Profiles);

        bool firstTime;
        lock (_announcedProfiles)
        {
            firstTime = _announcedProfiles.Add(profile.Name);
        }

        if (!firstTime)
        {
            return profile;
        }

        switch (profile.Outcome)
        {
            case ProfileOutcome.Applied:
                logger.LogInformation(
                    "NarcoNet: a client requested profile '{Profile}' — serving {PathCount} sync path(s) and {ExclusionCount} exclusion(s).",
                    profile.Name, profile.SyncPaths.Count, profile.Exclusions.Count);
                foreach (string unmatched in profile.UnmatchedRemovals)
                {
                    logger.LogWarning(
                        "NarcoNet: profile '{Profile}' asks to remove something that is not there — {Entry}. Check for a typo; the removal did nothing.",
                        profile.Name, unmatched);
                }
                break;

            case ProfileOutcome.UnknownFallback when _config.Profiles.Count == 0:
                // No profiles at all: this config predates them. A Fika headless asks for 'headless'
                // on its own, so this is the expected state of an upgraded server, not a mistake —
                // say what it means and how to act on it, without crying wolf.
                logger.LogInformation(
                    "NarcoNet: a client asked to sync as profile '{Profile}', but this config defines no profiles, " +
                    "so it is being served the same files as every other client. To control what these clients sync, " +
                    "add a 'profiles:' section to config.yaml — a config generated by this version ships one for " +
                    "'{ProfileName}' that you can copy.",
                    profile.Name, profile.Name);
                break;

            case ProfileOutcome.UnknownFallback:
                logger.LogWarning(
                    "NarcoNet: a client requested profile '{Profile}', which is not defined in the config. " +
                    "Serving the base configuration instead — this client will sync as an ordinary player client. " +
                    "Defined profiles: {Known}",
                    profile.Name, string.Join(", ", _config.Profiles.Keys));
                break;

            case ProfileOutcome.Base:
            default:
                // The overwhelmingly common case; nothing worth saying.
                break;
        }

        return profile;
    }

    private async Task HandleGetSyncPaths(HttpContext context, ResolvedProfile profile)
    {
        var syncPaths = profile.SyncPaths.Select(sp => new
        {
            sp.Name,
            Path = PathHelper.ToUnixPath(sp.Path),
            sp.Enabled,
            sp.Enforced,
            sp.Silent,
            sp.RestartRequired
        }).ToList();
        string json = JsonSerializer.Serialize(syncPaths);

        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(jsonBytes);
        await context.Response.StartAsync();
        await context.Response.CompleteAsync();
    }

    /// <summary>
    ///     The profile names this server defines. Exists so an admin can curl the server and see
    ///     what a container may legitimately ask for, without reading the config on the host.
    /// </summary>
    private async Task HandleGetProfiles(HttpContext context)
    {
        string json = JsonSerializer.Serialize(_config!.Profiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(jsonBytes);
        await context.Response.StartAsync();
        await context.Response.CompleteAsync();
    }

    private async Task HandleGetExclusions(HttpContext context, ResolvedProfile profile)
    {
        string json = JsonSerializer.Serialize(profile.Exclusions);
        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(jsonBytes);
        await context.Response.StartAsync();
        await context.Response.CompleteAsync();
    }

    private async Task HandleGetHashes(HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        StringValues pathsParam = context.Request.Query["path"];

        List<SyncPath> pathsToHash;
        if (pathsParam.Count > 0)
        {
            List<string?> requestedPaths = pathsParam.ToList();
            logger.LogDebug("Client requested {Count} specific paths", requestedPaths.Count);
#if NARCONET_DEBUG_LOGGING
            foreach (var reqPath in requestedPaths)
            {
                logger.LogDebug("  - {ReqPath}", reqPath);
            }
#endif
            pathsToHash = profile.SyncPaths
                .Where(sp => requestedPaths.Contains(sp.Path))
                .ToList();
            logger.LogDebug("Hashing {Count} paths", pathsToHash.Count);
        }
        else
        {
            logger.LogDebug("Hashing all sync paths");
            pathsToHash = profile.SyncPaths.ToList();
        }

        Dictionary<string, Dictionary<string, ModFile>> hashResults = await syncService.HashModFilesAsync(pathsToHash, profile, cancellationToken);

        // Log total file counts per path
        foreach (var pathHash in hashResults)
        {
            logger.LogDebug("Path '{Path}' has {Count} files",
                pathHash.Key, pathHash.Value.Count);
        }

        string json = JsonSerializer.Serialize(hashResults);

        byte[] jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(jsonBytes);
        await context.Response.StartAsync();
        await context.Response.CompleteAsync();
    }

    private async Task HandleFetchModFile(HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        string pathSegment = context.Request.Path.Value?.Replace("/narconet/fetch/", "") ?? "";
        string filePath = Uri.UnescapeDataString(pathSegment);
        string clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        try
        {
            string sanitizedPath = syncService.SanitizeDownloadPath(filePath, profile.SyncPaths);

            if (!File.Exists(sanitizedPath))
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsync($"Attempt to access non-existent path {filePath}");
                return;
            }

            FileInfo fileInfo = new(sanitizedPath);
            string extension = Path.GetExtension(filePath);
            string mimeType = mimeTypeHelper.GetMimeType(extension) ?? "application/octet-stream";

            // Log the download
            logger.LogInformation("Serving file '{FilePath}' ({FileSize} bytes) to {ClientIp}",
                filePath, fileInfo.Length, clientIp);

            context.Response.ContentType = mimeType;
            context.Response.StatusCode = 200;

            bool useGzip = context.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);

            await using FileStream fileStream = new(sanitizedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);

            if (useGzip)
            {
                context.Response.Headers.ContentEncoding = "gzip";
                context.Response.Headers["X-Uncompressed-Length"] = fileInfo.Length.ToString();
                // Content-Length omitted — compressed size unknown ahead of time (chunked transfer)

                await using var gzipStream = new GZipStream(context.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
                await fileStream.CopyToAsync(gzipStream, 65536, cancellationToken);
            }
            else
            {
                context.Response.Headers["Accept-Ranges"] = "bytes";
                context.Response.ContentLength = fileInfo.Length;

                await fileStream.CopyToAsync(context.Response.Body, 65536, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected mid-transfer — not a server error
            logger.LogDebug("Client {ClientIp} disconnected while downloading '{FilePath}'", clientIp, filePath);
        }
        catch (UnauthorizedAccessException ex)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsync(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reading file '{FilePath}'", filePath);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsync($"NarcoNet: Error reading '{filePath}'\n{ex}");
            }
        }
    }
}
