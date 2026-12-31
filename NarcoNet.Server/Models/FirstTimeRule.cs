namespace NarcoNet.Server.Models;

/// <summary>
///     Files a player is given once and then owns: a changed copy is not an update, and a deleted
///     one does not come back.
/// </summary>
/// <param name="Path">A path or pattern, written like an exclusion.</param>
/// <param name="Round">Raise it to replace every player's copy once more.</param>
public sealed record FirstTimeRule(string Path, int Round = 1);
