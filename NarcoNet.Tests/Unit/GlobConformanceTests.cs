using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

/// <summary>
///     Exclusion-pattern behaviour, checked against the corpus in testdata/glob-conformance.json.
///
///     NarcoNetGo/internal/glob runs the same file, so a divergence between the two ports fails the
///     build.
/// </summary>
public class GlobConformanceTests
{
    private sealed record ConformanceCase(
        [property: JsonPropertyName("pattern")] string Pattern,
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("mode")] string? Mode,
        [property: JsonPropertyName("matches")] bool Matches,
        [property: JsonPropertyName("why")] string? Why);

    private sealed record Corpus(
        [property: JsonPropertyName("cases")] List<ConformanceCase> Cases);

    public static TheoryData<string, string, string, bool, string> Cases()
    {
        var data = new TheoryData<string, string, string, bool, string>();

        foreach (ConformanceCase testCase in Load().Cases)
        {
            data.Add(
                testCase.Pattern,
                testCase.Path,
                testCase.Mode ?? "prefix",
                testCase.Matches,
                testCase.Why ?? string.Empty);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Matches_The_Shared_Corpus(string pattern, string path, string mode, bool expected, string why)
    {
        Regex regex = mode switch
        {
            "prefix" => Glob.CreateNoEnd(pattern),
            "exact" => Glob.Create(pattern),
            _ => throw new InvalidOperationException($"Unknown mode '{mode}' in the shared corpus."),
        };

        // Callers normalise separators before matching (Sync.IsExcluded, FilterRemoteModFiles).
        bool actual = regex.IsMatch(path.Replace(@"\", "/"));

        Assert.True(actual == expected,
            $"Pattern '{pattern}' against '{path}' ({mode}): got {actual}, expected {expected}." +
            $"{Environment.NewLine}  why: {why}{Environment.NewLine}  regex: {regex}");
    }

    [Fact]
    public void The_Corpus_Is_Not_Empty()
    {
        // A corpus that failed to load would make every case above pass vacuously.
        Assert.NotEmpty(Load().Cases);
    }

    private static Corpus Load()
    {
        string path = System.IO.Path.Combine(RepositoryRoot(), "testdata", "glob-conformance.json");
        return JsonSerializer.Deserialize<Corpus>(File.ReadAllText(path))
               ?? throw new InvalidOperationException($"'{path}' did not parse as a conformance corpus.");
    }

    /// <summary>
    ///     Walk up from the test assembly until the solution file appears. The corpus is shared with a
    ///     Go module, so it lives at the repository root.
    /// </summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null)
        {
            if (directory.GetFiles("*.slnx").Length > 0)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find the repository root above '{AppContext.BaseDirectory}'.");
    }
}
