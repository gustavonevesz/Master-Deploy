using System.IO;
using System.Text.Json;
using MasterDeploy.Domain;
using System.Windows;
using MasterDeploy.Application;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;

namespace MasterDeploy.Desktop;

public partial class App : System.Windows.Application
{
    private FileStream? instanceLock;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--validar-uac-leitura", var isoPath, var operation] &&
            Guid.TryParseExact(operation, "N", out var probe))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await ValidateReadOnlyElevationAsync(isoPath, probe); Shutdown(0); }
            catch (Exception error)
            {
                WriteProbe(probe, new { Error = error.Message });
                Shutdown(1);
            }
            return;
        }
        try
        {
            HostEnvironment.ValidateHost();
            var directory = HostEnvironment.DataRoot;
            Directory.CreateDirectory(directory);
            instanceLock = new FileStream(Path.Combine(directory, "desktop.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var journal = new LocalJournal(Path.Combine(directory, "simulation.sqlite"));
            journal.MarkInterrupted();
            await HostEnvironment.ValidateImageVolumeAsync(CancellationToken.None);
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

    private static async Task ValidateReadOnlyElevationAsync(string isoPath, Guid probe)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var token = timeout.Token;
        var inventory = await new WindowsStorage().ReadAsync(token);
        var targets = inventory.Disks.Where(disk => StoragePreflight.Assess(disk, inventory).Safety == DiskSafety.ReadOnlyInventory)
            .ToArray();
        if (targets.Length != 1)
            throw new InvalidOperationException("A validação de leitura exige um único SSD externo reconhecido.");
        var source = await Task.Run(() => DeploymentMedia.InspectAsync(isoPath, token), token);
        var attempts = new List<PhysicalCheckResult>();
        for (int i = 0; i < 2; i++)
        {
            attempts.Add(await PhysicalProtocol.RequestAsync(
                new(Guid.NewGuid(), targets[0], source, DateTimeOffset.UtcNow), token));
            WriteProbe(probe, new { ReadOnly = true, Attempts = attempts });
        }
    }

    private static void WriteProbe(Guid probe, object evidence)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MasterDeploy", "UacChecks");
        Directory.CreateDirectory(directory);
        var report = Path.Combine(directory, $"{probe:N}.json");
        var temporary = report + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, report, overwrite: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instanceLock?.Dispose();
        base.OnExit(e);
    }
}
