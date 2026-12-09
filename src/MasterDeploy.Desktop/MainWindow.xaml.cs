using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace MasterDeploy.Desktop;

public partial class MainWindow : Window
{
    private readonly DashboardViewModel viewModel;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(12) };

    public MainWindow(DashboardViewModel viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        DataContext = viewModel;
        refreshTimer.Tick += async (_, _) =>
        {
            if (WorkspaceTabs.SelectedIndex == 0)
                await viewModel.RefreshAsync();
        };
        Loaded += async (_, _) =>
        {
            refreshTimer.Start();
            await viewModel.RefreshAsync();
        };
        Closed += (_, _) =>
        {
            refreshTimer.Stop();
            viewModel.Stop();
        };
    }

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
