using NarcoNet.ApiGen;

namespace NarcoNet.Tests.ApiGen;

/// <summary>
///     The generator turns openapi/narconet.yaml into the server's dispatcher, and CI only checks
///     that the committed spec regenerates byte-identically. That says nothing about a shape the
///     spec does not use yet, so anything the generator can emit but the contract has not adopted is
///     covered here instead.
///
///     Specs are written inline and kept to the minimum the reader demands, so each test says what
///     it is about and nothing else.
/// </summary>
public class GeneratorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-apigen").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>Wraps a paths block in the least the reader will accept.</summary>
    private string Emit(string pathsBlock)
    {
        // $$ so the empty schemas map below stays a literal brace pair.
        string yaml = $$"""
                        openapi: 3.0.3
                        info:
                          title: Test
                          version: 1.0.0
                        paths:
                        {{pathsBlock}}
                        components:
                          schemas: {}
                        """;

        string path = Path.Combine(_dir, "spec.yaml");
        File.WriteAllText(path, yaml);

        return CSharpEmitter.Emit(SpecReader.Read(path), "spec.yaml");
    }

    private NotSupportedException EmitExpectingRefusal(string pathsBlock) =>
        Assert.Throws<NotSupportedException>(() => Emit(pathsBlock));

    private const string RawGet = """
                                    /narconet/thing:
                                      get:
                                        operationId: getThing
                                        x-narconet-raw: true
                                        responses:
                                          "200":
                                            description: ok
                                  """;

    [Fact]
    public void A_Raw_Post_Becomes_An_Abstract_Method_Taking_The_Context()
    {
        // Raw is how a POST gets at its body at all: the generator reads no requestBody, so the
        // implementation is handed the HttpContext and does it itself.
        string emitted = Emit("""
                                /narconet/upload:
                                  post:
                                    operationId: uploadArchive
                                    x-narconet-raw: true
                                    responses:
                                      "200":
                                        description: ok
                              """);

        Assert.Contains(
            "protected abstract Task UploadArchiveAsync(HttpContext context, ResolvedProfile profile, "
            + "CancellationToken cancellationToken);",
            emitted,
            StringComparison.Ordinal);

        Assert.Contains("if (HttpMethods.IsPost(context.Request.Method))", emitted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Post_That_Is_Not_Raw_Is_Refused()
    {
        // Accepting it would emit a handler that silently ignores whatever it was sent.
        NotSupportedException error = EmitExpectingRefusal("""
                                                             /narconet/upload:
                                                               post:
                                                                 operationId: uploadArchive
                                                                 responses:
                                                                   "200":
                                                                     description: ok
                                                                     content:
                                                                       application/json:
                                                                         schema:
                                                                           type: string
                                                           """);

        Assert.Contains("must be marked x-narconet-raw", error.Message, StringComparison.Ordinal);
        Assert.Contains("/narconet/upload", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("put")]
    [InlineData("delete")]
    [InlineData("patch")]
    public void A_Verb_The_Generator_Does_Not_Emit_Is_Refused(string verb)
    {
        NotSupportedException error = EmitExpectingRefusal($"""
                                                             /narconet/thing:
                                                               {verb}:
                                                                 operationId: doThing
                                                                 x-narconet-raw: true
                                                                 responses:
                                                                   "200":
                                                                     description: ok
                                                           """);

        Assert.Contains(verb, error.Message, StringComparison.Ordinal);
        Assert.Contains("GET and POST", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Two verbs on one path is the trap this grouping exists for: the route constant is named
    ///     after the operation, so both would be emitted, and two case labels sharing a value is a
    ///     compile error inside generated code.
    /// </summary>
    [Fact]
    public void Two_Verbs_On_One_Path_Produce_A_Single_Case_Label()
    {
        string emitted = Emit("""
                                /narconet/upload:
                                  get:
                                    operationId: getUploadCapabilities
                                    x-narconet-raw: true
                                    responses:
                                      "200":
                                        description: ok
                                  post:
                                    operationId: uploadArchive
                                    x-narconet-raw: true
                                    responses:
                                      "200":
                                        description: ok
                              """);

        Assert.Equal(1, CountOf(emitted, "                case NarcoNetRoutes."));
        Assert.Contains("await GetUploadCapabilitiesAsync(context, profile, requestToken);", emitted, StringComparison.Ordinal);
        Assert.Contains("await UploadArchiveAsync(context, profile, requestToken);", emitted, StringComparison.Ordinal);
        Assert.Contains("WriteMethodNotAllowedAsync(context, \"GET, POST\", requestToken)", emitted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Route_With_One_Verb_Still_Refuses_The_Others()
    {
        Assert.Contains(
            "WriteMethodNotAllowedAsync(context, \"GET\", requestToken)", Emit(RawGet), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Refusal_Carries_The_Allow_Header_It_Owes()
    {
        // A 405 without Allow tells a client it guessed wrong but not what to guess next.
        string emitted = Emit(RawGet);

        Assert.Contains("context.Response.StatusCode = 405;", emitted, StringComparison.Ordinal);
        Assert.Contains("context.Response.Headers[\"Allow\"] = allowed;", emitted, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Unknown_Route_Is_Still_Answered_As_Missing()
    {
        // The verb check sits in front of the 404; it must not have replaced it.
        string emitted = Emit(RawGet);

        Assert.Contains("context.Response.StatusCode = 404;", emitted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Templated_Path_Must_Be_Raw()
    {
        // Unchanged by POST support, and the message now names the verb it was written under.
        NotSupportedException error = EmitExpectingRefusal("""
                                                             /narconet/fetch/{filePath}:
                                                               get:
                                                                 operationId: fetchFile
                                                                 responses:
                                                                   "200":
                                                                     description: ok
                                                                     content:
                                                                       application/json:
                                                                         schema:
                                                                           type: string
                                                           """);

        Assert.Contains("must be marked x-narconet-raw", error.Message, StringComparison.Ordinal);
        Assert.Contains(".get:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Post_Route_Is_Matched_Before_The_Method_Is_Checked()
    {
        // Order matters: checking the verb first would answer 405 for paths this server does not
        // serve at all, which is a different problem with a different fix.
        string emitted = Emit("""
                                /narconet/upload:
                                  post:
                                    operationId: uploadArchive
                                    x-narconet-raw: true
                                    responses:
                                      "200":
                                        description: ok
                              """);

        int route = emitted.IndexOf("case NarcoNetRoutes.UploadArchive:", StringComparison.Ordinal);
        int verb = emitted.IndexOf("HttpMethods.IsPost", StringComparison.Ordinal);

        Assert.True(route >= 0 && verb > route, "the route must be matched before the verb is tested");
    }

    private static int CountOf(string text, string needle)
    {
        int count = 0;
        for (int i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(needle, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
