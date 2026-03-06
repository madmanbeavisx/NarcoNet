using Avalonia;

using NarcoNet.Updater.Core;

namespace NarcoNet.Updater;

/// <summary>
///     The main entry point for the NarcoNet Updater application.
///     Routes to silent mode (console-only) or GUI mode (Avalonia).
/// </summary>
public static class ProgramEntry
{
    /// <summary>
    ///     Configuration parsed from command-line arguments, used by the Avalonia App.
    /// </summary>
    public static ApplicationConfiguration? Configuration { get; private set; }

    /// <summary>
    ///     Exit result set by the GUI window on completion.
    /// </summary>
    public static int ExitResult { get; set; } = ApplicationCoordinator.ExitCode.Success;

    /// <summary>
    ///     The main entry point for the application.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>Exit code (0 for success, non-zero for failure).</returns>
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Configuration = ApplicationConfiguration.TryParseFromArguments(args, out string? parseError);

            if (Configuration == null)
            {
                Console.WriteLine($"Invalid arguments: {parseError}");
                Console.WriteLine();
                Console.WriteLine(ApplicationConfiguration.UsageMessage);
                return ApplicationCoordinator.ExitCode.InvalidArguments;
            }

            if (Configuration.IsSilentMode)
            {
                ApplicationCoordinator coordinator = new(Configuration);
                return coordinator.Execute();
            }

            // GUI mode: start Avalonia
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return ExitResult;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Fatal error: {ex.Message}");
            Console.WriteLine($"Stack trace: {ex.StackTrace}");
            return ApplicationCoordinator.ExitCode.UnexpectedError;
        }
    }

    /// <summary>
    ///     Builds the Avalonia application with platform detection and Fluent theme.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
