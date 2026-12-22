using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;
using Microsoft.Win32;

namespace MasterDeploy.Desktop;

public sealed class DashboardViewModel : INotifyPropertyChanged
{
    private const long GiB = 1L << 30;
    private readonly SimulatedInventory inventory;
    private readonly SimulationEngine engine;
    private readonly IOperationJournal journal;
    private readonly Func<CancellationToken, Task<StorageObservation>> readStorage;
    private readonly StorageSession storageSession = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? running;
    private StorageObservation? observation;
    private DateTimeOffset? lastReadAt;
    private (DateTimeOffset At, string Message)? lastReadFailure;
    private bool refreshing;
    private CancellationTokenSource? checkingPhysical;
    private PhysicalCheckResult? physicalCheck;
    private DeploymentSource? inspectedSource;
    private IReadOnlyList<PlannedPartition>? physicalLayout;
    private long physicalRevision;
    private ImagePreparation? imagePreparation;
    private (string RawPath, PhysicalWriteChallenge Challenge)? completedWrite;

    internal static DiskSnapshot InternalDisk { get; } = new(0, "Sistema virtual", 512 * GiB, "NVMe",
        "synthetic-system-id", "MD-SYSTEM", "synthetic/system", true, true, false, false, false, "Healthy", "Online", "GPT", []);

    private static readonly DiskSnapshot ExternalDisk = new(3, "SSD USB virtual", 128 * GiB, "USB",
        "synthetic-target-id", "MD-USB-128", "synthetic/usb", false, false, false, false, false, "Healthy", "Online", "GPT",
        [new PartitionSnapshot(1, 1 << 20, 100 * GiB, "Dados", "T")]);

    public DashboardViewModel(SimulatedInventory inventory, SimulationEngine engine, IOperationJournal journal, WindowsStorage windowsStorage, IsoLibrary isoLibrary)
        : this(inventory, engine, journal, windowsStorage.ReadAsync, isoLibrary) { }

    internal DashboardViewModel(SimulatedInventory inventory, SimulationEngine engine, IOperationJournal journal,
        Func<CancellationToken, Task<StorageObservation>> readStorage, IsoLibrary isoLibrary)
    {
        this.inventory = inventory;
        this.engine = engine;
        this.journal = journal;
        this.readStorage = readStorage;
        Refresh = new ActionCommand(RefreshAsync, () => !refreshing && CanConfigure);
        Preflight = new ActionCommand(() => RefreshAsync(SelectedDevice?.Disk), () => !refreshing && CanConfigure && SelectedDevice is not null);
        ExportDiagnostics = new ActionCommand(ExportAsync, () => lastReadAt is not null && CanConfigure);
        IsoImages = new IsoLibraryViewModel(isoLibrary, lifetime.Token);
        IsoImages.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(IsoLibraryViewModel.WindowsVersion))
                Changed(nameof(IsPhysicalProfile));
        };
        Run = new ActionCommand(RunAsync, () => !refreshing && CanConfigure && !IsoImages.IsBusy &&
            SelectedDevice is { Safety: DiskSafety.ReadOnlyInventory } && IsoImages.Selected is { Available: true } &&
            (IsoImages.WindowsVersion != 11 || Firmware == Firmwares[0]));
        CheckPhysical = new ActionCommand(() => CheckPhysicalAsync(false), CanCheckPhysical);
        PrepareImage = new ActionCommand(PrepareImageAsync, CanCheckPhysical);
        CreatePhysical = new ActionCommand(() => RunPhysicalArtifactAsync(false), CanCheckPhysical);
        VerifyPhysical = new ActionCommand(() => RunPhysicalArtifactAsync(true),
            () => completedWrite is { } receipt && receipt.Challenge.Seal.BootFirmware == SelectedFirmware &&
                (receipt.Challenge.Seal.StockSha256 is not null) == IsStockProfile && CanCheckPhysical());
        CheckAsAdministrator = new ActionCommand(() => CheckPhysicalAsync(true), CanCheckPhysical);
        Cancel = new ActionCommand(() => (running ?? checkingPhysical)?.Cancel(), () => !CanConfigure);
        ReloadHistory();
    }

    private static readonly SimulationImage[] Images =
    [
        new("Windows 11 Pro x64 (simulado)", 11, "Pro", "x64", 25 * GiB, 6 * GiB, 5 * GiB, 2),
        new("Windows 10 Pro x64 (simulado)", 10, "Pro", "x64", 20 * GiB, 4 * GiB, 3 * GiB, 2)
    ];
    public string BuildInformation => typeof(DashboardViewModel).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
    public string InstalledVersion => $"v{BuildInformation.Split('+')[0]}";
    public string[] Modes { get; } = ["Instalação direta", "Mídia instaladora"];
    public string[] Firmwares { get; } = ["UEFI", "Legacy"];
    public string[] DeploymentProfiles { get; } = ["Windows básico", "Master Health Estoque"];
    public string DeploymentProfile { get => field; set { field = value; Changed(); } } = "Windows básico";

    public string Mode { get => field; set { field = value; Changed(); } } = "Instalação direta";
    public string Firmware { get => field; set { field = value; Changed(); } } = "UEFI";
    public bool FailFormatting { get; set; }

    public string InventoryStatus { get; private set; } = "Aguardando consulta apenas de leitura.";
    public string ReportStatus { get; private set; } = "";
    public string Diagnostics { get; private set; } = "";
    public string PreflightStatus { get; private set; } = "Selecione o SSD e clique em Pré-verificar disco.";
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public string DeviceStatus => SelectedDevice is { } row
        ? $"{row.Classification} · {string.Join(" ", row.Reasons)}"
        : Devices.Count == 0 ? "Nenhum disco acessível foi detectado." : "Selecione o dispositivo. Apenas um SSD externo elegível pode ser preparado.";
    public DeviceRow? SelectedDevice { get => field; set { field = value; Changed(); Changed(nameof(DeviceStatus)); Changed(nameof(SelectedDetails)); } }
    public string SelectedDetails => SelectedDevice is { Disk: var disk }
        ? $"Disco {disk.Number}  ·  Barramento: {disk.Bus}  ·  Transporte: {disk.Transport ?? "não confirmado"}  ·  " +
          $"Setores lógico/físico: {disk.LogicalSector?.ToString() ?? "?"}/{disk.PhysicalSector?.ToString() ?? "?"} bytes  ·  " +
          $"Fabricante: {disk.Manufacturer ?? "indisponível"}  ·  Série informada pelo Windows (pode ser da ponte): {disk.Serial ?? "indisponível"}  ·  " +
          $"Estado: {disk.Status ?? "indisponível"}  ·  Saúde: {disk.Health ?? "indisponível"}  ·  Escrita bloqueada: {YesNo(disk.IsReadOnly)}"
        : "Selecione um disco para ver detalhes e partições.";
    public string SimulationStatus { get; private set; } = "";
    public IReadOnlyList<HistoryRow> History { get; private set; } = [];
    public bool IsSimulating => running is not null;
    public bool CanConfigure => !IsSimulating && checkingPhysical is null;
    public bool IsBusyOperation => !CanConfigure;
    public bool IsPhysicalProfile => Mode == Modes[0] && Firmwares.Contains(Firmware) &&
        DeploymentProfiles.Contains(DeploymentProfile);
    private bool IsStockProfile => DeploymentProfile == DeploymentProfiles[1];
    private Domain.Firmware SelectedFirmware => Firmware == Firmwares[0] ? Domain.Firmware.Uefi : Domain.Firmware.Legacy;
    public string PhysicalElapsed { get; private set; } = "";
    public bool IsPhysicalTransferRunning { get; private set; }
    public string PhysicalStatus { get; private set; } = "";
    public ICommand CheckPhysical { get; }
    public ICommand PrepareImage { get; }
    public ICommand CreatePhysical { get; }
    public ICommand VerifyPhysical { get; }
    public bool ValidateVirtualClone { get; set; }
    public string ImagePreparationStatus { get; private set; } = "";
    public string PreparedSourceDescription { get; private set; } = "";
    public ICommand CheckAsAdministrator { get; }
    internal bool IsRefreshing => refreshing;

    public ICommand Refresh { get; }
    public ICommand Preflight { get; }
    public ICommand ExportDiagnostics { get; }
    public IsoLibraryViewModel IsoImages { get; }
    public ICommand Run { get; }
    public ICommand Cancel { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public Task RefreshAsync() => RefreshAsync(null);

    private async Task RefreshAsync(DiskSnapshot? target)
    {
        if (refreshing || lifetime.IsCancellationRequested)
            return;

        refreshing = true;
        var startingRevision = storageSession.NotificationRevision;
        InventoryStatus = "Consultando o Windows em modo de leitura…";
        Changed(nameof(InventoryStatus));
        try
        {
            var result = await readStorage(lifetime.Token);
            lastReadAt = DateTimeOffset.Now;
            var selected = SelectedDevice?.Disk;
            Devices = result.Disks.Select(disk =>
            {
                var assessment = StoragePreflight.Assess(disk, result);
                return new DeviceRow(disk, assessment.Safety, assessment.Reasons);
            }).ToArray();
            var eligible = Devices.Where(row => row.Safety == DiskSafety.ReadOnlyInventory).Take(2).ToArray();
            Changed(nameof(Devices));
            SelectedDevice = Devices.FirstOrDefault(row => selected is not null && StoragePolicy.SameInterfaceSnapshot(row.Disk, selected))
                ?? (selected is null && eligible.Length == 1 ? eligible[0] : null);
            observation = result;
            storageSession.Observe(result, lastReadAt.Value);
            if (target is not null)
                storageSession.Preflight(target, result, lastReadAt.Value, startingRevision);
            ShowPreflight();
            var findings = HardwareDiagnostics.Analyze(result);
            Diagnostics = findings.Count == 0 ? "As fontes consultadas não sinalizaram ocorrências." : string.Join(
                Environment.NewLine + Environment.NewLine, findings.Select(finding => string.Join(Environment.NewLine,
                    new[] { finding.Observation, finding.PossibleCause, finding.Action }.OfType<string>())));
            InventoryStatus = $"{Devices.Count} disco(s) · {result.PlugAndPlay.Length} dispositivo(s) PnP de armazenamento · {DateTime.Now:t}";
        }
        catch (Exception error) when (!lifetime.IsCancellationRequested)
        {
            observation = null;
            lastReadAt = DateTimeOffset.Now;
            lastReadFailure = (lastReadAt.Value, error.Message);
            storageSession.ObserveFailure(lastReadAt.Value, target, error.Message);
            ShowPreflight();
            Devices = [];
            SelectedDevice = null;
            Changed(nameof(Devices));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            refreshing = false;
            Changed(nameof(Diagnostics));
            Changed(nameof(InventoryStatus));
        }
    }

    public void OnDiskNotification(bool arrival)
    {
        storageSession.ObserveNotification(DateTimeOffset.Now, arrival);
        ShowPreflight();
    }

    public void OnDiskNotificationUnavailable() => storageSession.ObserveNotificationFailure(DateTimeOffset.Now);

    private void ShowPreflight()
    {
        if (storageSession.LastPreflight is not { } record)
            return;

        var assessment = record.Assessment;
        PreflightStatus = record.Validity switch
        {
            PreflightValidity.Stale => $"Disco {assessment.Number} · Pré-verificação desatualizada. {record.ValidityReason}",
            PreflightValidity.Unconfirmed => $"Disco {assessment.Number} · Pré-verificação inconclusiva. {record.ValidityReason} {string.Join(" ", assessment.Reasons)}",
            _ => $"Disco {assessment.Number} · {Describe(assessment.Safety)}. {string.Join(" ", assessment.Reasons)}"
        };
        Changed(nameof(PreflightStatus));
    }

    private async Task ExportAsync()
    {
        if (lastReadAt is null) return;
        var dialog = new SaveFileDialog { FileName = "master-deploy-relatorio.json", Filter = "Relatório JSON|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await WriteReportAsync(dialog.FileName);
            ReportStatus = "Relatório JSON salvo.";
        }
        catch (Exception error) { ReportStatus = error.Message; }
        Changed(nameof(ReportStatus));
    }

    internal async Task WriteReportAsync(string path)
    {
        var iso = IsoImages.Selected;
        var selectedDisk = SelectedDevice?.Disk;
        var windowsVersion = IsoImages.WindowsVersion;
        var mode = Mode;
        var firmware = Firmware;
        var result = observation;
        var capturedAt = lastReadAt;
        var (history, protectedPaths, targetInterface, targetVolumes) = await Task.Run(() =>
        {
            var paths = new[]
            {
                StorageVolumes.Observe("Aplicativo", Environment.ProcessPath),
                StorageVolumes.Observe("Dados da aplicação", Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MasterDeploy")),
                StorageVolumes.Observe("Temporários", Path.GetTempPath()),
                StorageVolumes.Observe("ISO selecionada", iso?.Entry.Path)
            };
            var target = selectedDisk is null ? null : StorageVolumes.ObserveInterface(selectedDisk);
            var volumes = selectedDisk is null ? null : StorageVolumes.ObserveTargetVolumes(selectedDisk, result);
            return (journal.Read(int.MaxValue), paths, target, volumes);
        }, lifetime.Token);
        var report = new
        {
            SchemaVersion = 3,
            ApplicationVersion = typeof(DashboardViewModel).Assembly.GetName().Version?.ToString(),
            ExportedAt = DateTimeOffset.Now,
            CapturedAt = capturedAt,
            Mode = "Somente leitura",
            LastInventoryFailure = lastReadFailure is { } failure ? new { CapturedAt = failure.At, failure.Message } : null,
            LastPreflight = storageSession.LastPreflight is { } record
                ? new
                {
                    record.CapturedAt, record.Assessment.Number, Safety = Describe(record.Assessment.Safety),
                    record.Assessment.Reasons, Validity = record.Validity.ToString(),
                    record.InvalidatedAt, record.ValidityReason
                }
                : null,
            StorageChanges = storageSession.Changes,
            CriticalDisks = result?.CriticalDisks,
            ProtectedPaths = protectedPaths,
            Findings = result is null ? [] : HardwareDiagnostics.Analyze(result),
            InventoryWarnings = result?.Warnings,
            Disks = result?.Disks.Select(disk => new
            {
                disk.Number, disk.Model, disk.Bus, disk.Size, disk.Style, disk.Health, disk.Status,
                disk.IsBoot, disk.IsSystem, disk.IsOffline, disk.IsReadOnly,
                disk.Partitions, Assessment = StoragePreflight.Assess(disk, result)
            }),
            PlugAndPlay = result?.PlugAndPlay,
            SelectedDiskNumber = selectedDisk?.Number,
            TargetInterface = targetInterface,
            TargetVolumes = targetVolumes,
            TargetProtectionIssues = selectedDisk is null ? null
                : TargetProtection.FindIssues(selectedDisk, result, targetInterface, protectedPaths, targetVolumes),
            Configuration = new
            {
                Iso = iso?.Name, WindowsVersion = windowsVersion, Mode = mode, Firmware = firmware,
                InspectionCurrent = iso?.InspectionCurrent, LastInspection = iso?.Entry.LastInspection
            },
            LastSimulationStatus = SimulationStatus,
            SimulationHistory = history,
            ImagePreparation = imagePreparation,
            PhysicalCheck = physicalCheck is null ? null : new
            {
                Source = inspectedSource,
                Layout = physicalLayout,
                Result = physicalCheck,
                MatchesCurrentSelection = IsPhysicalProfile && physicalRevision == storageSession.NotificationRevision &&
                    physicalCheck.Preflight is { Target: var checkedTarget } && selectedDisk is not null &&
                    StoragePolicy.SameInterfaceSnapshot(checkedTarget, selectedDisk) && checkedTarget.Number == selectedDisk.Number &&
                    checkedTarget.Partitions.SequenceEqual(selectedDisk.Partitions) &&
                    string.Equals(inspectedSource?.Path, iso?.Entry.Path, StringComparison.OrdinalIgnoreCase)
            }
        };
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".master-deploy-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                await JsonSerializer.SerializeAsync(output, report, options, lifetime.Token);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal async Task RunAsync()
    {
        if (!Run.CanExecute(null) || SelectedDevice is not { Disk: var target } || IsoImages.Selected is not { } iso)
            return;

        var profile = Images.Single(image => image.WindowsVersion == IsoImages.WindowsVersion);
        var image = profile with { Name = $"{profile.Name} · {iso.Name}" };
        var mode = Mode == Modes[0] ? DeploymentMode.Direct : DeploymentMode.Installer;
        var firmware = Firmware == Firmwares[0] ? Domain.Firmware.Uefi : Domain.Firmware.Legacy;
        var failAt = FailFormatting ? OperationStep.Formatting : (OperationStep?)null;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        running = cancellation;
        Changed(nameof(IsSimulating));
        Changed(nameof(CanConfigure));
        try
        {
            if (!File.Exists(iso.Entry.Path))
                throw new FileNotFoundException("A ISO escolhida está indisponível. Importe o arquivo novamente.");
            SetSimulationStatus("Conferindo o SSD selecionado…");
            await RefreshAsync(target);
            cancellation.Token.ThrowIfCancellationRequested();
            if (storageSession.LastPreflight is not { Validity: PreflightValidity.Current, Assessment.Safety: DiskSafety.ReadOnlyInventory })
                throw new InvalidOperationException("O SSD não pôde ser confirmado. Confira a pré-verificação ou exporte o relatório.");

            var revision = storageSession.NotificationRevision;
            inventory.Disconnect(ExternalDisk.Number);
            engine.CaptureBaseline();
            inventory.Connect(ExternalDisk with { Size = target.Size, Partitions = [] });
            var plan = await engine.PlanAsync(image, mode, firmware, cancellation.Token);
            if (storageSession.NotificationRevision != revision || storageSession.LastPreflight?.Validity != PreflightValidity.Current)
                throw new InvalidOperationException("O inventário mudou. Atualize o SSD antes de repetir a simulação.");

            var callback = new Progress<OperationEvent>(entry =>
            {
                if (ReferenceEquals(running, cancellation))
                    SetSimulationStatus(new HistoryRow(entry).Detail);
            });
            var result = await Task.Run(() =>
                engine.RunAsync(plan, plan.Confirmation, failAt, callback, cancellation.Token));
            SetSimulationStatus($"{new HistoryRow(result).State}. {result.Detail}");
        }
        catch (OperationCanceledException) { SetSimulationStatus("Simulação cancelada."); }
        catch (Exception error) { SetSimulationStatus(error.Message); }
        finally
        {
            running = null;
            Changed(nameof(IsSimulating));
            Changed(nameof(CanConfigure));
            try { ReloadHistory(); }
            catch (Exception error) { SetSimulationStatus($"Falha ao consultar o histórico. {error.Message}"); }
        }
    }

    private bool CanCheckPhysical() => IsPhysicalProfile && CanConfigure && !refreshing && !IsoImages.IsBusy &&
        SelectedDevice is { Safety: DiskSafety.ReadOnlyInventory } && IsoImages.Selected is { Available: true };

    private async Task PrepareImageAsync()
    {
        if (!CanCheckPhysical() || SelectedDevice is not { Disk: var disk } || IsoImages.Selected is not { } iso)
            return;
        var revision = storageSession.NotificationRevision;
        var clone = ValidateVirtualClone;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        checkingPhysical = cancellation;
        imagePreparation = null;
        PreparedSourceDescription = "";
        Changed(nameof(PreparedSourceDescription));
        Changed(nameof(CanConfigure));
        Changed(nameof(IsBusyOperation));
        try
        {
            SetImageStatus("Validando SSD, geometria e ISO…");
            var preflight = await Task.Run(() => PhysicalPreflightReader.ReadAsync(disk, iso.Entry.Path, cancellation.Token), cancellation.Token);
            if (preflight.IdentificationIssues.Count != 0)
                throw new InvalidOperationException(string.Join(" ", preflight.IdentificationIssues));
            var geometry = await Task.Run(() => StorageVolumes.ObserveGeometry(disk), cancellation.Token);
            var firmware = SelectedFirmware;
            geometry.Validate(firmware);
            var source = await Task.Run(() => DeploymentMedia.InspectAsync(iso.Entry.Path, cancellation.Token, firmware: firmware), cancellation.Token);
            if (revision != storageSession.NotificationRevision)
                throw new InvalidOperationException("O inventário mudou. Selecione novamente o SSD para gerar a imagem.");
            PreparedSourceDescription = $"{source.Edition.Name} x64 · índice {source.Edition.Index} · {disk.Capacity}";
            Changed(nameof(PreparedSourceDescription));
            var progress = new Progress<string>(SetImageStatus);
            var stockSha256 = ImagePreparationClient.StockPackageHash(IsStockProfile);
            imagePreparation = await Task.Run(() => ImagePreparationClient.RunAsync(source, geometry, clone, progress, cancellation.Token, firmware, stockSha256), cancellation.Token);
            SetImageStatus(imagePreparation.Error is { } failure
                ? $"{imagePreparation.State}. {failure}"
                : imagePreparation.Adapted
                    ? "Imagem mestre reutilizada. O layout foi adaptado no ambiente virtual. Consulte o relatório."
                : imagePreparation.Reused
                    ? clone ? "Imagem mestre reutilizada. A cópia e as capturas de boot estão no relatório."
                        : "Imagem mestre reutilizada. O caminho e o SHA-256 estão no relatório."
                    : clone ? "Preparação e transferência virtual concluídas. As capturas de boot estão no relatório."
                        : "Imagem preparada e validada. O caminho está no relatório.");
        }
        catch (OperationCanceledException) { SetImageStatus("Preparação cancelada."); }
        catch (Exception error) { SetImageStatus(error.Message); }
        finally
        {
            checkingPhysical = null;
            Changed(nameof(CanConfigure));
            Changed(nameof(IsBusyOperation));
        }
    }

    private void SetImageStatus(string status)
    {
        ImagePreparationStatus = status;
        Changed(nameof(ImagePreparationStatus));
    }

    private async Task RunPhysicalArtifactAsync(bool verify)
    {
        if (!CanCheckPhysical() || SelectedDevice is not { Disk: var disk } || IsoImages.Selected is not { } iso)
            return;
        var receipt = verify ? completedWrite : null;
        var elapsed = Stopwatch.StartNew();
        var operationId = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow;
        double inspectionSeconds = 0, requestStart = 0;
        ArtifactPreparationMetrics? preparationMetrics = null;
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => UpdateElapsed();
        UpdateElapsed();
        clock.Start();
        IsPhysicalTransferRunning = true;
        Changed(nameof(IsPhysicalTransferRunning));
        if (!verify)
            completedWrite = null;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        checkingPhysical = cancellation;
        Changed(nameof(CanConfigure));
        Changed(nameof(IsBusyOperation));
        var revision = storageSession.NotificationRevision;
        var preparationProgress = new Progress<string>(SetPhysicalStatus);
        var physicalProgress = new Progress<PhysicalOperationFrame>(frame => SetPhysicalStatus(frame.Message));
        try
        {
            var firmware = SelectedFirmware;
            var profile = DeploymentProfile;
            var stockSha256 = receipt is { } recorded ? recorded.Challenge.Seal.StockSha256 :
                ImagePreparationClient.StockPackageHash(IsStockProfile);
            SetPhysicalStatus("Identificando a edição da ISO…");
            var source = await Task.Run(() => DeploymentMedia.InspectAsync(iso.Entry.Path, cancellation.Token,
                iso.Entry.LastInspection, firmware), cancellation.Token);
            inspectionSeconds = elapsed.Elapsed.TotalSeconds;
            var artifacts = receipt is null
                ? await Task.Run(async () =>
                {
                    var geometry = StorageVolumes.ObserveGeometry(disk);
                    geometry.Validate(firmware);
                    return await ImagePreparationClient.ResolveArtifactsAsync(source, geometry, preparationProgress, cancellation.Token, firmware, stockSha256);
                }, cancellation.Token)
                : null;
            if (revision != storageSession.NotificationRevision)
                throw new IOException("O Windows registrou uma mudança de disco. Selecione o SSD novamente.");
            preparationMetrics = artifacts?.Metrics;
            var plan = new PhysicalPlan(operationId, disk, source, DateTimeOffset.UtcNow, firmware, stockSha256);
            string rawPath = artifacts?.Raw ?? receipt!.Value.RawPath;
            SetPhysicalStatus(verify ? "Aguardando autorização do Windows para a releitura integral…" :
                "Aguardando a identificação nativa do SSD. A gravação exige uma confirmação separada.");
            requestStart = elapsed.Elapsed.TotalSeconds;
            var result = await PhysicalProtocol.RequestArtifactAsync(new(plan, rawPath, receipt?.Challenge, artifacts?.Map),
                verify ? null : Confirm, cancellation.Token, physicalProgress);
            if (result is { Status: "Gravado", Challenge: { } challenge })
                completedWrite = (rawPath, challenge);
            SetPhysicalStatus(result.Status is "Gravado" or "Verificado"
                ? $"{result.Message} Pode ejetar o SSD pelo Windows." : result.Message);

            Task<bool> Confirm(PhysicalWriteChallenge challenge) =>
                System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (revision != storageSession.NotificationRevision || cancellation.IsCancellationRequested ||
                        challenge.Operation != plan.Id || challenge.Geometry.Bytes != disk.Size ||
                        artifacts is null || challenge.Seal != artifacts.Seal || challenge.SparseManifestSha256 is null)
                        return false;
                    string firmwareLabel = firmware == Domain.Firmware.Uefi ? "UEFI/GPT" : "Legacy/MBR";
                    string strategy = $"{source.Edition.Name} x64 · {firmwareLabel} · {profile}";
                    var description = $"SSD externo: {disk.Model} · {challenge.Geometry.Bytes:N0} bytes\n" +
                        $"Identidade: {challenge.Identity.Source} · final da série ou WWN {challenge.Identity.SerialSuffix}\n" +
                        $"Identificador da sessão: {challenge.Identity.Key[..12]}\n" +
                        $"SHA-256 do RAW: {challenge.Seal.Sha256}\n{strategy}\n\n" +
                        "Todos os dados neste SSD serão apagados. Autoriza esta gravação em bancada isolada?";
                    bool confirmed = System.Windows.MessageBox.Show(description, "Autorizar gravação física",
                        System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes;
                    if (confirmed)
                        SetPhysicalStatus("Verificando o RAW, gravando e relendo o SSD. Mantenha o dispositivo conectado.");
                    return confirmed && revision == storageSession.NotificationRevision;
                }).Task;
        }
        catch (OperationCanceledException)
        {
            SetPhysicalStatus("Operação interrompida. Consulte o diário antes de usar o SSD.");
        }
        catch (Exception error)
        {
            SetPhysicalStatus(error.Message);
        }
        finally
        {
            clock.Stop();
            elapsed.Stop();
            UpdateElapsed();
            SaveTiming();
            IsPhysicalTransferRunning = false;
            checkingPhysical = null;
            Changed(nameof(IsPhysicalTransferRunning));
            Changed(nameof(CanConfigure));
            Changed(nameof(IsBusyOperation));
        }

        void SaveTiming()
        {
            try
            {
                var directory = Directory.CreateDirectory(Path.Combine(HostEnvironment.DataRoot, "PhysicalChecks", "Transfers"));
                using var file = new FileStream(Path.Combine(directory.FullName, $"{operationId:N}.json"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
                JsonSerializer.Serialize(file, new { Operation = operationId, Started = started, Finished = DateTimeOffset.UtcNow,
                    Mode = verify ? "Releitura independente" : "Criar SSD", InspectionSeconds = inspectionSeconds, Preparation = preparationMetrics,
                    ElevatedRequestSeconds = requestStart > 0 ? elapsed.Elapsed.TotalSeconds - requestStart : 0,
                    TotalSeconds = elapsed.Elapsed.TotalSeconds, Result = PhysicalStatus });
                file.Flush(flushToDisk: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetPhysicalStatus($"{PhysicalStatus} Não foi possível salvar as métricas: {error.Message}");
            }
        }

        void UpdateElapsed()
        {
            PhysicalElapsed = $"Tempo decorrido · {elapsed.Elapsed:hh\\:mm\\:ss}";
            Changed(nameof(PhysicalElapsed));
        }
    }

    private async Task CheckPhysicalAsync(bool administrator)
    {
        if (!CanCheckPhysical() || SelectedDevice is not { Disk: var disk } || IsoImages.Selected is not { } iso)
            return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        checkingPhysical = cancellation;
        Changed(nameof(CanConfigure));
        Changed(nameof(IsBusyOperation));
        var id = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow;
        physicalRevision = storageSession.NotificationRevision;
        var revision = storageSession.NotificationRevision;
        inspectedSource = null;
        physicalCheck = null;
        physicalLayout = null;
        try
        {
            SetPhysicalStatus("Lendo a edição e calculando o SHA-256 da ISO…");
            var firmware = SelectedFirmware;
            var source = await Task.Run(() => DeploymentMedia.InspectAsync(iso.Entry.Path, cancellation.Token, firmware: firmware), cancellation.Token);
            inspectedSource = source;
            physicalLayout = PhysicalPlan.PreviewLayout(disk.Size, firmware);
            var edition = $"{source.Edition.Name}, x64, índice {source.Edition.Index}";
            SetPhysicalStatus($"{edition}. Conferindo a identidade e os volumes do SSD…");
            var check = await Task.Run(() => PhysicalPreflightReader.ReadAsync(disk, source.Path, cancellation.Token), cancellation.Token);
            if (storageSession.NotificationRevision != revision)
                throw new InvalidOperationException("O Windows informou mudança nas interfaces de disco. Repita a pré-verificação.");

            physicalCheck = new(check, check.IdentificationIssues.Count == 0 ? "GravacaoBloqueada" : "IdentificacaoInconclusiva",
                check.IdentificationIssues.Count == 0 ? PhysicalPreflight.WriteBlock : string.Join(" ", check.IdentificationIssues));
            if (administrator && check.IdentificationIssues.Count == 0)
            {
                SetPhysicalStatus($"{edition}. Aguardando a revalidação administrativa em leitura…");
                var elevatedCheck = await PhysicalProtocol.RequestAsync(new(id, disk, source, DateTimeOffset.UtcNow, firmware), cancellation.Token);
                physicalCheck = elevatedCheck with { Preflight = elevatedCheck.Preflight ?? check };
                if (storageSession.NotificationRevision != revision)
                    throw new InvalidOperationException("O inventário mudou durante a revalidação administrativa.");
            }
            SetPhysicalStatus($"{edition}. {physicalCheck.Issue}");
        }
        catch (OperationCanceledException)
        {
            physicalCheck = new(null, cancellation.IsCancellationRequested ? "Cancelada" : "TempoLimite",
                cancellation.IsCancellationRequested ? "Pré-verificação cancelada." : "A revalidação administrativa excedeu o tempo limite.");
            SetPhysicalStatus(physicalCheck.Issue!);
        }
        catch (Exception error)
        {
            var evidence = physicalCheck?.Preflight is { CapturedAt: var captured } prior && captured >= started ? prior : null;
            physicalCheck = new(evidence, "FalhaAntesDaGravacao", error.Message);
            SetPhysicalStatus(error.Message);
        }
        finally
        {
            try
            {
                await SavePhysicalCheckAsync(id, started);
            }
            catch (Exception error)
            {
                SetPhysicalStatus($"{PhysicalStatus} O histórico da pré-verificação não foi salvo. {error.Message}");
            }
            checkingPhysical = null;
            Changed(nameof(CanConfigure));
            Changed(nameof(IsBusyOperation));
        }
    }

    private async Task SavePhysicalCheckAsync(Guid id, DateTimeOffset started)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MasterDeploy", "PhysicalChecks");
        Directory.CreateDirectory(directory);
        await using var log = new FileStream(Path.Combine(directory, $"{id:N}.json"), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(log, new
        {
            Id = id,
            Tipo = "PreVerificacaoFisicaEmLeitura",
            Versao = typeof(DashboardViewModel).Assembly.GetName().Version?.ToString(),
            Compilacao = typeof(DashboardViewModel).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion,
            Inicio = started,
            Fim = DateTimeOffset.UtcNow,
            Origem = inspectedSource,
            Layout = physicalLayout,
            Resultado = physicalCheck
        }, new JsonSerializerOptions { WriteIndented = true });
        log.Flush(flushToDisk: true);
    }

    private void SetPhysicalStatus(string message)
    {
        PhysicalStatus = message;
        Changed(nameof(PhysicalStatus));
    }

    public void Stop() => lifetime.Cancel();


    private void ReloadHistory()
    {
        History = journal.Read(200).Select(entry => new HistoryRow(entry)).ToArray();
        Changed(nameof(History));
    }

    private void SetSimulationStatus(string message)
    {
        SimulationStatus = message;
        Changed(nameof(SimulationStatus));
    }

    private void Changed([CallerMemberName] string? property = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        if (property is nameof(Firmware) or nameof(Mode) or nameof(DeploymentProfile))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPhysicalProfile)));
        CommandManager.InvalidateRequerySuggested();
    }

    private static string YesNo(bool? value) => value switch { true => "sim", false => "não", null => "indisponível" };

    internal static string Describe(DiskSafety state) => state switch
    {
        DiskSafety.Protected => "Protegido",
        DiskSafety.Offline => "Offline",
        DiskSafety.ReadOnly => "Escrita bloqueada",
        DiskSafety.Incompatible => "Incompatível",
        DiskSafety.Unstable => "Diagnóstico necessário",
        DiskSafety.Unidentified => "Identificação insuficiente",
        _ => "SSD reconhecido em modo de leitura"
    };
}

public sealed record DeviceRow(DiskSnapshot Disk, DiskSafety Safety, IReadOnlyList<string> Reasons)
{
    public string Classification => DashboardViewModel.Describe(Safety);
    public string Label => $"Disco {Disk.Number} · {Disk.Model} · {Disk.Capacity} · {Disk.Bus}{(Disk.Transport is { } transport ? $"/{transport}" : "")} · {Classification}";
}

public sealed record HistoryRow(OperationEvent Event)
{
    public string LocalTime => Event.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string State => Event.State switch
    {
        OperationState.Running => "Em andamento",
        OperationState.Completed => "Concluída",
        OperationState.Failed => "Falhou",
        OperationState.RequiresRecovery => "Requer recuperação",
        OperationState.Cancelled => "Cancelada",
        OperationState.Interrupted => "Interrompida",
        _ => Event.State.ToString()
    };
    public string Detail => Event.Step is { } step ? $"{StepName(step)} · {Event.Detail}" : Event.Detail;

    private static string StepName(OperationStep step) => step switch
    {
        OperationStep.Preparing => "Preparação",
        OperationStep.Partitioning => "Particionamento",
        OperationStep.Formatting => "Formatação",
        OperationStep.ApplyingImage => "Aplicação da imagem",
        OperationStep.CopyingSetup => "Cópia do instalador",
        OperationStep.ConfiguringBoot => "Configuração de inicialização",
        OperationStep.ConfiguringRecovery => "Configuração de recuperação",
        OperationStep.Verifying => "Verificação",
        _ => step.ToString()
    };
}

internal sealed class ActionCommand(Func<Task> execute, Func<bool> enabled) : ICommand
{
    public ActionCommand(Action execute, Func<bool> enabled) : this(() =>
    {
        execute();
        return Task.CompletedTask;
    }, enabled) { }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => enabled();

    public async void Execute(object? parameter)
    {
        if (CanExecute(parameter))
            await execute();
    }
}
