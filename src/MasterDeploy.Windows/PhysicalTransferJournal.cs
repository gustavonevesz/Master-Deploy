using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

// Created by the privileged session after the operator authorizes a qualified, held device.
internal sealed class PhysicalWritePermit : IDisposable
{
    private readonly PhysicalPlan approved;
    private readonly PartitionSnapshot[] partitions;
    private readonly DiskGeometry geometry;
    private readonly SectorImageSeal seal;
    private readonly Action verifyHeldIdentity;
    private readonly IDisposable? heldHandle;
    private int consumed, invalidated;

    internal PhysicalWritePermit(PhysicalPlan plan, DiskGeometry geometry, SectorImageSeal seal, Action verifyHeldIdentity, IDisposable? heldHandle = null)
    {
        approved = plan;
        partitions = plan.Target.Partitions.ToArray();
        this.geometry = geometry;
        this.seal = seal;
        this.verifyHeldIdentity = verifyHeldIdentity;
        this.heldHandle = heldHandle;
    }

    internal void Consume(PhysicalPlan plan, DiskGeometry observed, SectorImageSeal image, DateTimeOffset now)
    {
        if (Interlocked.Exchange(ref consumed, 1) != 0)
            throw new InvalidOperationException("A autorização de gravação já foi consumida.");
        plan.Validate(approved.Id, now);
        if (plan.RequestedAt != approved.RequestedAt || plan.Source != approved.Source ||
            plan.Target.Number != approved.Target.Number || !StoragePolicy.SameDisk(plan.Target, approved.Target) ||
            !partitions.SequenceEqual(plan.Target.Partitions) || geometry != observed || seal != image ||
            observed.Bytes != plan.Target.Size)
            throw new InvalidDataException("O destino ou a imagem diverge da autorização.");
        if (plan.Target.IsBoot != false || plan.Target.IsSystem != false || plan.Target.IsClustered != false ||
            plan.Target.IsOffline != false || plan.Target.IsReadOnly != false ||
            !string.Equals(plan.Target.Bus, "USB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A autorização não pode abranger um disco crítico ou inconclusivo.");
        image.Validate(plan.Source, observed, seal.ImageSha256);
        DemandLiveIdentity();
    }

    internal void DemandLiveIdentity()
    {
        if (Volatile.Read(ref invalidated) != 0)
            throw new IOException("A sessão perdeu o SSD original e não pode ser retomada.");
        try { verifyHeldIdentity(); }
        catch
        {
            Interlocked.Exchange(ref invalidated, 1);
            throw;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref invalidated, 1);
        heldHandle?.Dispose();
    }
}

internal sealed record PhysicalTransferEntry(Guid Operation, DateTimeOffset At, string Stage,
    long AcknowledgedBytes, long PossibleWriteEnd, long VerifiedBytes, bool Flushed, string? Detail);

internal sealed class PhysicalTransferJournal(string path, Guid operation) : IDisposable
{
    private readonly FileStream file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);

    internal void Record(string stage, long acknowledged = 0, long possibleEnd = 0, long verified = 0,
        bool flushed = false, string? detail = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new PhysicalTransferEntry(operation, DateTimeOffset.UtcNow, stage, acknowledged, possibleEnd, verified, flushed, detail));
        file.Write(json);
        file.WriteByte((byte)'\n');
        file.Flush(flushToDisk: true);
    }

    public void Dispose() => file.Dispose();
}

internal sealed class JournaledSectorTransfer(ISectorDestination disk, PhysicalTransferJournal journal,
    PhysicalWritePermit permit, long capacity) : ISectorDestination
{
    private const long JournalWindow = 64L << 20;
    private long windowEnd, attemptedEnd, accepted, verified;
    private bool flushed;

    internal void ConfirmRead(long bytes) => verified = bytes;

    internal void Record(string stage, string? detail = null) =>
        journal.Record(stage, accepted, attemptedEnd, verified, flushed, detail);

    public void Revalidate()
    {
        permit.DemandLiveIdentity();
        disk.Revalidate();
    }

    public void Write(long offset, ReadOnlySpan<byte> bytes)
    {
        var end = checked(offset + bytes.Length);
        if (end > windowEnd)
        {
            windowEnd = Math.Min(capacity, checked(offset + Math.Max(JournalWindow, bytes.Length)));
            journal.Record("Janela de gravação reservada", accepted, windowEnd);
        }
        // The durable window bounds possible writes after a crash. The in-process failure can report the exact attempted end.
        attemptedEnd = end;
        disk.Write(offset, bytes);
        accepted = end;
    }

    public int Read(long offset, Span<byte> buffer) => disk.Read(offset, buffer);

    public void Flush()
    {
        Record("Iniciando flush");
        disk.Flush();
        flushed = true;
        Record("Flush concluído");
    }
}
