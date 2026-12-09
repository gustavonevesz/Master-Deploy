using MasterDeploy.Domain;

namespace MasterDeploy.Application;

public interface IOperationJournal
{
    void Append(OperationEvent entry);
    IReadOnlyList<OperationEvent> Read(int limit);
    int MarkInterrupted();
}

public sealed class SimulatedInventory
{
    private readonly object gate = new();
    private readonly Dictionary<int, DiskSnapshot> disks = new();
    private long revision;

    public SimulatedInventory(IEnumerable<DiskSnapshot> initialDisks)
    {
        foreach (var disk in initialDisks)
            disks.Add(disk.Number, Freeze(disk));
    }

    public void Connect(DiskSnapshot disk)
    {
        lock (gate)
        {
            disks[disk.Number] = Freeze(disk);
            revision++;
        }
    }

    public void Disconnect(int number)
    {
        lock (gate)
        {
            if (disks.Remove(number))
                revision++;
        }
    }

    public InventorySnapshot Read()
    {
        lock (gate)
            return new InventorySnapshot(revision, Array.AsReadOnly(disks.Values.OrderBy(disk => disk.Number).ToArray()));
    }

    internal T WithValidatedTarget<T>(DeploymentPlan plan, Func<T> action)
    {
        lock (gate)
        {
            var snapshot = Read();
            if (snapshot.Revision != plan.InventoryRevision ||
                !disks.TryGetValue(plan.Disk.Number, out var disk) ||
                !StoragePolicy.SameDisk(plan.Disk, disk) ||
                !disk.Partitions.SequenceEqual(plan.Disk.Partitions) ||
                StoragePolicy.Classify(disk, snapshot, simulation: true) != DiskSafety.AvailableInSimulation)
                throw new InvalidOperationException("O inventário mudou ou a identidade do destino deixou de ser verificável.");
            return action();
        }
    }

    private static DiskSnapshot Freeze(DiskSnapshot disk) =>
        disk with { Partitions = Array.AsReadOnly(disk.Partitions.ToArray()) };
}

public sealed class AssistedIdentification(InventorySnapshot baseline)
{
    public DiskSnapshot Resolve(InventorySnapshot first, InventorySnapshot second)
    {
        if (first.Revision != second.Revision)
            throw new InvalidOperationException("A conexão não permaneceu estável. Repita a identificação.");

        var disk = FindSingle(second);
        var earlier = FindSingle(first);
        if (earlier.Number != disk.Number || !StoragePolicy.SameDisk(earlier, disk) ||
            !earlier.Partitions.SequenceEqual(disk.Partitions) ||
            StoragePolicy.Classify(earlier, first, simulation: true) != DiskSafety.AvailableInSimulation)
            throw new InvalidOperationException("A identidade do dispositivo mudou durante a verificação.");
        return disk;
    }

    private DiskSnapshot FindSingle(InventorySnapshot snapshot)
    {
        var candidates = snapshot.Disks.Where(disk => !baseline.Disks.Any(existing =>
            existing.Number == disk.Number || StoragePolicy.SharesIdentifier(existing, disk))).ToArray();
        if (candidates.Length != 1 || baseline.Disks.Any(original => !snapshot.Disks.Any(observed =>
            original.Number == observed.Number && StoragePolicy.SameDisk(original, observed))))
            throw new InvalidOperationException("O inventário precisa manter os discos da sessão e acrescentar um único destino. Consulte o diagnóstico.");

        var disk = candidates[0];
        if (StoragePolicy.Classify(disk, snapshot, simulation: true) != DiskSafety.AvailableInSimulation)
            throw new InvalidOperationException("O novo dispositivo não está elegível para simulação.");
        return disk;
    }
}

public sealed class SimulationEngine(SimulatedInventory inventory, IOperationJournal journal)
{
    private readonly SemaphoreSlim operation = new(1, 1);
    private DeploymentPlan? issuedPlan;
    private AssistedIdentification? identification;

    public void CaptureBaseline()
    {
        if (!operation.Wait(0))
            throw new InvalidOperationException("Já existe uma simulação em execução.");
        try
        {
            issuedPlan = null;
            identification = new AssistedIdentification(inventory.Read());
        }
        finally
        {
            operation.Release();
        }
    }

    public async Task<DeploymentPlan> PlanAsync(SimulationImage image, DeploymentMode mode, Firmware firmware,
        CancellationToken cancellationToken)
    {
        if (!await operation.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("Já existe uma simulação em execução.");
        try
        {
            issuedPlan = null;
            var session = identification ?? throw new InvalidOperationException("Capture o inventário antes de gerar o plano.");
            var first = inventory.Read();
            await Task.Delay(300, cancellationToken);
            var second = inventory.Read();
            var disk = session.Resolve(first, second);
            issuedPlan = PartitionPlanner.ForSimulation(disk, second.Revision, image, mode, firmware);
            return issuedPlan;
        }
        finally
        {
            operation.Release();
        }
    }

    public async Task<OperationEvent> RunAsync(DeploymentPlan plan, string confirmation, OperationStep? failAt,
        IProgress<OperationEvent>? progress, CancellationToken cancellationToken)
    {
        if (!await operation.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("Já existe uma simulação em execução.");

        var started = false;
        var modified = false;
        OperationStep? current = null;
        OperationEvent Publish(OperationState state, string detail)
        {
            var entry = new OperationEvent(plan.Id, DateTimeOffset.UtcNow, state, current, detail);
            journal.Append(entry);
            return entry;
        }

        try
        {
            if (!ReferenceEquals(issuedPlan, plan))
                throw new InvalidOperationException("O código expirou. Clique em Gerar plano para obter um novo.");
            if (!plan.MatchesConfirmation(confirmation))
                throw new InvalidOperationException("A confirmação precisa corresponder ao plano atual.");
            issuedPlan = null;

            var authorization = inventory.WithValidatedTarget(plan, () => Publish(OperationState.Running,
                $"Simulação autorizada para {plan.Disk.Model}. {plan.Mode}/{plan.Firmware}, {plan.Image.Name}."));
            started = true;
            progress?.Report(authorization);

            // The effects below exist only in this simulation and never touch the OS.
            var target = new VirtualDeployment(plan);
            foreach (var step in plan.Steps)
            {
                await Task.Delay(160, cancellationToken);
                current = step;
                var entry = inventory.WithValidatedTarget(plan, () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stepEntry = Publish(OperationState.Running, "Início da etapa simulada.");
                    modified |= step == OperationStep.Partitioning;
                    if (step == failAt)
                        throw new InvalidOperationException("Falha injetada na etapa simulada.");
                    target.Execute(step);
                    return stepEntry;
                });
                progress?.Report(entry);
            }

            return inventory.WithValidatedTarget(plan, () =>
                Publish(OperationState.Completed, "Sequência simulada verificada."));
        }
        catch (OperationCanceledException) when (started)
        {
            return Publish(modified ? OperationState.RequiresRecovery : OperationState.Cancelled,
                "Simulação cancelada entre etapas.");
        }
        catch (InvalidOperationException error) when (started)
        {
            return Publish(modified ? OperationState.RequiresRecovery : OperationState.Failed, error.Message);
        }
        finally
        {
            operation.Release();
        }
    }
}
