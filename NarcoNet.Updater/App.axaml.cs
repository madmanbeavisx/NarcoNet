using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using NarcoNet.Updater.Views;

namespace NarcoNet.Updater;

public class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new UpdateProgressWindow(ProgramEntry.Configuration!.TargetProcessId);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
