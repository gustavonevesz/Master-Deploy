using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Windows.Media;
using MasterDeploy.Application;
using MasterDeploy.Desktop;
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

    [Fact]
    public void WindowLoadsDarkThemeAndDisablesConfirmationWithoutPlan()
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
                var tabs = Assert.IsType<TabControl>(window.FindName("WorkspaceTabs"));
                Assert.Equal(4, tabs.Items.Count);
                Assert.Equal("Biblioteca ISO", Assert.IsType<TabItem>(tabs.Items[1]).Header);
                Assert.Equal("Preparar em simulação", Assert.IsType<TabItem>(tabs.Items[2]).Header);
                Assert.False(viewModel.Run.CanExecute(null));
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
