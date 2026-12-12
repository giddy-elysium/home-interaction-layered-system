using System.Windows;
using System.Windows.Threading;
using PCHealth.App.Services;
using PCHealth.App.ViewModels;
using PCHealth.Core.Monitoring;
using PCHealth.Core.Settings;
using PCHealth.Data;
using PCHealth.Platform.Elevation;
using PCHealth.Platform.Perf;
using PCHealth.Platform.Storage;

namespace PCHealth.App;

public partial class App : Application
{
    private PerfSampler? _sampler;
    private MonitorService? _monitor;
    private DashboardViewModel? _dashboard;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Settings page arrives in Phase 6; until then the defaults from the spec apply.
        var settings = HealthSettings.Default;
        var history = new SqliteHealthHistory(SqliteHealthHistory.DefaultPath);

        _sampler = new PerfSampler();
        _monitor = new MonitorService(
            new WmiDriveDetector(),
            new DriveHealthMonitor(new DiskHealthReader(), history),
            new MaintenanceChecks(),
            new ElevatedHelperClient(),
            settings);

        _dashboard = new DashboardViewModel(_monitor, _sampler);
        var driveHealth = new DriveHealthViewModel(_monitor, Confirm);

        var window = new MainWindow { DataContext = new MainViewModel(_dashboard, driveHealth) };
        MainWindow = window;
        window.Show();

        _dashboard.Start();
        _monitor.Start();
    }

    private bool Confirm(string title, string message) =>
        MessageBox.Show(MainWindow, message, title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;

    protected override void OnExit(ExitEventArgs e)
    {
        _dashboard?.Dispose();
        _monitor?.Dispose();
        _sampler?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Something went wrong:\n\n{e.Exception.Message}\n\nPC Health only reads information, so nothing on your PC was changed.",
            "PC Health", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
