using System.Text.RegularExpressions;

namespace NarcoNet.Utilities.Settings;

/// <summary>What the SPT launcher tells the game: where the server is and who plays. Null when it does not say.</summary>
public sealed partial record LaunchArguments(string? Address, string? Player)
{
    private const string PlayerArgument = "-token=";
    private const string ConfigArgument = "-config=";

    public static LaunchArguments Read(IReadOnlyList<string> arguments)
    {
        string? address = After(ConfigArgument, arguments) is { } config && BackendUrl().Match(config) is { Success: true } found
            ? Normalize(found.Groups[1].Value)
            : null;

        return new LaunchArguments(address, After(PlayerArgument, arguments));
    }

    /// <summary>One spelling for each address: scheme, host and port in lower case, also the port that is usually left out.</summary>
    public static string Normalize(string address)
    {
        address = address.Trim();
        string whole = address.Contains("://") ? address : "https://" + address;

        return Uri.TryCreate(whole, UriKind.Absolute, out Uri? uri) && uri.Port > 0
            ? $"{uri.Scheme}://{uri.Host}:{uri.Port}".ToLowerInvariant()
            : address.ToLowerInvariant();
    }

    private static string? After(string name, IReadOnlyList<string> arguments)
    {
        string? found = arguments.FirstOrDefault(argument => argument.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        string value = found?[name.Length..].Trim() ?? "";

        return value.Length > 0 ? value : null;
    }

    // The quotes may be single, double, or gone: Windows takes double ones out of arguments.
    [GeneratedRegex("""BackendUrl['"]?\s*:\s*['"]?([^'",}\s]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex BackendUrl();
}
