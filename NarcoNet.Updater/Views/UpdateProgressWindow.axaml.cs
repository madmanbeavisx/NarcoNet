using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

using NarcoNet.Updater.Core;
using NarcoNet.Updater.Interfaces;
using NarcoNet.Updater.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Updater.Views;

public partial class UpdateProgressWindow : Window
{
    private readonly IFileUpdateService _fileUpdateService;
    private readonly ILogger _logger;
    private readonly IProcessMonitor _processMonitor;
    private readonly int _targetProcessId;
    private CancellationTokenSource? _cancellationTokenSource;

    // Parameterless constructor for Avalonia XAML loader
    public UpdateProgressWindow() : this(0) { }

    public UpdateProgressWindow(int targetProcessId)
    {
        InitializeComponent();

        _targetProcessId = targetProcessId;
        _logger = FileLogger.Instance;
        _processMonitor = new ProcessMonitorService(_logger);

        string dataDirectory = Path.Combine(Environment.CurrentDirectory, NarcoNetConstants.DataDirectoryName);
        string updateDirectory = Path.Combine(dataDirectory, NarcoNetConstants.PendingUpdatesDirectoryName);
        string removedFilesPath = Path.Combine(dataDirectory, NarcoNetConstants.RemovedFilesFileName);
        string updateManifestPath = Path.Combine(dataDirectory, NarcoNetConstants.UpdateManifestFileName);
        string previousSyncPath = Path.Combine(dataDirectory, NarcoNetConstants.PreviousSyncFileName);

        _fileUpdateService = new FileUpdateService(
            _logger,
            updateDirectory,
            removedFilesPath,
            Environment.CurrentDirectory,
            updateManifestPath,
            previousSyncPath
        );

        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await ExecuteUpdateSequenceAsync(_cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Update cancelled by user");
            ProgramEntry.ExitResult = ApplicationCoordinator.ExitCode.UserCancelled;
            Close();
        }
        catch (Exception ex)
        {
            _logger.LogException(ex, "Critical error during update");
            await MessageBoxWindow.ShowError(
                this,
                $"A critical error occurred during the update: {ex.Message}",
                "Update Failed"
            );
            ProgramEntry.ExitResult = ApplicationCoordinator.ExitCode.UpdateFailed;
            Close();
        }
    }

    private async Task ExecuteUpdateSequenceAsync(CancellationToken cancellationToken)
    {
        await WaitForProcessExitAsync(cancellationToken);
        if (cancellationToken.IsCancellationRequested) return;

        UpdateStatus(NarcoNetConstants.Messages.CopyingFiles);
        await _fileUpdateService.ApplyPendingUpdatesAsync(cancellationToken);
        if (cancellationToken.IsCancellationRequested) return;

        UpdateStatus(NarcoNetConstants.Messages.DeletingFiles);
        await _fileUpdateService.DeleteRemovedFilesAsync(cancellationToken);

        await CompleteUpdateAsync();
    }

    private async Task WaitForProcessExitAsync(CancellationToken cancellationToken)
    {
        await _processMonitor.WaitForProcessExitAsync(
            _targetProcessId,
            cancellationToken,
            secondsWaited => UpdateStatus($"{NarcoNetConstants.Messages.WaitingForTarkovClose} ({secondsWaited}s)")
        );
    }

    private async Task CompleteUpdateAsync()
    {
        UpdateStatus(NarcoNetConstants.Messages.UpdateComplete);

        Dispatcher.UIThread.Post(() =>
        {
            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = 100;
        });

        ProgramEntry.ExitResult = ApplicationCoordinator.ExitCode.Success;
        await Task.Delay(1500);
        Close();
    }

    private void UpdateStatus(string message)
    {
        Dispatcher.UIThread.Post(() => StatusText.Text = message);
        _logger.LogInformation(message);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        _cancellationTokenSource?.Cancel();
        ProgramEntry.ExitResult = ApplicationCoordinator.ExitCode.UserCancelled;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _cancellationTokenSource?.Cancel();
        base.OnClosing(e);
    }
}
