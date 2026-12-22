using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media;
using MasterDeploy.Application;
using MasterDeploy.Desktop;
using MasterDeploy.Domain;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;

namespace MasterDeploy.Tests;

public sealed class ReadOnlyTests
{
    [Fact]
    public async Task HashReadsFileAndComparesButDoesNotValidateIsoStructure()
    {
        var directory = Directory.CreateTempSubdirectory("masterdeploy-iso-");
        try
        {
            var iso = Path.Combine(directory.FullName, "synthetic.iso");
            byte[] bytes = [1, 2, 3];
            await File.WriteAllBytesAsync(iso, bytes);
            var reference = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.True((await IsoHash.ReadAsync(iso, reference, CancellationToken.None)).MatchesReference);
            Assert.False((await IsoHash.ReadAsync(iso, new string('0', 64), CancellationToken.None)).MatchesReference);
            Assert.Null((await IsoHash.ReadAsync(iso, null, CancellationToken.None)).MatchesReference);
            await Assert.ThrowsAsync<ArgumentException>(() => IsoHash.ReadAsync(iso, "invalid", CancellationToken.None));
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                IsoHash.ReadAsync(Path.Combine(directory.FullName, "absent.iso"), null, CancellationToken.None));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void UsbObservationSeparatesEvidenceAndHypothesis()
    {
        var observation = new StorageObservation([], [new("Interface de teste", "UASPStor", "USB", null, false)], []);
        var finding = Assert.Single(HardwareDiagnostics.Analyze(observation));
        Assert.Contains("Get-Disk", finding.Observation);
        Assert.NotNull(finding.PossibleCause);
        Assert.NotNull(finding.Action);
    }

    [Theory]
    [InlineData(@"\\.\PhysicalDrive1")]
    [InlineData(@"\\?\GLOBALROOT\Device\Harddisk1#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}")]
    public void InterfaceEvidenceRejectsPathsOutsideTheDiskInterface(string path)
    {
        var disk = DashboardViewModel.InternalDisk with { Number = 1, DevicePath = path };
        var evidence = StorageVolumes.ObserveInterface(disk);
        Assert.Equal(1, evidence.ExpectedDisk);
        Assert.Null(evidence.ObservedDisk);
        Assert.Contains("PnP", evidence.Issue);
    }

    [Fact]
    public async Task SingleScreenRechecksTheSsdAndExportsTheEntireSession()
    {
        var directory = Directory.CreateTempSubdirectory("masterdeploy-dashboard-");
        try
        {
            var system = DashboardViewModel.InternalDisk;
            var ssd = new DiskSnapshot(2, "Externo", 128L << 30, "USB", "test-target", "test-serial",
                "test-path", false, false, false, false, false, "Healthy", "Online", "GPT", []);
            var attached = new StorageObservation([system, ssd], [], [], new(0, [], []));
            var observation = attached;
            var inventory = new SimulatedInventory([system]);
            var journal = new LocalJournal(Path.Combine(directory.FullName, "history.sqlite"));
            var library = new IsoLibrary(Path.Combine(directory.FullName, "iso-library.sqlite"));
            var dashboard = new DashboardViewModel(inventory, new SimulationEngine(inventory, journal), journal,
                _ => Task.FromResult(observation), library);
            var imagePath = Path.Combine(directory.FullName, "Windows 11.iso");
            await File.WriteAllBytesAsync(imagePath, [1]);
            dashboard.IsoImages.Selected = IsoLibraryRow.Read(new(imagePath, null));

            await dashboard.RefreshAsync();
            Assert.Equal(ssd, dashboard.SelectedDevice?.Disk);
            Assert.Equal(2, dashboard.Devices.Count);
            dashboard.SelectedDevice = dashboard.Devices.Single(row => row.Disk == system);
            Assert.Equal(DiskSafety.Protected, dashboard.SelectedDevice.Safety);
            Assert.False(dashboard.CreatePhysical.CanExecute(null));
            Assert.Contains("Protegido", dashboard.DeviceStatus);
            dashboard.SelectedDevice = dashboard.Devices.Single(row => row.Disk == ssd);
            dashboard.Firmware = "Legacy";
            Assert.False(dashboard.Run.CanExecute(null));
            dashboard.Firmware = "UEFI";
            Assert.True(dashboard.Run.CanExecute(null));
            observation = attached with { Disks = [system, ssd with { Serial = "replacement" }] };
            await dashboard.RunAsync();
            Assert.Empty(journal.Read(20));
            Assert.Contains("não pôde ser confirmado", dashboard.SimulationStatus);

            observation = attached;
            await dashboard.RefreshAsync();
            await dashboard.RunAsync();
            Assert.Equal(OperationState.Completed, journal.Read(20)[0].State);
            Assert.DoesNotContain(inventory.Read().Disks, disk => disk.Serial == ssd.Serial);
            dashboard.OnDiskNotification(arrival: false);
            observation = attached with { Disks = [system] };
            await dashboard.RefreshAsync();

            var file = Path.Combine(directory.FullName, "report.json");
            await dashboard.WriteReportAsync(file);
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            var root = report.RootElement;
            Assert.Equal(3, root.GetProperty("SchemaVersion").GetInt32());
            Assert.Equal("Stale", root.GetProperty("LastPreflight").GetProperty("Validity").GetString());
            Assert.Equal("Protected", root.GetProperty("Disks")[0].GetProperty("Assessment").GetProperty("Safety").GetString());
            Assert.Equal("Windows 11.iso", root.GetProperty("Configuration").GetProperty("Iso").GetString());
            Assert.Contains(root.GetProperty("ProtectedPaths").EnumerateArray(),
                entry => entry.GetProperty("Role").GetString() == "ISO selecionada");
            Assert.Equal("Completed", root.GetProperty("SimulationHistory")[0].GetProperty("State").GetString());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void WindowLoadsSingleDarkWorkspaceAndDisablesCreationWithoutDevice()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            var directory = Directory.CreateTempSubdirectory("masterdeploy-wpf-");
            try
            {
                var inventory = new SimulatedInventory([]);
                var journal = new LocalJournal(Path.Combine(directory.FullName, "history.sqlite"));
                var viewModel = new DashboardViewModel(inventory, new SimulationEngine(inventory, journal), journal, new WindowsStorage(),
                    new IsoLibrary(Path.Combine(directory.FullName, "iso-library.sqlite")));
                var window = new MainWindow(viewModel);
                var background = Assert.IsType<SolidColorBrush>(window.Background);
                Assert.True(background.Color.R < 80 && background.Color.G < 80 && background.Color.B < 80);
                Assert.IsType<DrawingImage>(window.FindResource("MasterDeployMark"));
                var inventoryGrid = Assert.IsType<DataGrid>(window.FindName("InventoryGrid"));
                Assert.Same(window.FindResource("DefaultDataGridStyle"), inventoryGrid.Style.BasedOn);
                var refreshButton = Assert.IsType<Button>(window.FindName("RefreshInventoryButton"));
                Assert.Same(window.FindResource("DefaultButtonStyle"), refreshButton.Style.BasedOn);
                Assert.IsType<ComboBox>(window.FindName("DevicePicker"));
                Assert.IsType<ComboBox>(window.FindName("IsoPicker"));
                Assert.IsType<ComboBox>(window.FindName("FirmwarePicker"));
                Assert.IsType<Button>(window.FindName("ExportReportButton"));
                Assert.False(Assert.IsType<Expander>(window.FindName("ReportDetails")).IsExpanded);
                Assert.False(viewModel.Run.CanExecute(null));
                Assert.False(viewModel.CreatePhysical.CanExecute(null));
                var versionLabel = Assert.IsType<TextBlock>(window.FindName("InstalledVersionLabel"));
                Assert.Equal(nameof(DashboardViewModel.InstalledVersion), versionLabel.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.Equal($"v{viewModel.BuildInformation.Split('+')[0]}", viewModel.InstalledVersion);
                Assert.Contains("Master Health Estoque", Assert.IsType<TextBlock>(window.FindName("SupportedProfilesLabel")).Text);
                window.Close();
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { directory.Delete(recursive: true); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "A janela WPF excedeu o tempo de carregamento.");
        failure?.Throw();
    }
}
