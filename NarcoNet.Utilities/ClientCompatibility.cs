namespace NarcoNet.Utilities;

/// <summary>
///     Whether a client is current enough to be handed the server's whole configuration.
///
///     Pure and static, because this decides what every client is allowed to see: it has to be
///     exhaustively testable without a server or a request.
/// </summary>
public static class ClientCompatibility
{
    /// <summary>
    ///     Is this client too old to be trusted with the full configuration?
    ///
    ///     Compared on major.minor.build only. A <see cref="Version"/> parsed from "1.2.0" has a
    ///     revision of -1 while one from "1.2.0.0" has 0, so comparing the objects directly would
    ///     make the same release older than itself depending on how the client spelled it — and
    ///     BepInEx and the standalone client do spell it differently.
    /// </summary>
    /// <param name="reported">
    ///     What the client sent in its version header. Null, empty or unparseable counts as
    ///     compatible: withholding everything from a client we cannot place would strand it with no
    ///     way back, and being unable to place it is not evidence that it is old.
    /// </param>
    /// <param name="minimum">The oldest version served the full configuration.</param>
    public static bool IsTooOld(string? reported, string minimum = NarcoNetConstants.MinimumCompatibleClient)
    {
        if (!TryParse(reported, out (int Major, int Minor, int Build) client))
        {
            return false;
        }

        if (!TryParse(minimum, out (int Major, int Minor, int Build) floor))
        {
            // A minimum we cannot parse is our own bug, and must not cost every client its sync.
            return false;
        }

        return Compare(client, floor) < 0;
    }

    private static bool TryParse(string? value, out (int Major, int Minor, int Build) parsed)
    {
        parsed = default;

        if (string.IsNullOrWhiteSpace(value) || !Version.TryParse(value!.Trim(), out Version? version))
        {
            return false;
        }

        // Build is -1 when the version was written with two parts; that reads as 0 here.
        parsed = (version.Major, version.Minor, Math.Max(version.Build, 0));
        return true;
    }

    private static int Compare((int Major, int Minor, int Build) left, (int Major, int Minor, int Build) right)
    {
        if (left.Major != right.Major)
        {
            return left.Major.CompareTo(right.Major);
        }

        return left.Minor != right.Minor
            ? left.Minor.CompareTo(right.Minor)
            : left.Build.CompareTo(right.Build);
    }
}
