using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

public enum PreflightValidity { Current, Stale, Unconfirmed }

public sealed record PreflightRecord(DateTimeOffset CapturedAt, TargetAssessment Assessment,
    PreflightValidity Validity, DateTimeOffset? InvalidatedAt = null, string? ValidityReason = null);

public sealed record StorageChange(DateTimeOffset ObservedAt, string Source, string Event,
    int? DiskNumber = null, string? Model = null);

public sealed class StorageSession
{
    private const int EventLimit = 40;
    private readonly Queue<StorageChange> changes = new();
    private StorageObservation? previous;
    private DiskSnapshot? verifiedDisk;

    public long NotificationRevision { get; private set; }
    public PreflightRecord? LastPreflight { get; private set; }
    public StorageChange[] Changes => changes.ToArray();

    public void Observe(StorageObservation data, DateTimeOffset at)
    {
        if (previous is not null)
        {
            RecordChanges(previous.Disks, data.Disks, at, "AusenteNaLeitura");
            RecordChanges(data.Disks, previous.Disks, at, "DetectadoNaLeitura");
        }
        previous = data;

        if (LastPreflight is not { Validity: PreflightValidity.Current } current || verifiedDisk is null)
            return;

        var disk = StoragePreflight.FindTarget(verifiedDisk, data);
        if (disk is null)
        {
            Invalidate(at, "O alvo está ausente, mudou de número ou foi substituído.");
            return;
        }

        var assessment = StoragePreflight.Assess(disk, data);
        if (assessment.Safety != current.Assessment.Safety ||
            !assessment.Reasons.SequenceEqual(current.Assessment.Reasons) ||
            !string.Equals(disk.Style, verifiedDisk.Style, StringComparison.OrdinalIgnoreCase) ||
            !disk.Partitions.OrderBy(partition => partition.Number)
                .SequenceEqual(verifiedDisk.Partitions.OrderBy(partition => partition.Number)))
        {
            Invalidate(at, "As partições ou as evidências de segurança mudaram.");
        }
    }

    public void Preflight(DiskSnapshot selected, StorageObservation data, DateTimeOffset at, long startingRevision)
    {
        var assessment = StoragePreflight.Recheck(selected, data);
        verifiedDisk = StoragePreflight.FindTarget(selected, data);
        string? reason = startingRevision != NotificationRevision
            ? "O Windows sinalizou mudança de disco durante a leitura."
            : verifiedDisk is null || assessment.Safety == DiskSafety.Unidentified
                ? "A leitura não confirmou a identidade ou as evidências do alvo." : null;

        LastPreflight = new(at, assessment, reason is null ? PreflightValidity.Current : PreflightValidity.Unconfirmed,
            ValidityReason: reason);
    }

    public void ObserveFailure(DateTimeOffset at, DiskSnapshot? target, string message)
    {
        previous = null;
        Invalidate(at, "O inventário atual falhou e o alvo não pôde ser reconfirmado.");
        if (target is not null)
        {
            verifiedDisk = null;
            LastPreflight = new(at, new TargetAssessment(target.Number, DiskSafety.Unidentified, [message]),
                PreflightValidity.Unconfirmed, ValidityReason: "A consulta ao Windows falhou.");
        }
        Add(new(at, "Inventario", "FalhaDeLeitura"));
    }

    public void ObserveNotification(DateTimeOffset at, bool arrival)
    {
        NotificationRevision++;
        Add(new(at, "Windows", arrival ? "InterfaceDeDiscoChegou" : "InterfaceDeDiscoRemovida"));
        Invalidate(at, "O Windows sinalizou uma mudança nas interfaces de disco. Execute nova pré-verificação.");
    }

    public void ObserveNotificationFailure(DateTimeOffset at) =>
        Add(new(at, "Windows", "NotificacoesDeDiscoIndisponiveis"));

    private void RecordChanges(DiskSnapshot[] candidates, DiskSnapshot[] others, DateTimeOffset at, string kind)
    {
        foreach (var disk in candidates)
        {
            if (!string.Equals(disk.Bus?.Trim(), "USB", StringComparison.OrdinalIgnoreCase) ||
                candidates.Count(item => StoragePolicy.SameInterfaceSnapshot(disk, item)) != 1 ||
                others.Any(item => item.Number == disk.Number && StoragePolicy.SameInterfaceSnapshot(disk, item)))
                continue;

            Add(new(at, "Inventario", kind, disk.Number, disk.Model));
        }
    }

    private void Invalidate(DateTimeOffset at, string reason)
    {
        if (LastPreflight is not { Validity: PreflightValidity.Current } latest)
            return;

        LastPreflight = latest with { Validity = PreflightValidity.Stale, InvalidatedAt = at, ValidityReason = reason };
    }

    private void Add(StorageChange change)
    {
        if (changes.Count == EventLimit)
            changes.Dequeue();
        changes.Enqueue(change);
    }
}
