using YamlDotNet.Serialization;

namespace NarcoNet.ApiGen;

/// <summary>
///     Reads openapi/narconet.yaml into <see cref="ApiSpec"/>.
///
///     Not a general OpenAPI parser: it understands the subset NarcoNet's contract uses and throws
///     on anything else.
/// </summary>
internal static class SpecReader
{
    private const string RawExtension = "x-narconet-raw";
    private const string AppliedProfileExtension = "x-narconet-applied-profile-header";

    public static ApiSpec Read(string yamlPath)
    {
        object? root = new DeserializerBuilder().Build().Deserialize<object>(File.ReadAllText(yamlPath));
        IDictionary<object, object> document = AsMap(root, "document root");

        IDictionary<object, object> components = AsMap(Get(document, "components"), "components");
        IDictionary<object, object> componentSchemas = AsMap(Get(components, "schemas"), "components.schemas");
        IDictionary<object, object> componentHeaders = OptionalMap(Get(components, "headers"));
        IDictionary<object, object> componentParameters = OptionalMap(Get(components, "parameters"));

        List<SchemaModel> schemas = ReadSchemas(componentSchemas);
        List<OperationModel> operations = ReadOperations(AsMap(Get(document, "paths"), "paths"), componentSchemas);

        var headers = new List<HeaderModel>();
        string? appliedProfileConstant = null;

        CollectRequestHeaders(componentParameters, headers);
        CollectResponseHeaders(document, componentHeaders, headers, ref appliedProfileConstant);

        IDictionary<object, object> info = AsMap(Get(document, "info"), "info");

        return new ApiSpec(
            Title: Str(Get(info, "title")) ?? "NarcoNet",
            SpecVersion: Str(Get(info, "version")) ?? "0.0.0-dev",
            Prefix: CommonPrefix(operations.Select(operation => operation.Path)),
            AppliedProfileHeaderConstant: appliedProfileConstant,
            Headers: headers,
            Schemas: schemas,
            Operations: operations);
    }

    private static List<SchemaModel> ReadSchemas(IDictionary<object, object> componentSchemas)
    {
        var schemas = new List<SchemaModel>();

        foreach (KeyValuePair<object, object> entry in componentSchemas)
        {
            var name = (string)entry.Key;
            IDictionary<object, object> schema = AsMap(entry.Value, $"components.schemas.{name}");
            IDictionary<object, object> properties =
                AsMap(Get(schema, "properties"), $"components.schemas.{name}.properties");

            HashSet<string?> required = Get(schema, "required") is IEnumerable<object> names
                ? [.. names.Select(Str)]
                : [];

            var propertyModels = new List<PropertyModel>();
            foreach (KeyValuePair<object, object> property in properties)
            {
                var propertyName = (string)property.Key;
                IDictionary<object, object> definition =
                    AsMap(property.Value, $"components.schemas.{name}.properties.{propertyName}");

                propertyModels.Add(new PropertyModel(
                    propertyName,
                    ClrTypeOf(definition, $"components.schemas.{name}.properties.{propertyName}"),
                    Str(Get(definition, "description")),
                    required.Contains(propertyName)));
            }

            schemas.Add(new SchemaModel(name, Str(Get(schema, "description")), propertyModels));
        }

        return schemas;
    }

    private static string ClrTypeOf(IDictionary<object, object> definition, string where)
    {
        string? type = Str(Get(definition, "type"));
        string? format = Str(Get(definition, "format"));

        return (type, format) switch
        {
            ("string", _) => "string",
            ("boolean", _) => "bool",
            ("integer", "int64") => "long",
            ("integer", _) => "int",
            ("number", _) => "double",
            _ => throw new NotSupportedException(
                $"{where}: the generator has no C# mapping for type '{type}' (format '{format}')."),
        };
    }

    private static List<OperationModel> ReadOperations(
        IDictionary<object, object> paths, IDictionary<object, object> componentSchemas)
    {
        var operations = new List<OperationModel>();

        foreach (KeyValuePair<object, object> entry in paths)
        {
            var path = (string)entry.Key;
            IDictionary<object, object> pathItem = AsMap(entry.Value, $"paths.{path}");

            foreach (KeyValuePair<object, object> method in pathItem)
            {
                var verb = (string)method.Key;
                if (verb == "parameters")
                {
                    continue;
                }

                if (verb is not ("get" or "post"))
                {
                    throw new NotSupportedException(
                        $"paths.{path}.{verb}: the generator only emits GET and POST operations.");
                }

                operations.Add(
                    ReadOperation(path, verb, AsMap(method.Value, $"paths.{path}.{verb}"), componentSchemas));
            }
        }

        return operations;
    }

    private static OperationModel ReadOperation(
        string path, string verb, IDictionary<object, object> operation, IDictionary<object, object> componentSchemas)
    {
        string operationId = Str(Get(operation, "operationId"))
                             ?? throw new NotSupportedException($"paths.{path}.{verb}: every operation needs an operationId.");

        bool raw = Flag(Get(operation, RawExtension));

        // A templated path is matched by prefix, the remainder being the parameter.
        int template = path.IndexOf('{');
        bool isPrefixRoute = template >= 0;
        string routeValue = isPrefixRoute ? path[..template] : path;

        if (isPrefixRoute && !raw)
        {
            throw new NotSupportedException(
                $"paths.{path}.{verb}: a templated path must be marked {RawExtension}, because the generator " +
                "does not parse path parameters.");
        }

        // A body is the implementation's to read, off the HttpContext a raw operation already gets.
        // Nothing here parses requestBody, so a typed POST would silently ignore what it was sent.
        if (verb == "post" && !raw)
        {
            throw new NotSupportedException(
                $"paths.{path}.post: a POST must be marked {RawExtension}, because the generator does not " +
                "read request bodies.");
        }

        (ResultKind kind, string? schemaType) = raw
            ? (ResultKind.Raw, null)
            : ReadResultShape(path, verb, operation, componentSchemas);

        return new OperationModel(
            operationId,
            verb,
            path,
            routeValue,
            isPrefixRoute,
            Str(Get(operation, "summary")),
            Str(Get(operation, "description")),
            kind,
            schemaType,
            ReadQueryParameters(path, verb, operation));
    }

    private static (ResultKind Kind, string? SchemaType) ReadResultShape(
        string path, string verb, IDictionary<object, object> operation, IDictionary<object, object> componentSchemas)
    {
        string where = $"paths.{path}.{verb}.responses.200";
        IDictionary<object, object> responses = AsMap(Get(operation, "responses"), $"paths.{path}.{verb}.responses");
        IDictionary<object, object> success = AsMap(Get(responses, "200"), where);
        IDictionary<object, object> content = AsMap(Get(success, "content"), $"{where}.content");
        IDictionary<object, object> json = AsMap(Get(content, "application/json"), $"{where}.content.application/json");
        IDictionary<object, object> schema = AsMap(Get(json, "schema"), $"{where}.content.application/json.schema");

        string? type = Str(Get(schema, "type"));

        if (type == "string")
        {
            return (ResultKind.String, null);
        }

        if (type == "array")
        {
            IDictionary<object, object> items = AsMap(Get(schema, "items"), $"{where}…schema.items");
            string? itemRef = Str(Get(items, "$ref"));

            if (itemRef != null)
            {
                return (ResultKind.ObjectList, SchemaTypeFromRef(itemRef, componentSchemas, where));
            }

            if (Str(Get(items, "type")) == "string")
            {
                return (ResultKind.StringList, null);
            }
        }

        if (type == "object")
        {
            IDictionary<object, object> outer =
                AsMap(Get(schema, "additionalProperties"), $"{where}…schema.additionalProperties");
            IDictionary<object, object> inner =
                AsMap(Get(outer, "additionalProperties"), $"{where}…schema.additionalProperties.additionalProperties");
            string? innerRef = Str(Get(inner, "$ref"));

            if (innerRef != null)
            {
                return (ResultKind.MapOfMapOfObject, SchemaTypeFromRef(innerRef, componentSchemas, where));
            }
        }

        throw new NotSupportedException(
            $"{where}: the generator handles a string, an array of strings, an array of $ref, or an object of " +
            $"objects of $ref. Mark the operation {RawExtension} if it does something else.");
    }

    private static string SchemaTypeFromRef(
        string reference, IDictionary<object, object> componentSchemas, string where)
    {
        const string prefix = "#/components/schemas/";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new NotSupportedException($"{where}: only '{prefix}…' references are supported, not '{reference}'.");
        }

        string name = reference[prefix.Length..];
        if (!componentSchemas.ContainsKey(name))
        {
            throw new NotSupportedException($"{where}: '{reference}' does not name a component schema.");
        }

        return name + "Dto";
    }

    private static List<QueryParameterModel> ReadQueryParameters(
        string path, string verb, IDictionary<object, object> operation)
    {
        var parameters = new List<QueryParameterModel>();

        foreach (object entry in OptionalSeq(Get(operation, "parameters")))
        {
            IDictionary<object, object> parameter = AsMap(entry, $"paths.{path}.{verb}.parameters[]");

            // Shared header parameters come in by reference and are read from the context directly,
            // not passed to the operation method.
            if (Get(parameter, "$ref") != null || Str(Get(parameter, "in")) != "query")
            {
                continue;
            }

            string name = Str(Get(parameter, "name"))
                          ?? throw new NotSupportedException($"paths.{path}.{verb}: a query parameter has no name.");

            IDictionary<object, object> schema = AsMap(Get(parameter, "schema"), $"paths.{path}.{verb}.parameters.{name}.schema");
            bool isArray = Str(Get(schema, "type")) == "array";

            parameters.Add(new QueryParameterModel(name, isArray, Str(Get(parameter, "description"))));
        }

        return parameters;
    }

    private static void CollectRequestHeaders(IDictionary<object, object> componentParameters, List<HeaderModel> headers)
    {
        foreach (KeyValuePair<object, object> entry in componentParameters)
        {
            var componentName = (string)entry.Key;
            IDictionary<object, object> parameter = AsMap(entry.Value, $"components.parameters.{componentName}");

            if (Str(Get(parameter, "in")) != "header")
            {
                continue;
            }

            string wireName = Str(Get(parameter, "name"))
                              ?? throw new NotSupportedException($"components.parameters.{componentName}: no name.");

            AddHeader(headers, new HeaderModel(componentName, wireName, Str(Get(parameter, "description"))));
        }
    }

    /// <summary>
    ///     Response header names live on the operations and their descriptions on the shared component
    ///     they reference, so both are walked together to pair a wire name with a constant name.
    /// </summary>
    private static void CollectResponseHeaders(
        IDictionary<object, object> document,
        IDictionary<object, object> componentHeaders,
        List<HeaderModel> headers,
        ref string? appliedProfileConstant)
    {
        foreach (KeyValuePair<object, object> pathEntry in AsMap(Get(document, "paths"), "paths"))
        {
            foreach (KeyValuePair<object, object> methodEntry in AsMap(pathEntry.Value, $"paths.{pathEntry.Key}"))
            {
                if ((string)methodEntry.Key == "parameters")
                {
                    continue;
                }

                IDictionary<object, object> responses =
                    OptionalMap(Get(AsMap(methodEntry.Value, "operation"), "responses"));

                foreach (KeyValuePair<object, object> response in responses)
                {
                    IDictionary<object, object> declared =
                        OptionalMap(Get(AsMap(response.Value, "response"), "headers"));

                    foreach (KeyValuePair<object, object> header in declared)
                    {
                        var wireName = (string)header.Key;
                        IDictionary<object, object> definition = AsMap(header.Value, $"header {wireName}");
                        string? reference = Str(Get(definition, "$ref"));

                        string constantName = Naming.ToPascalCase(wireName);
                        string? description = Str(Get(definition, "description"));

                        if (reference != null)
                        {
                            const string prefix = "#/components/headers/";
                            if (!reference.StartsWith(prefix, StringComparison.Ordinal))
                            {
                                throw new NotSupportedException($"Only '{prefix}…' header references are supported.");
                            }

                            constantName = reference[prefix.Length..];
                            IDictionary<object, object> component =
                                AsMap(Get(componentHeaders, constantName), $"components.headers.{constantName}");
                            description = Str(Get(component, "description"));

                            if (Flag(Get(component, AppliedProfileExtension)))
                            {
                                appliedProfileConstant = constantName;
                            }
                        }

                        AddHeader(headers, new HeaderModel(constantName, wireName, description));
                    }
                }
            }
        }
    }

    private static void AddHeader(List<HeaderModel> headers, HeaderModel header)
    {
        if (headers.Any(existing => existing.WireName == header.WireName))
        {
            return;
        }

        headers.Add(header);
    }

    /// <summary>The longest leading run of path segments every operation shares, which <c>CanHandle</c> tests.</summary>
    private static string CommonPrefix(IEnumerable<string> paths)
    {
        List<string[]> segmented = paths
            .Select(path => path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            .ToList();

        if (segmented.Count == 0)
        {
            throw new NotSupportedException("The spec declares no paths.");
        }

        var shared = new List<string>();
        for (var index = 0; index < segmented[0].Length; index++)
        {
            string candidate = segmented[0][index];
            if (segmented.Any(segments => index >= segments.Length || segments[index] != candidate))
            {
                break;
            }

            shared.Add(candidate);
        }

        if (shared.Count == 0)
        {
            throw new NotSupportedException("The spec's paths share no common prefix to match on.");
        }

        return "/" + string.Join('/', shared);
    }

    private static IDictionary<object, object> AsMap(object? node, string where) =>
        node as IDictionary<object, object>
        ?? throw new NotSupportedException($"{where}: expected a mapping, found {Describe(node)}.");

    private static IDictionary<object, object> OptionalMap(object? node) =>
        node as IDictionary<object, object> ?? new Dictionary<object, object>();

    private static IList<object> OptionalSeq(object? node) => node as IList<object> ?? [];

    private static object? Get(IDictionary<object, object> map, string key) =>
        map.TryGetValue(key, out object? value) ? value : null;

    private static string? Str(object? node) => node as string;

    /// <summary>YamlDotNet hands untyped scalars back as strings, booleans included.</summary>
    private static bool Flag(object? node) => node is string text && bool.TryParse(text, out bool value) && value;

    private static string Describe(object? node) => node is null ? "nothing" : node.GetType().Name;
}
