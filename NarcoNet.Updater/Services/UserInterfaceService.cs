using NarcoNet.Updater.Interfaces;

namespace NarcoNet.Updater.Services;

/// <summary>
///     Console-based implementation of UI operations for silent mode.
///     GUI mode uses Avalonia windows directly.
/// </summary>
public class UserInterfaceService : IUserInterfaceService
{
    /// <inheritdoc />
    public void ShowError(string message, string title = "Error")
    {
        Console.WriteLine($"[ERROR] {title}: {message}");
    }

    /// <inheritdoc />
    public void ShowWarning(string message, string title = "Warning")
    {
        Console.WriteLine($"[WARNING] {title}: {message}");
    }

    /// <inheritdoc />
    public void ShowInformation(string message, string title = "Information")
    {
        Console.WriteLine($"[INFO] {title}: {message}");
    }

    /// <inheritdoc />
    public bool ShowConfirmation(string message, string title = "Confirm")
    {
        Console.WriteLine($"[CONFIRM] {title}: {message}");
        return true; // Auto-confirm in silent mode
    }
}
