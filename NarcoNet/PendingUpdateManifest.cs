namespace NarcoNet;

/// <summary>
///     Describes the non-file half of a staged restart-required update: directories to create and
///     files to delete. Written next to PendingUpdates/ as soon as the download finishes, so the
///     update survives the game being closed before the player clicks "restart".
///
///     Both lists are already filtered by RestartRequired / DeleteRemovedFiles / Enforced at staging
///     time and are gameroot-relative, so applying them needs no server data — which is what makes
///     it possible to resume at startup, before NarcoNet has talked to the server.
/// </summary>
public sealed record PendingUpdateManifest
{
    public List<string> DirectoriesToCreate { get; init; } = [];

    public List<string> FilesToRemove { get; init; } = [];

    /// <summary>
    ///     The exclusions the lists above were built under, re-checked when they are applied. Written
    ///     down rather than fetched, for the same reason as the rest of this file: the apply happens
    ///     at startup, before the server has been asked anything. Empty in a manifest an older client
    ///     staged.
    /// </summary>
    public List<string> Exclusions { get; init; } = [];

    public bool IsEmpty => DirectoriesToCreate.Count == 0 && FilesToRemove.Count == 0;
}
