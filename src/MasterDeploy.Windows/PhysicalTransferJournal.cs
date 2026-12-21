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
    private readonly string? sparseManifestSha256;
    private readonly Action verifyHeldIdentity;
    private readonly IDisposable? heldHandle;
    private int consumed, invalidated;

    internal PhysicalWritePermit(PhysicalPlan plan, DiskGeometry geometry, SectorImageSeal seal, Action verifyHeldIdentity,
        IDisposable? heldHandle = null, string? sparseManifestSha256 = null)
    {
        approved = plan;
        partitions = plan.Target.Partitions.ToArray();
        this.geometry = geometry;
        this.seal = seal;
        this.sparseManifestSha256 = sparseManifestSha256;
        this.verifyHeldIdentity = verifyHeldIdentity;
        this.heldHandle = heldHandle;
    }

    internal void Consume(PhysicalPlan plan, DiskGeometry observed, SectorImageSeal image, DateTimeOffset now, string? observedManifestSha256 = null)
    {
        if (Interlocked.Exchange(ref consumed, 1) != 0)
            throw new InvalidOperationException("A autorização de gravação já foi consumida.");
        plan.Validate(approved.Id, now);
        if (plan.RequestedAt != approved.RequestedAt || plan.Source != approved.Source || plan.BootFirmware != approved.BootFirmware ||
            plan.Target.Number != approved.Target.Number || !StoragePolicy.SameInterfaceSnapshot(plan.Target, approved.Target) ||
            !partitions.SequenceEqual(plan.Target.Partitions) || geometry != observed || seal != image ||
            observed.Bytes != plan.Target.Size || sparseManifestSha256 != observedManifestSha256)
            throw new InvalidDataException("O destino ou a imagem diverge da autorização.");
        if (plan.Target.IsBoot != false || plan.Target.IsSystem != false || plan.Target.IsClustered != false ||
            plan.Target.IsOffline != false || plan.Target.IsReadOnly != false ||
            !string.Equals(plan.Target.Bus, "USB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A autorização não pode abranger um disco crítico ou inconclusivo.");
        image.Validate(plan.Source, observed, seal.ImageSha256, plan.BootFirmware, plan.StockSha256);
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
    long AcknowledgedBytes, long PossibleWriteEnd, long VerifiedBytes, bool Flushed, string? Detail, long? PossibleWriteStart = null);

internal sealed class PhysicalTransferJournal(string path, Guid operation) : IDisposable
{
    private readonly FileStream file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);

    internal void Record(string stage, long acknowledged = 0, long possibleEnd = 0, long verified = 0,
        bool flushed = false, string? detail = null, long? possibleStart = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new PhysicalTransferEntry(operation, DateTimeOffset.UtcNow, stage, acknowledged, possibleEnd, verified, flushed, detail, possibleStart));
        file.Write(json);
        file.WriteByte((byte)'\n');
        file.Flush(flushToDisk: true);
    }

    public void Dispose() => file.Dispose();
}

internal sealed class JournaledSectorTransfer(ISectorDestination disk, PhysicalTransferJournal journal,
    Action demandIdentity, long capacity, CancellationToken sessionToken, ZeroSectorRange? writeBounds) : ISparseSectorDestination
{
    private const long JournalWindow = 64L << 20;
    private long windowEnd, attemptedEnd, accepted, verified;
    private long? attemptedStart;
    private bool windowClearsZeros;
    private bool flushed;
    private long readAfterFlush, scannedBeforeFlush;
    private readonly Dictionary<long, long> inspectedGaps = new();
    private readonly HashSet<long> clearedWindows = new();
    private readonly System.Diagnostics.Stopwatch phaseClock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan previousReport;
    internal bool ReuseUnchangedZeros { get; init; }
    internal Action<string>? Progress { get; init; }

    internal JournaledSectorTransfer(ISectorDestination disk, PhysicalTransferJournal journal, PhysicalWritePermit permit,
        long capacity, CancellationToken sessionToken = default)
        : this(disk, journal, permit.DemandLiveIdentity, capacity, sessionToken, null) { }

    internal long AcknowledgedBytes => accepted;
    internal void ConfirmRead(long bytes) => verified = bytes;

    internal void CopyAndVerify(Stream source, int sectorSize, string rawSha256, SparseCloneSeal? manifest,
        CancellationToken token)
    {
        if (manifest is null)
        {
            SectorTransfer.CopyAndVerify(source, capacity, sectorSize, rawSha256, this,
                () => Record("Intenção de gravação"), token, verified: ConfirmRead);
            return;
        }
        SectorTransfer.CopySparseAndVerify(source, manifest, capacity, sectorSize, this,
            () => Record("Intenção de gravação inteligente"), token);
        ConfirmRead(ReuseUnchangedZeros ? readAfterFlush : capacity);
        if (ReuseUnchangedZeros)
            Record("Cobertura da verificação inteligente",
                $"Após flush: {readAfterFlush} bytes relidos. Antes do flush: {capacity - readAfterFlush} bytes confirmados zerados e sem escrita.");
    }

    internal void Record(string stage, string? detail = null) =>
        journal.Record(stage, accepted, attemptedEnd, verified, flushed, detail, attemptedStart);

    public void Revalidate()
    {
        demandIdentity();
        disk.Revalidate();
    }

    public void Write(long offset, ReadOnlySpan<byte> bytes) => WriteRange(offset, bytes, clearsZeros: false);

    private void WriteRange(long offset, ReadOnlySpan<byte> bytes, bool clearsZeros)
    {
        long end = checked(offset + bytes.Length);
        long allowedEnd = writeBounds is { } bounds ? checked(bounds.Offset + bounds.Bytes) : capacity;
        if (offset < (writeBounds?.Offset ?? 0) || bytes.IsEmpty || end > allowedEnd || allowedEnd > capacity)
            throw new InvalidDataException("A escrita excede a faixa autorizada.");
        if (offset != attemptedEnd || end > windowEnd || clearsZeros != windowClearsZeros)
        {
            windowEnd = offset + Math.Min(allowedEnd - offset, Math.Max(JournalWindow, bytes.Length));
            windowClearsZeros = clearsZeros;
            var stage = clearsZeros ? "Janela de limpeza de zeros reservada" : "Janela de gravação reservada";
            journal.Record(stage, accepted, windowEnd, possibleStart: offset);
        }
        attemptedStart = offset;
        attemptedEnd = end;
        Revalidate();
        sessionToken.ThrowIfCancellationRequested();
        disk.Write(offset, bytes);
        accepted += bytes.Length;
        if (!clearsZeros)
            scannedBeforeFlush += bytes.Length;
        ReportProgress();
    }

    public void ClearZeroRange(ZeroSectorRange range, CancellationToken token) =>
        InspectZeroRange(range, clear: true, token);

    public long VerifyZeroRange(ZeroSectorRange range, CancellationToken token) =>
        InspectZeroRange(range, clear: false, token);

    private byte[]? zeroBuffer;

    private long InspectZeroRange(ZeroSectorRange range, bool clear, CancellationToken token)
    {
        if (range.Offset < 0 || range.Bytes <= 0 || range.Offset > capacity || range.Bytes > capacity - range.Offset)
            throw new InvalidDataException("A faixa de zero excede o SSD autorizado.");
        var buffer = zeroBuffer ??= new byte[SectorTransfer.SparseBlockBytes];
        bool reuse = !clear && flushed && ReuseUnchangedZeros &&
            inspectedGaps.TryGetValue(range.Offset, out long inspected) && inspected == range.Bytes;
        long read = 0;
        for (long consumed = 0; consumed < range.Bytes;)
        {
            token.ThrowIfCancellationRequested();
            long offset = range.Offset + consumed;
            var data = buffer.AsSpan(0, (int)Math.Min(buffer.Length, range.Bytes - consumed));
            consumed += data.Length;
            if (reuse && !clearedWindows.Contains(offset))
                continue;
            Revalidate();
            if (disk.Read(offset, data) != data.Length)
                throw new IOException($"Leitura incompleta no offset {offset}.");
            if (data.ContainsAnyExcept((byte)0))
            {
                if (!clear)
                    throw new InvalidDataException($"A releitura encontrou dados em uma faixa de zero no offset {offset}.");
                token.ThrowIfCancellationRequested();
                data.Clear();
                WriteRange(offset, data, clearsZeros: true);
                if (ReuseUnchangedZeros)
                    clearedWindows.Add(offset);
            }
            read += data.Length;
            if (clear)
                scannedBeforeFlush += data.Length;
            else
                readAfterFlush += data.Length;
            ReportProgress();
        }
        if (clear && ReuseUnchangedZeros)
            inspectedGaps.Add(range.Offset, range.Bytes);
        return read;
    }

    public int Read(long offset, Span<byte> buffer)
    {
        int bytes = disk.Read(offset, buffer);
        if (flushed)
            readAfterFlush += bytes;
        ReportProgress();
        return bytes;
    }

    private void ReportProgress()
    {
        var elapsed = phaseClock.Elapsed;
        if (Progress is not { } report || elapsed - previousReport < TimeSpan.FromSeconds(4))
            return;
        previousReport = elapsed;
        report(flushed
            ? DescribeProgress("Verificando a gravação", readAfterFlush, ReuseUnchangedZeros ? accepted : capacity, elapsed)
            : DescribeProgress("Gravando e conferindo as regiões zeradas", scannedBeforeFlush, capacity, elapsed));
    }

    internal static string DescribeProgress(string stage, long completed, long total, TimeSpan elapsed)
    {
        if (total <= 0 || completed <= 0)
            return stage;
        var fraction = Math.Min(1, (double)completed / total);
        var remaining = TimeSpan.FromSeconds(Math.Min(TimeSpan.FromDays(1).TotalSeconds,
            elapsed.TotalSeconds * (1 / fraction - 1)));
        return $"{stage} · {fraction:P1} · cerca de {remaining:hh\\:mm\\:ss} restantes";
    }

    public void Flush()
    {
        Progress?.Invoke("Confirmando a persistência dos dados no SSD…");
        Record("Iniciando flush");
        disk.Flush();
        flushed = true;
        phaseClock.Restart();
        previousReport = TimeSpan.Zero;
        Record("Flush concluído");
        Progress?.Invoke("Verificando os setores gravados…");
    }
}
