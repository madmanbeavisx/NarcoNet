namespace NarcoNet.Updater.Interfaces;

/// <summary>
///     Defines the contract for user interface operations.
/// </summary>
public interface IUserInterfaceService
{
    /// <summary>
    ///     Displays an error message to the user.
    /// </summary>
    void ShowError(string message, string title = "Error");

    /// <summary>
    ///     Displays a warning message to the user.
    /// </summary>
    void ShowWarning(string message, string title = "Warning");

    /// <summary>
    ///     Displays an informational message to the user.
    /// </summary>
    void ShowInformation(string message, string title = "Information");

    /// <summary>
    ///     Displays a confirmation dialog and returns the user's choice.
    /// </summary>
    bool ShowConfirmation(string message, string title = "Confirm");
}
