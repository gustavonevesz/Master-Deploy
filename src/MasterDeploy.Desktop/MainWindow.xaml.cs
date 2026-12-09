using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MasterDeploy.Desktop;

public partial class MainWindow : Window
{
    private readonly DashboardViewModel viewModel;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(12) };

    private readonly DispatcherTimer notificationRefresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private DiskNotifications? diskNotifications;

    public MainWindow(DashboardViewModel viewModel)
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(workArea.Width - 24, MinWidth, Width);
        Height = Math.Clamp(workArea.Height - 24, MinHeight, Height);
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
        this.viewModel = viewModel;
        DataContext = viewModel;
        refreshTimer.Tick += async (_, _) =>
        {
            if (WorkspaceTabs.SelectedIndex == 0)
                await viewModel.RefreshAsync();
        };
        notificationRefresh.Tick += async (_, _) =>
        {
            if (viewModel.IsRefreshing)
                return;

            notificationRefresh.Stop();
            await viewModel.RefreshAsync();
        };
        Loaded += async (_, _) =>
        {
            refreshTimer.Start();
            await Task.WhenAll(viewModel.RefreshAsync(), viewModel.IsoImages.LoadAsync());
        };
        Closed += (_, _) =>
        {
            refreshTimer.Stop();
            notificationRefresh.Stop();
            diskNotifications?.Dispose();
            viewModel.Stop();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            diskNotifications = new DiskNotifications(source, OnDiskChange);
            if (diskNotifications.IsRegistered)
                return;
        }
        viewModel.OnDiskNotificationUnavailable();
    }

    private void OnDiskChange(bool arrival)
    {
        viewModel.OnDiskNotification(arrival);
        notificationRefresh.Stop();
        notificationRefresh.Start();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleWindowMaximized(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (viewModel.IsSimulating)
        {
            e.Cancel = true;
            viewModel.Cancel.Execute(null);
        }
        base.OnClosing(e);
    }
}
