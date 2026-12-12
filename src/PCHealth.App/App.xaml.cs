using System.Windows;
using System.Windows.Threading;
using PCHealth.App.ViewModels;
using PCHealth.Core.Settings;
using PCHealth.Platform.Perf;
using PCHealth.Platform.Storage;

namespace PCHealth.App;

public partial class App : Application
{
    private PerfSampler? _sampler;
    private DashboardViewModel? _dashboard;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Settings page arrives in Phase 6; until then the defaults from the spec apply.
        var settings = HealthSettings.Default;
        _sampler = new PerfSampler();
        _dashboard = new DashboardViewModel(new WmiDriveDetector(), _sampler, settings);

        var window = new MainWindow { DataContext = _dashboard };
        MainWindow = window;
        window.Show();
        _dashboard.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dashboard?.Dispose();
        _sampler?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Something went wrong:\n\n{e.Exception.Message}\n\nPC Health is read-only, so nothing on your PC was changed.",
            "PC Health", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
