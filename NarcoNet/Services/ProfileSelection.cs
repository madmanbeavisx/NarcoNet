namespace NarcoNet.Services;

/// <summary>
///     Which profile this client asks to sync as, and whether that was the admin's explicit choice.
/// </summary>
/// <param name="Name">Profile name, or empty for none.</param>
/// <param name="Explicit">
///     True when the name came from configuration (the NARCONET_PROFILE environment variable) rather
///     than being inferred from the installed plugins. It decides how loudly to complain when the
///     server does not apply it: a name someone typed and the server rejected is a mistake worth a
///     warning, while an inferred name simply means the server has no profiles configured yet.
/// </param>
public readonly record struct ProfileSelection(string Name, bool Explicit);
