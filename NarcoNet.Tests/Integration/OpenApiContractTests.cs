using System.Reflection;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     The contract generates both ends, so a mismatch between them is a compile error. What no
///     compiler checks is whether the document the server hands out still describes what it does,
///     and whether the bytes on the wire are the ones existing clients expect.
/// </summary>
public class OpenApiContractTests
{
    private const string ModVersion = "9.8.7";

    private static NarcoNetHttpListener NewListener(
        List<SyncPath>? syncPaths = null,
        List<string>? exclusions = null,
        Dictionary<string, ProfileOverride>? profiles = null,
        bool initialize = true,
        UploadKeyService? uploadKeys = null)
    {
        var paths = TestPaths.FromCurrentDirectory();
        var listener = new NarcoNetHttpListener(
            NullLogger<NarcoNetHttpListener>.Instance,
            new SyncService(NullLogger<SyncService>.Instance, paths),
            new MimeTypeHelper(),
            paths,
            // Uninitialised means upload is off, which is what every test that does not care wants.
            uploadKeys ?? new UploadKeyService(NullLogger<UploadKeyService>.Instance),
            new UploadStagingService(NullLogger<UploadStagingService>.Instance),
            new UploadApplyService(NullLogger<UploadApplyService>.Instance, paths));

        if (initialize)
        {
            listener.Initialize(
                new NarcoNetConfig
                {
                    SyncPaths = syncPaths ?? [],
                    Exclusions = exclusions ?? [],
                    Profiles = profiles ?? new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase),
                },
                ModVersion);
        }

        return listener;
    }

    private static async Task<(HttpContext Context, string Body)> CallAsync(
        NarcoNetHttpListener listener, string path, string? query = null, string? profile = null,
        string? method = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;

        // DefaultHttpContext leaves the method empty, which no real client does and which the
        // dispatcher now answers with a 405.
        context.Request.Method = method ?? HttpMethods.Get;

        if (query != null)
        {
            context.Request.QueryString = new QueryString(query);
        }

        if (profile != null)
        {
            context.Request.Headers[NarcoNetHeaders.Profile] = profile;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;

        await listener.HandleAsync(MongoId.Empty(), context);

        return (context, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    /// <summary>
    ///     A route that exists but not for this verb answers 405, not 404 and not the GET handler.
    ///     Reading it as "no such route" would send an admin looking for a missing endpoint.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryRoute))]
    public async Task A_Verb_The_Route_Does_Not_Answer_To_Is_Refused(string route)
    {
        // DELETE is not on the contract at all, so no route answers it whatever verbs it does take.
        (HttpContext context, string body) =
            await CallAsync(NewListener(), route, method: HttpMethods.Delete);

        Assert.Equal(405, context.Response.StatusCode);

        string allowed = context.Response.Headers["Allow"].ToString();
        Assert.NotEmpty(allowed);

        // And it says which verbs would have worked, rather than leaving the client to guess.
        Assert.Contains(allowed, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_Unknown_Route_Is_Still_A_404()
    {
        // The 405 must not have swallowed the case it sits next to.
        (HttpContext context, string _) =
            await CallAsync(NewListener(), "/narconet/no-such-thing", method: HttpMethods.Post);

        Assert.Equal(404, context.Response.StatusCode);
    }

    public static TheoryData<string> EveryRoute => [.. RouteConstants()];

    /// <summary>The document as the running server hands it out, not as it sits in the repo.</summary>
    private static async Task<JsonElement> ServedDocumentAsync()
    {
        (HttpContext _, string body) = await CallAsync(NewListener(), NarcoNetRoutes.GetOpenApiDocument);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task Served_Document_Reports_The_Version_Actually_Running()
    {
        // The committed spec carries a placeholder; the substitution makes the served document true.
        JsonElement document = await ServedDocumentAsync();

        Assert.Equal(ModVersion, document.GetProperty("info").GetProperty("version").GetString());
    }

    [Fact]
    public async Task Served_Document_Is_The_Contract()
    {
        JsonElement document = await ServedDocumentAsync();

        Assert.Equal("3.1.0", document.GetProperty("openapi").GetString());
        Assert.Equal("NarcoNet", document.GetProperty("info").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Every_Route_The_Listener_Answers_Is_Declared_In_The_Document()
    {
        JsonElement document = await ServedDocumentAsync();
        List<string> declared = document.GetProperty("paths").EnumerateObject()
            .Select(path => path.Name)
            .ToList();

        foreach (string route in RouteConstants())
        {
            // A templated path is served as a prefix, so the constant stops before the parameter.
            Assert.True(
                declared.Any(path => path == route || path.StartsWith(route, StringComparison.Ordinal)),
                $"The listener answers '{route}' but the served document declares no such path.");
        }
    }

    [Fact]
    public async Task Every_Path_In_The_Document_Is_A_Route_The_Listener_Answers()
    {
        JsonElement document = await ServedDocumentAsync();
        List<string> routes = RouteConstants();

        foreach (JsonProperty path in document.GetProperty("paths").EnumerateObject())
        {
            Assert.True(
                routes.Any(route => path.Name == route || path.Name.StartsWith(route, StringComparison.Ordinal)),
                $"The document declares '{path.Name}' but nothing routes to it.");
        }
    }

    [Fact]
    public async Task Sync_Paths_Are_Served_With_The_Property_Names_The_Contract_Declares()
    {
        var syncPath = new SyncPath(@"BepInEx\plugins", "Plugins", Enabled: true, Enforced: true, Silent: false,
            RestartRequired: true);

        (HttpContext _, string body) = await CallAsync(NewListener([syncPath]), NarcoNetRoutes.GetSyncPaths);

        JsonElement served = JsonDocument.Parse(body).RootElement[0];
        Assert.Equal(
            await SchemaPropertyNamesAsync("SyncPath"),
            served.EnumerateObject().Select(property => property.Name).ToList());

        // Backslashes in the config, forward slashes on the wire.
        Assert.Equal("BepInEx/plugins", served.GetProperty("Path").GetString());
        Assert.Equal("Plugins", served.GetProperty("Name").GetString());
        Assert.True(served.GetProperty("Enforced").GetBoolean());
    }

    [Fact]
    public async Task Hashes_Are_Served_With_The_Property_Names_The_Contract_Declares()
    {
        string root = Directory.CreateTempSubdirectory("narconet-contract").FullName;
        try
        {
            // The server resolves the game root as its working directory's parent.
            string serverDir = Path.Combine(root, "SPT_Runtime");
            Directory.CreateDirectory(serverDir);
            Directory.CreateDirectory(Path.Combine(root, "mods"));
            await File.WriteAllTextAsync(Path.Combine(root, "mods", "a.dll"), "contents");

            string previous = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(serverDir);
            try
            {
                (HttpContext _, string body) = await CallAsync(
                    NewListener([new SyncPath("mods")]), NarcoNetRoutes.GetHashes, "?path=mods");

                JsonElement files = JsonDocument.Parse(body).RootElement.GetProperty("mods");
                JsonElement entry = files.EnumerateObject().First().Value;

                Assert.Equal(
                    await SchemaPropertyNamesAsync("ModFile"),
                    entry.EnumerateObject().Select(property => property.Name).ToList());

                // Lowercase hex SHA-256 of the whole file.
                Assert.Matches("^[0-9a-f]{64}$", entry.GetProperty("Hash").GetString());
                Assert.False(entry.GetProperty("Directory").GetBoolean());
            }
            finally
            {
                Directory.SetCurrentDirectory(previous);
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { /* best effort */ }
        }
    }

    [Fact]
    public async Task Requested_Paths_Narrow_What_Is_Hashed()
    {
        (HttpContext _, string body) = await CallAsync(
            NewListener([new SyncPath("kept"), new SyncPath("skipped")]),
            NarcoNetRoutes.GetHashes,
            "?path=kept");

        JsonElement served = JsonDocument.Parse(body).RootElement;
        Assert.True(served.TryGetProperty("kept", out _));
        Assert.False(served.TryGetProperty("skipped", out _));
    }

    [Fact]
    public async Task Applied_Profile_Is_Echoed_Back_So_A_Client_Knows_It_Was_Honoured()
    {
        Dictionary<string, ProfileOverride> profiles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["headless"] = new ProfileOverride { ExclusionsToAdd = ["BepInEx/plugins/Fika/"] },
        };

        (HttpContext applied, _) = await CallAsync(
            NewListener(profiles: profiles), NarcoNetRoutes.GetExclusions, profile: "headless");
        Assert.Equal("headless", applied.Response.Headers[NarcoNetHeaders.ProfileApplied]);

        // Empty rather than absent; a server too old to know about profiles sends no header, which
        // answers the same way.
        (HttpContext unknown, _) = await CallAsync(
            NewListener(profiles: profiles), NarcoNetRoutes.GetExclusions, profile: "nonesuch");
        Assert.Equal(string.Empty, unknown.Response.Headers[NarcoNetHeaders.ProfileApplied]);

        (HttpContext none, _) = await CallAsync(NewListener(profiles: profiles), NarcoNetRoutes.GetExclusions);
        Assert.Equal(string.Empty, none.Response.Headers[NarcoNetHeaders.ProfileApplied]);
    }

    [Fact]
    public async Task Version_Is_Served_As_A_Bare_Json_String()
    {
        (HttpContext context, string body) = await CallAsync(NewListener(), NarcoNetRoutes.GetVersion);

        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal($"\"{ModVersion}\"", body);
    }

    [Fact]
    public async Task Profiles_Are_Served_Sorted_Case_Insensitively()
    {
        Dictionary<string, ProfileOverride> profiles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["zulu"] = new ProfileOverride(),
            ["alpha"] = new ProfileOverride(),
            ["Bravo"] = new ProfileOverride(),
        };

        (HttpContext _, string body) = await CallAsync(NewListener(profiles: profiles), NarcoNetRoutes.GetProfiles);

        Assert.Equal(["alpha", "Bravo", "zulu"], JsonSerializer.Deserialize<List<string>>(body));
    }

    [Fact]
    public async Task Unknown_Route_Under_The_Prefix_Is_A_404()
    {
        (HttpContext context, string body) = await CallAsync(NewListener(), "/narconet/nonesuch");

        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal("NarcoNet: Unknown route", body);
    }

    [Fact]
    public void Only_The_Mods_Own_Prefix_Is_Claimed()
    {
        NarcoNetHttpListener listener = NewListener();

        Assert.True(listener.CanHandle(RequestFor(NarcoNetRoutes.GetVersion)));
        Assert.False(listener.CanHandle(RequestFor("/client/game/start")));

        // A path that merely starts with the same letters is a different route, not ours.
        Assert.False(listener.CanHandle(RequestFor("/narconetwork/version")));
    }

    [Fact]
    public async Task A_Listener_That_Has_Not_Loaded_Its_Config_Says_So_Rather_Than_Serving_Nothing()
    {
        (HttpContext context, string body) = await CallAsync(
            NewListener(initialize: false), NarcoNetRoutes.GetSyncPaths);

        Assert.Equal(500, context.Response.StatusCode);
        Assert.Contains("Not initialized", body, StringComparison.Ordinal);
    }

    private static DefaultHttpContext RequestFor(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Method = HttpMethods.Get;

        return context;
    }

    /// <summary>Every route the generated dispatcher can match, <c>Prefix</c> excluded.</summary>
    private static List<string> RouteConstants() =>
        typeof(NarcoNetRoutes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.Name != nameof(NarcoNetRoutes.Prefix))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

    private static async Task<List<string>> SchemaPropertyNamesAsync(string schema)
    {
        JsonElement document = await ServedDocumentAsync();

        return document
            .GetProperty("components").GetProperty("schemas").GetProperty(schema).GetProperty("properties")
            .EnumerateObject()
            .Select(property => property.Name)
            .ToList();
    }
}
