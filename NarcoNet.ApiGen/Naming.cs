using System.Text;

namespace NarcoNet.ApiGen;

internal static class Naming
{
    /// <summary>
    ///     <c>getSyncPaths</c> → <c>GetSyncPaths</c>, <c>narconet-profile-applied</c> →
    ///     <c>NarconetProfileApplied</c>. Anything that is not a letter or digit separates words.
    /// </summary>
    public static string ToPascalCase(string value)
    {
        var builder = new StringBuilder(value.Length);
        bool upperNext = true;

        foreach (char character in value)
        {
            if (!char.IsLetterOrDigit(character))
            {
                upperNext = true;
                continue;
            }

            builder.Append(upperNext ? char.ToUpperInvariant(character) : character);
            upperNext = false;
        }

        if (builder.Length == 0)
        {
            throw new ArgumentException($"'{value}' contains nothing that can become an identifier.", nameof(value));
        }

        // A leading digit is legal in the source string but not in an identifier.
        if (char.IsDigit(builder[0]))
        {
            builder.Insert(0, '_');
        }

        return builder.ToString();
    }

    public static string ToCamelCase(string value)
    {
        string pascal = ToPascalCase(value);
        return char.ToLowerInvariant(pascal[0]) + pascal[1..];
    }
}
