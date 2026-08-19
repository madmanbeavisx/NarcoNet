namespace NarcoNet.Services;

/// <summary>
///     Which profile this client asks to sync as, and whether that was the admin's explicit choice.
/// </summary>
/// <param name="Name">Profile name, or empty for none.</param>
/// <param name="Explicit">
///     True when the name came from configuration (the NARCONET_PROFILE environment variable) rather
///     than being inferred from the installed plugins. A name is only ever inferred for a Fika raid
///     host, which refuses to sync at all when the server does not apply it, so this distinguishes
///     the two ways a client arrived at the same name rather than deciding what happens next.
/// </param>
public readonly record struct ProfileSelection(string Name, bool Explicit);
