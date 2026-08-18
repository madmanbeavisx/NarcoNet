using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace NarcoNet.ApiGen;

/// <summary>
///     Converts the YAML spec to the JSON document the server serves at /narconet/openapi.json.
///
///     Done here rather than at runtime: YamlDotNet's untyped deserializer stringifies every scalar,
///     so <c>required: true</c> would be served as <c>"true"</c>. The representation model keeps the
///     scalar's style, which says whether the author meant a boolean or the word.
/// </summary>
internal static class JsonEmitter
{
    private static readonly Regex IntegerPattern = new(@"^[-+]?[0-9]+$", RegexOptions.Compiled);

    private static readonly Regex FloatPattern =
        new(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$", RegexOptions.Compiled);

    public static string Convert(string yamlPath)
    {
        var stream = new YamlStream();
        using (var reader = new StreamReader(yamlPath))
        {
            stream.Load(reader);
        }

        if (stream.Documents.Count != 1)
        {
            throw new NotSupportedException(
                $"{yamlPath}: expected a single YAML document, found {stream.Documents.Count}.");
        }

        JsonNode? root = ToJson(stream.Documents[0].RootNode);

        // Relaxed escaping keeps apostrophes and em-dashes readable; the document is never
        // interpolated into markup.
        var options = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        return root?.ToJsonString(options) ?? "null";
    }

    private static JsonNode? ToJson(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
            {
                var result = new JsonObject();
                foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
                {
                    // JSON object keys are always strings; stringifying anything else would hide a
                    // mistake in the spec.
                    if (entry.Key is not YamlScalarNode key || key.Value is null)
                    {
                        throw new NotSupportedException("Only scalar mapping keys can become JSON.");
                    }

                    result[key.Value] = ToJson(entry.Value);
                }

                return result;
            }

            case YamlSequenceNode sequence:
            {
                var result = new JsonArray();
                foreach (YamlNode child in sequence.Children)
                {
                    result.Add(ToJson(child));
                }

                return result;
            }

            case YamlScalarNode scalar:
                return ScalarToJson(scalar);

            default:
                throw new NotSupportedException($"Cannot convert a {node.GetType().Name} to JSON.");
        }
    }

    private static JsonNode? ScalarToJson(YamlScalarNode scalar)
    {
        string? text = scalar.Value;

        // Anything quoted is a string, which is how a spec says the word rather than the boolean.
        if (scalar.Style != ScalarStyle.Plain)
        {
            return JsonValue.Create(text ?? string.Empty);
        }

        if (string.IsNullOrEmpty(text) || text == "~" || text.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(true);
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(false);
        }

        if (IntegerPattern.IsMatch(text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
        {
            return JsonValue.Create(integer);
        }

        if (FloatPattern.IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            return JsonValue.Create(number);
        }

        return JsonValue.Create(text);
    }
}
