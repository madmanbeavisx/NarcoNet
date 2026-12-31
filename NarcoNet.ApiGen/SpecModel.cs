namespace NarcoNet.ApiGen;

/// <summary>
///     The parts of openapi/narconet.yaml the emitter needs, flattened out of the YAML so that
///     nothing downstream has to navigate maps of maps.
/// </summary>
internal sealed record ApiSpec(
    string Title,
    string SpecVersion,
    string Prefix,
    string? AppliedProfileHeaderConstant,
    IReadOnlyList<HeaderModel> Headers,
    IReadOnlyList<SchemaModel> Schemas,
    IReadOnlyList<OperationModel> Operations);

/// <summary>A header name worth a constant: either sent by clients or set on responses.</summary>
internal sealed record HeaderModel(string ConstantName, string WireName, string? Description);

/// <summary>A component schema, emitted as a positional record suffixed <c>Dto</c>.</summary>
internal sealed record SchemaModel(string Name, string? Description, IReadOnlyList<PropertyModel> Properties)
{
    public string TypeName => Name + "Dto";
}

internal sealed record PropertyModel(string Name, string ClrType, string? Description, bool Required);

/// <summary>
///     The shape of an operation's success response, which is what decides the signature of the
///     abstract method the implementation has to write.
/// </summary>
internal enum ResultKind
{
    /// <summary>The implementation writes the response itself, given the <c>HttpContext</c>.</summary>
    Raw,

    /// <summary>A bare JSON string.</summary>
    String,

    /// <summary>A JSON array of strings.</summary>
    StringList,

    /// <summary>A JSON array of one component schema.</summary>
    ObjectList,

    /// <summary>A JSON object of objects of one component schema.</summary>
    MapOfMapOfObject,
}

internal sealed record OperationModel(
    string OperationId,
    string Verb,
    string Path,
    string RouteValue,
    bool IsPrefixRoute,
    string? Summary,
    string? Description,
    ResultKind Result,
    string? ResultSchemaType,
    IReadOnlyList<QueryParameterModel> QueryParameters)
{
    public string RouteConstant => Naming.ToPascalCase(OperationId);

    /// <summary>As it appears on the wire and in an Allow header.</summary>
    public string WireVerb => Verb.ToUpperInvariant();

    /// <summary>The <c>HttpMethods</c> predicate the dispatcher tests this operation's verb with.</summary>
    public string MethodPredicate => Verb switch
    {
        "get" => "HttpMethods.IsGet",
        "post" => "HttpMethods.IsPost",
        _ => throw new InvalidOperationException($"Unhandled verb {Verb}"),
    };

    public string MethodName => Naming.ToPascalCase(OperationId) + "Async";

    /// <summary>The declared return type of the generated abstract method.</summary>
    public string ReturnType => Result switch
    {
        ResultKind.Raw => "Task",
        ResultKind.String => "Task<string>",
        ResultKind.StringList => "Task<IReadOnlyList<string>>",
        ResultKind.ObjectList => $"Task<IReadOnlyList<{ResultSchemaType}>>",
        ResultKind.MapOfMapOfObject =>
            $"Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, {ResultSchemaType}>>>",
        _ => throw new InvalidOperationException($"Unhandled result kind {Result}"),
    };
}

internal sealed record QueryParameterModel(string WireName, bool IsArray, string? Description)
{
    public string ParameterName => Naming.ToCamelCase(WireName);

    public string ClrType => IsArray ? "IReadOnlyList<string>" : "string?";
}
