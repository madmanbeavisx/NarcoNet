namespace NarcoNet.Utilities;

/// <param name="Hash">Of the whole file. Empty for a directory or a file that could not be read.</param>
/// <param name="Directory">An empty directory.</param>
/// <param name="Group">Only for the group this client's player is in.</param>
/// <param name="Once">
///     Zero for a file that must always match. Otherwise the player is given it once and then owns
///     it, and this is the round: a higher one than they were given replaces their copy.
/// </param>
public record ModFile(string Hash, bool Directory = false, bool Group = false, int Once = 0);
