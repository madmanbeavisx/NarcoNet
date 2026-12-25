using System.Text.Json;

namespace NarcoNet;

/// <summary>
///     Reading and writing the JSON NarcoNet exchanges with its server and keeps on disk.
///
///     On System.Text.Json rather than Newtonsoft: the "Newtonsoft.Json" a plugin finds loaded in an
///     IL2CPP game is the game's own, seen through interop, and it cannot handle managed types.
/// </summary>
internal static class Json
{
    // Lenient the way the Newtonsoft reader it replaces was, since players edit Exclusions.json by
    // hand and existing files on disk were written by it.
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <exception cref="JsonException">The text is not valid JSON, or is a bare <c>null</c>.</exception>
    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The document is null.");
}
