using NarcoNet.Updater.Interfaces;
using NarcoNet.Updater.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Updater.Core;

/// <summary>
///     Coordinates the update operation for silent (non-GUI) mode.
///     GUI mode is handled directly by the Avalonia application.
/// </summary>
public sealed class ApplicationCoordinator
{
    private readonly ApplicationConfiguration _configuration;
    private readonly IFileUpdateService _fileUpdateService;
    private readonly ILogger _logger;
    private readonly IProcessMonitor _processMonitor;

    /// <summary>
    ///     Initializes the coordinator, resolves the game directory, and sets up services.
    /// </summary>
    /// <param name="configuration">The parsed command-line configuration.</param>
    public ApplicationCoordinator(ApplicationConfiguration configuration)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

        _logger = FileLogger.Instance;
        _processMonitor = new ProcessMonitorService(_logger);

        // Find the SPT game directory (look for EscapeFromTarkov.exe)
        string workingDirectory = FindGameDirectory();
        if (workingDirectory != Directory.GetCurrentDirectory())
        {
            _logger.LogDebug($"Changing working directory to: {workingDirectory}");
            Directory.SetCurrentDirectory(workingDirectory);
        }

        string dataDirectory = Path.Combine(
            Directory.GetCurrentDirectory(),
            NarcoNetConstants.DataDirectoryName
        );

        string updateDirectory = Path.Combine(
            dataDirectory,
            NarcoNetConstants.PendingUpdatesDirectoryName
        );

        string removedFilesPath = Path.Combine(
            dataDirectory,
            NarcoNetConstants.RemovedFilesFileName
        );

        string updateManifestPath = Path.Combine(
            dataDirectory,
            NarcoNetConstants.UpdateManifestFileName
        );

        string previousSyncPath = Path.Combine(
            dataDirectory,
            NarcoNetConstants.PreviousSyncFileName
        );

        _fileUpdateService = new FileUpdateService(
            _logger,
            updateDirectory,
            removedFilesPath,
            Directory.GetCurrentDirectory(),
            updateManifestPath,
            previousSyncPath
        );
    }

    /// <summary>
    ///     Runs the silent update operation.
    /// </summary>
    /// <returns>The operation result code (0 = success, other = failure).</returns>
    public int Execute()
    {
        try
        {
            _logger.LogInformation($"Starting {NarcoNetConstants.FullProductName} updater");
            _logger.LogDebug($"Mode: Silent");
            _logger.LogDebug($"Target process ID: {_configuration.TargetProcessId}");

            if (!ValidateExecutionEnvironment())
            {
                return ExitCode.EnvironmentValidationFailed;
            }

            if (!_fileUpdateService.HasPendingUpdates())
            {
                _logger.LogDebug("No pending updates found.");
                return ExitCode.Success;
            }

            return ExecuteSilentMode();
        }
        catch (Exception ex)
        {
            _logger.LogException(ex, "Fatal error in updater");
            return ExitCode.UnexpectedError;
        }
    }

    /// <summary>
    ///     Verifies the execution environment is valid.
    /// </summary>
    private bool ValidateExecutionEnvironment()
    {
        if (!File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "EscapeFromTarkov.exe")))
        {
            _logger.LogError("EscapeFromTarkov.exe not found in current directory");
            return false;
        }

        string dataDirectory = Path.Combine(
            Directory.GetCurrentDirectory(),
            NarcoNetConstants.DataDirectoryName
        );

        if (!Directory.Exists(dataDirectory))
        {
            _logger.LogError("Staging directory does not exist");
            return false;
        }

        _logger.LogDebug("Environment validation completed");
        return true;
    }

    /// <summary>
    ///     Runs the update operation in silent mode (no UI).
    /// </summary>
    private int ExecuteSilentMode()
    {
        try
        {
            _logger.LogInformation("Silent operation initiated...");

            WaitForProcessExitSynchronously();

            _logger.LogDebug("Applying pending updates...");
            _fileUpdateService.ApplyPendingUpdatesAsync(CancellationToken.None).Wait();

            _logger.LogDebug("Deleting removed files...");
            _fileUpdateService.DeleteRemovedFilesAsync(CancellationToken.None).Wait();

            _logger.LogInformation("Update completed successfully");
            return ExitCode.Success;
        }
        catch (Exception ex)
        {
            _logger.LogException(ex, "Silent update failed");
            return ExitCode.UpdateFailed;
        }
    }

    /// <summary>
    ///     Blocks until the target process exits.
    /// </summary>
    private void WaitForProcessExitSynchronously()
    {
        int iterationCount = 0;

        while (_processMonitor.IsProcessRunning(_configuration.TargetProcessId))
        {
            iterationCount++;
            _logger.LogDebug($"Waiting for target process to exit (check #{iterationCount})...");
            Thread.Sleep(1000);
        }

        _logger.LogDebug("Target process exited, proceeding with update");
    }

    /// <summary>
    ///     Finds the SPT game directory by looking for EscapeFromTarkov.exe
    /// </summary>
    private static string FindGameDirectory()
    {
        string currentDir = Directory.GetCurrentDirectory();

        if (File.Exists(Path.Combine(currentDir, "EscapeFromTarkov.exe")))
        {
            return currentDir;
        }

        string[] subdirs = Directory.GetDirectories(currentDir);
        foreach (string subdir in subdirs)
        {
            if (File.Exists(Path.Combine(subdir, "EscapeFromTarkov.exe")))
            {
                return subdir;
            }
        }

        return currentDir;
    }

    /// <summary>
    ///     Operation result codes.
    /// </summary>
    public static class ExitCode
    {
        public const int Success = 0;
        public const int InvalidArguments = 1;
        public const int EnvironmentValidationFailed = 2;
        public const int UpdateFailed = 3;
        public const int UserCancelled = 4;
        public const int UnexpectedError = 99;
    }
}
