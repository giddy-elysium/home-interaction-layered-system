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
    private ActionService? _actions;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Settings page arrives in Phase 6; until then the defaults from the spec apply.
        var settings = HealthSettings.Default;
        var database = new Database(Database.DefaultPath);
        var history = new SqliteHealthHistory(database);
        _actions = new ActionService(new ElevatedSessionFactory(), new SqliteActivityLog(database), Confirm);

        _sampler = new PerfSampler();
        _monitor = new MonitorService(
            new WmiDriveDetector(),
            new DriveHealthMonitor(new DiskHealthReader(), history),
            new MaintenanceChecks(),
            settings);

        _dashboard = new DashboardViewModel(_monitor, _sampler);
        var driveHealth = new DriveHealthViewModel(_monitor, _actions, Confirm);
        var space = new SpaceViewModel(
            new CleanupViewModel(_actions, _monitor, Confirm),
            new SpaceScanViewModel(_monitor),
            new SystemFilesViewModel(_monitor, _actions, Confirm));
        var activity = new ActivityViewModel(_actions);

        var window = new MainWindow { DataContext = new MainViewModel(_dashboard, driveHealth, space, activity) };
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
        if (_actions is { } actions) Task.Run(() => actions.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(6)); // tells the admin helper to exit
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Something went wrong:\n\n{e.Exception.Message}\n\nCheck the Activity screen to see what was done before this happened.",
            "PC Health", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
