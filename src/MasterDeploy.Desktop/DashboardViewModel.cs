using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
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
    private readonly WindowsStorage windowsStorage;
    private readonly StorageSession storageSession = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? running;
    private StorageObservation? observation;
    private DateTimeOffset? lastReadAt;
    private (DateTimeOffset At, string Message)? lastReadFailure;
    private DeploymentPlan? plan;
    private bool planning;
    private bool refreshing;

    internal static DiskSnapshot InternalDisk { get; } = new(0, "Sistema virtual", 512 * GiB, "NVMe",
        "synthetic-system-id", "MD-SYSTEM", "synthetic/system", true, true, false, false, false, "Healthy", "Online", "GPT", []);

    private static readonly DiskSnapshot ExternalDisk = new(3, "SSD USB virtual", 128 * GiB, "USB",
        "synthetic-target-id", "MD-USB-128", "synthetic/usb", false, false, false, false, false, "Healthy", "Online", "GPT",
        [new PartitionSnapshot(1, 1 << 20, 100 * GiB, "Dados", "T")]);

    public DashboardViewModel(SimulatedInventory inventory, SimulationEngine engine, IOperationJournal journal, WindowsStorage windowsStorage, IsoLibrary isoLibrary)
    {
        this.inventory = inventory;
        this.engine = engine;
        this.journal = journal;
        this.windowsStorage = windowsStorage;
        Refresh = new ActionCommand(RefreshAsync, () => !refreshing);
        Preflight = new ActionCommand(() => RefreshAsync(SelectedDevice?.Disk), () => !refreshing && SelectedDevice is not null);
        ExportDiagnostics = new ActionCommand(ExportAsync, () => lastReadAt is not null);
        IsoImages = new IsoLibraryViewModel(isoLibrary, lifetime.Token);
        Connect = new ActionCommand(() => ChangeConnection(true), () => !Connected);
        Disconnect = new ActionCommand(() => ChangeConnection(false), () => Connected);
        Capture = new ActionCommand(CaptureInventory, () => !Connected && !IsSimulating && !planning);
        GeneratePlan = new ActionCommand(PlanAsync, () => Connected && !IsSimulating && !planning);
        Run = new ActionCommand(RunAsync, () => plan?.MatchesConfirmation(Confirmation) == true && !IsSimulating);
        Cancel = new ActionCommand(() => running?.Cancel(), () => IsSimulating);
        ReloadHistory();
    }

    public SimulationImage[] Images { get; } =
    [
        new("Windows 11 Pro x64 (simulado)", 11, "Pro", "x64", 25 * GiB, 6 * GiB, 5 * GiB, 2),
        new("Windows 10 Pro x64 (simulado)", 10, "Pro", "x64", 20 * GiB, 4 * GiB, 3 * GiB, 2)
    ];
    public string[] Modes { get; } = ["Instalação direta", "Mídia instaladora"];
    public string[] Firmwares { get; } = ["UEFI", "Legacy"];

    public string Mode { get => field; set { field = value; InvalidatePlan(); } } = "Instalação direta";
    public string Firmware { get => field; set { field = value; InvalidatePlan(); } } = "UEFI";
    public SimulationImage? Image { get => field ?? Images[0]; set { field = value; InvalidatePlan(); } }
    public bool FailFormatting { get; set; }

    public string InventoryStatus { get; private set; } = "Aguardando consulta apenas de leitura.";
    public string Diagnostics { get; private set; } = "";
    public string PreflightStatus { get; private set; } = "Selecione o SSD e clique em Pré-verificar disco.";
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public DeviceRow? SelectedDevice { get => field; set { field = value; Changed(nameof(SelectedDetails)); } }
    public string SelectedDetails => SelectedDevice is { Disk: var disk }
        ? $"Disco {disk.Number}  ·  Fabricante: {disk.Manufacturer ?? "indisponível"}  ·  Série: {disk.Serial ?? "indisponível"}  ·  " +
          $"Estado: {disk.Status ?? "indisponível"}  ·  Saúde: {disk.Health ?? "indisponível"}  ·  Escrita bloqueada: {YesNo(disk.IsReadOnly)}"
        : "Selecione um disco para ver detalhes e partições.";
    public string SimDevices => Connected ? "Disco 0 protegido · Disco 3 SSD USB conectado" : "Disco 0 protegido · SSD USB desconectado";
    public string PlanDetails { get; private set; } = "";
    public string Confirmation { get => field; set { field = value; Changed(nameof(ConfirmationHint)); } } = "";
    public string PlanCode => plan?.Confirmation ?? "";
    public string ConfirmationHint => plan is null
        ? "Clique em Gerar plano para obter o código desta execução."
        : plan.MatchesConfirmation(Confirmation)
            ? "Código aceito. Você já pode executar a simulação."
            : string.IsNullOrWhiteSpace(Confirmation)
                ? "Copie o código do plano atual e cole no campo de confirmação."
                : "O código digitado difere do código exibido acima.";
    public string SimulationStatus { get; private set; } = "Capture o inventário para iniciar.";
    public IReadOnlyList<HistoryRow> History { get; private set; } = [];
    public bool IsSimulating => running is not null;
    internal bool IsRefreshing => refreshing;
    private bool Connected => inventory.Read().Disks.Any(disk => disk.Number == ExternalDisk.Number);

    public ICommand Refresh { get; }
    public ICommand Preflight { get; }
    public ICommand ExportDiagnostics { get; }
    public IsoLibraryViewModel IsoImages { get; }
    public ICommand Connect { get; }
    public ICommand Disconnect { get; }
    public ICommand Capture { get; }
    public ICommand GeneratePlan { get; }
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
            var result = await windowsStorage.ReadAsync(lifetime.Token);
            lastReadAt = DateTimeOffset.Now;
            var selected = SelectedDevice?.Disk;
            Devices = result.Disks.Select(disk =>
                new DeviceRow(disk, Describe(StoragePreflight.Assess(disk, result).Safety))).ToArray();
            Changed(nameof(Devices));
            SelectedDevice = Devices.FirstOrDefault(row => selected is not null && StoragePolicy.SameDisk(row.Disk, selected));
            Changed(nameof(SelectedDevice));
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
            Diagnostics = "";
            InventoryStatus = error.Message;
            Changed(nameof(Devices));
            Changed(nameof(SelectedDevice));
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
        var dialog = new SaveFileDialog { FileName = "master-deploy-diagnostico.json", Filter = "Relatório JSON|*.json" };
        if (dialog.ShowDialog() != true) return;
        var result = observation;
        var report = new
        {
            SchemaVersion = 2,
            ApplicationVersion = typeof(DashboardViewModel).Assembly.GetName().Version?.ToString(),
            ExportedAt = DateTimeOffset.Now,
            CapturedAt = lastReadAt,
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
            Findings = result is null ? [] : HardwareDiagnostics.Analyze(result),
            Disks = result?.Disks.Select(disk => new
            {
                disk.Number, disk.Model, disk.Bus, disk.Size, disk.Style, disk.Health, disk.Status,
                disk.IsBoot, disk.IsSystem, disk.IsOffline, disk.IsReadOnly,
                Assessment = StoragePreflight.Assess(disk, result)
            }),
            PlugAndPlay = result?.PlugAndPlay
        };
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), lifetime.Token);
            InventoryStatus = "Relatório de diagnóstico exportado.";
        }
        catch (Exception error) { InventoryStatus = error.Message; }
        Changed(nameof(InventoryStatus));
    }

    private void ChangeConnection(bool connect)
    {
        if (connect) inventory.Connect(ExternalDisk);
        else inventory.Disconnect(ExternalDisk.Number);
        InvalidatePlan();
        Changed(nameof(SimDevices));
    }

    private void CaptureInventory()
    {
        InvalidatePlan();
        engine.CaptureBaseline();
        SetSimulationStatus("Inventário capturado. Conecte o SSD virtual.");
    }

    private async Task PlanAsync()
    {
        InvalidatePlan();
        planning = true;
        try
        {
            var image = Image ?? Images[0];
            var mode = Mode;
            var firmware = Firmware;
            var generated = await engine.PlanAsync(image, mode == Modes[0] ? DeploymentMode.Direct : DeploymentMode.Installer,
                firmware == Firmwares[0] ? Domain.Firmware.Uefi : Domain.Firmware.Legacy, lifetime.Token);
            if (mode != Mode || firmware != Firmware || image != (Image ?? Images[0]) || generated.InventoryRevision != inventory.Read().Revision)
                throw new InvalidOperationException("O inventário ou as opções do plano mudaram. Gere um novo plano.");
            plan = generated;
            var disk = plan.Disk;
            PlanDetails = $"{disk.Model} · disco {disk.Number} · {disk.Bus} · {disk.Capacity} · série {disk.Serial}\n" +
                $"{image.Name} · {Mode} · {Firmware}/{(plan.Firmware == Domain.Firmware.Uefi ? "GPT" : "MBR")}\n" +
                $"Partições existentes: {string.Join(", ", disk.Partitions.Select(part => $"{part.Number} ({part.Type})"))}\n" +
                string.Join("\n", plan.Partitions.Select(part => $"{part.Role} · {part.FileSystem} · {part.Size / (double)GiB:N2} GiB")) +
                (plan.SplitWim ? "\nO plano prevê a divisão do install.wim." : "") +
                $"\nO equivalente real deste plano apagaria todas as partições do destino.";
            Changed(nameof(PlanDetails));
            Changed(nameof(PlanCode));
            Changed(nameof(ConfirmationHint));
            SetSimulationStatus("Confirme o plano para iniciar a simulação.");
        }
        catch (Exception error) { SetSimulationStatus(error.Message); }
        finally
        {
            planning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task RunAsync()
    {
        if (plan is not { } current) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        running = cancellation;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var callback = new Progress<OperationEvent>(entry =>
            {
                if (ReferenceEquals(running, cancellation))
                    SetSimulationStatus(new HistoryRow(entry).Detail);
            });
            var confirmation = Confirmation;
            var failAt = FailFormatting ? OperationStep.Formatting : (OperationStep?)null;
            var result = await Task.Run(() => engine.RunAsync(current, confirmation, failAt, callback, cancellation.Token));
            SetSimulationStatus($"{new HistoryRow(result).State}. {result.Detail} Para repetir, clique em Gerar plano e use o novo código.");
        }
        catch (Exception error) { SetSimulationStatus(error.Message); }
        finally
        {
            running = null;
            InvalidatePlan();
            try { ReloadHistory(); }
            catch (Exception error) { SetSimulationStatus($"Falha ao consultar o histórico. {error.Message}"); }
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void Stop() => lifetime.Cancel();

    private void InvalidatePlan()
    {
        plan = null;
        PlanDetails = "";
        Confirmation = "";
        Changed(nameof(PlanDetails));
        Changed(nameof(Confirmation));
        Changed(nameof(PlanCode));
    }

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
        CommandManager.InvalidateRequerySuggested();
    }

    private static string YesNo(bool? value) => value switch { true => "sim", false => "não", null => "indisponível" };

    private static string Describe(DiskSafety state) => state switch
    {
        DiskSafety.Protected => "Protegido",
        DiskSafety.Offline => "Offline",
        DiskSafety.ReadOnly => "Escrita bloqueada",
        DiskSafety.Incompatible => "Incompatível",
        DiskSafety.Unstable => "Diagnóstico necessário",
        DiskSafety.Unidentified => "Identificação insuficiente",
        _ => "Inventário somente leitura"
    };
}

public sealed record DeviceRow(DiskSnapshot Disk, string Classification);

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
