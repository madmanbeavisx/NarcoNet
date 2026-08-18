using NarcoNet.ApiGen;

// Usage: NarcoNet.ApiGen <spec.yaml> <output.g.cs> <output.json>
//
// A task rather than an MSBuild step: `dotnet run` inside BeforeCompile fights the NuGet lock, and
// committing the output keeps it reviewable.
if (args.Length != 3)
{
    Console.Error.WriteLine("usage: NarcoNet.ApiGen <openapi.yaml> <output.g.cs> <output.json>");
    return 2;
}

string specPath = args[0];
string outputPath = args[1];
string jsonPath = args[2];

if (!File.Exists(specPath))
{
    Console.Error.WriteLine($"NarcoNet.ApiGen: no spec at '{specPath}'.");
    return 2;
}

try
{
    ApiSpec spec = SpecReader.Read(specPath);

    // Repo-relative, or the generated header differs between machines.
    string displayPath = Path.GetRelativePath(Directory.GetCurrentDirectory(), specPath).Replace('\\', '/');
    string generated = CSharpEmitter.Emit(spec, displayPath);

    // The server embeds and serves the JSON form; see JsonEmitter for why not at runtime.
    string json = JsonEmitter.Convert(specPath);

    // Normalise line endings so the committed files match whichever platform generated them.
    await WriteAsync(outputPath, generated);
    await WriteAsync(jsonPath, json);

    Console.WriteLine(
        $"NarcoNet.ApiGen: {spec.Operations.Count} operation(s), {spec.Schemas.Count} schema(s) → " +
        $"{outputPath}, {jsonPath}");
    return 0;
}
catch (NotSupportedException exception)
{
    // The spec used something the generator does not handle.
    Console.Error.WriteLine($"NarcoNet.ApiGen: {exception.Message}");
    return 1;
}

static async Task WriteAsync(string path, string content)
{
    string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    await File.WriteAllTextAsync(path, content.Replace("\r\n", "\n"));
}
