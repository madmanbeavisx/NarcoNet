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

    public bool IsEmpty => DirectoriesToCreate.Count == 0 && FilesToRemove.Count == 0;
}
