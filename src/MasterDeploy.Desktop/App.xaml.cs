using System.IO;
using System.Windows;
using MasterDeploy.Application;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;

namespace MasterDeploy.Desktop;

public partial class App : System.Windows.Application
{
    private FileStream? instanceLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MasterDeploy");
            Directory.CreateDirectory(directory);
            instanceLock = new FileStream(Path.Combine(directory, "desktop.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var journal = new LocalJournal(Path.Combine(directory, "simulation.sqlite"));
            journal.MarkInterrupted();
            ImagePreparationClient.RecoverInterrupted();
            var inventory = new SimulatedInventory([DashboardViewModel.InternalDisk]);
            var library = new IsoLibrary(Path.Combine(directory, "iso-library.sqlite"));
            var viewModel = new DashboardViewModel(inventory, new SimulationEngine(inventory, journal), journal, new WindowsStorage(), library);
            MainWindow = new MainWindow(viewModel);
            MainWindow.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show($"Falha ao abrir o armazenamento local do Master Deploy. {error.Message}",
                "Master Deploy", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instanceLock?.Dispose();
        base.OnExit(e);
    }
}
