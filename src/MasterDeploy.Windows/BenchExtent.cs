using System.Buffers.Binary;
using System.Security.Cryptography;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

internal sealed class BoundedSectorDestination(ISectorDestination disk, long begin, long length, int sector)
    : ISectorDestination
{
    public void Revalidate() => disk.Revalidate();
    public void Flush() => disk.Flush();

    public int Read(long offset, Span<byte> data)
    {
        DemandRange(offset, data.Length);
        return disk.Read(offset, data);
    }

    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        DemandRange(offset, data.Length);
        disk.Revalidate();
        disk.Write(offset, data);
    }

    private void DemandRange(long offset, int bytes)
    {
        if (sector is not (512 or 4096) || begin < 0 || length <= 0 || begin % sector != 0 || length % sector != 0 ||
            length > long.MaxValue - begin || offset < begin || offset % sector != 0 ||
            bytes <= 0 || bytes % sector != 0 || offset - begin > length - bytes)
            throw new InvalidDataException("Operação fora da faixa alinhada autorizada.");
    }
}

internal sealed record BenchExtent(long Offset)
{
    internal const int Window = 4 << 20;
    internal const int Length = 4 * Window;
    internal const int Sector = 512;

    internal static (BenchExtent Area, byte[] UpdatedSector) Plan(ReadOnlySpan<byte> mbr, DiskSnapshot disk)
    {
        if (disk.Size % Sector != 0 || disk.Style != "MBR" || mbr.Length != Sector ||
            mbr[510] != 0x55 || mbr[511] != 0xaa || disk.Partitions.Count != 3 ||
            mbr[450] != 0x07 || mbr[466] != 0x07 || mbr[482] != 0x27 ||
            mbr.Slice(494, 16).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("O layout precisa ser o MBR Legacy com três partições e Recovery ao final.");

        long end = Sector;
        var parts = disk.Partitions.OrderBy(p => p.Offset).ToArray();
        for (var index = 0; index < 3; index++)
        {
            var entry = mbr.Slice(446 + 16 * index, 16);
            long offset = (long)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]) * Sector;
            long bytes = (long)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]) * Sector;
            if (entry[0] != (index == 0 ? 0x80 : 0) || bytes == 0 || offset < end ||
                offset > disk.Size || bytes > disk.Size - offset ||
                parts[index].Offset != offset || parts[index].Size != bytes)
                throw new InvalidDataException("O MBR no handle diverge da topologia observada.");
            end = offset + bytes;
        }

        long start = checked((parts[2].Offset + 2L * Window - 1) / Window * Window);
        if (start > end || Length > end - start)
            throw new InvalidDataException("A antiga extensão Recovery não comporta a área alinhada.");
        var updated = mbr.ToArray();
        updated.AsSpan(478, 16).Clear();
        return (new(start), updated);
    }

    internal void DemandFree(DiskSnapshot disk, ReadOnlySpan<byte> mbr, string? expectedMbr)
    {
        if (expectedMbr is not { Length: 64 } || !expectedMbr.All(Uri.IsHexDigit) ||
            mbr.Length != Sector || !Digest(mbr).Equals(expectedMbr, StringComparison.OrdinalIgnoreCase) ||
            disk.Style != "MBR" || disk.Partitions.Count != 2 || Offset < Window || Offset % Window != 0 ||
            Offset > disk.Size || Length > disk.Size - Offset ||
            disk.Partitions.Any(p => p.Offset < 0 || p.Size <= 0 || p.Offset > Offset || p.Size > Offset - p.Offset))
            throw new InvalidDataException("O MBR ou a extensão livre diverge do plano verificado.");
    }

    internal void RunIntelligentTrial(ISectorDestination disk, PhysicalTransferJournal journal,
        Action demandIdentity, CancellationToken token)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var area = new BoundedSectorDestination(disk, Offset, Length, Sector);
        var residue = new ZeroSectorRange(Offset + Window, Window);
        var clean = new ZeroSectorRange(Offset + 2L * Window, Window);
        var marker = new byte[Window];
        var zeroHash = Digest(marker);
        marker.AsSpan().Fill(0xa5);
        var markerHash = Digest(marker);
        var baseline = HashWindows(disk, token);
        if (baseline.Any(hash => hash != zeroHash))
            throw new InvalidDataException("As quatro janelas precisam corresponder à linha de base verificada.");
        journal.Record("Linha de base do ensaio", detail: System.Text.Json.JsonSerializer.Serialize(new
        {
            StartLba = Offset / Sector, EndLbaExclusive = (Offset + Length) / Sector, baseline, markerHash
        }));
        var transfer = new JournaledSectorTransfer(area, journal, demandIdentity, Offset + Length, token, residue);
        try
        {
            transfer.Record("Plantando resíduo conhecido");
            transfer.Write(residue.Offset, marker);
            transfer.Flush();
            var planted = HashWindows(disk, token);
            if (planted[1] != markerHash || planted[0] != zeroHash || planted[2] != zeroHash || planted[3] != zeroHash)
                throw new IOException("O plantio divergiu da faixa autorizada.");
            transfer.Record("Resíduo verificado após flush", markerHash);

            transfer = new JournaledSectorTransfer(area, journal, demandIdentity, Offset + Length, token, residue);
            transfer.Record("Iniciando ensaio de limpeza inteligente");
            transfer.ClearZeroRange(residue, token);
            var dirtyWritten = transfer.AcknowledgedBytes;
            transfer.ClearZeroRange(clean, token);
            if (dirtyWritten != Window || transfer.AcknowledgedBytes != dirtyWritten)
                throw new IOException("A quantidade gravada divergiu do ensaio de limpeza seletiva.");
            transfer.Flush();
            transfer.VerifyZeroRange(residue, token);
            transfer.VerifyZeroRange(clean, token);
            var after = HashWindows(disk, token);
            if (!after.SequenceEqual(baseline))
                throw new IOException("As quatro janelas divergiram após a limpeza.");
            demandIdentity();
            transfer.ConfirmRead(Length);
            transfer.Record("Ensaio verificado pelo mesmo handle", System.Text.Json.JsonSerializer.Serialize(new
            {
                WindowsSha256 = after, ElapsedSeconds = timer.Elapsed.TotalSeconds
            }));
        }
        catch (Exception error)
        {
            transfer.Record("Falha no ensaio e sessão encerrada", error.Message);
            throw;
        }
    }

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal string[] HashWindows(ISectorDestination disk, CancellationToken token)
    {
        var limited = new BoundedSectorDestination(disk, Offset, Length, Sector);
        byte[] data = new byte[Window];
        var hashes = new string[4];
        for (int index = 0; index < hashes.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            limited.Revalidate();
            if (limited.Read(Offset + (long)index * Window, data) != data.Length)
                throw new IOException("Leitura incompleta da faixa de bancada.");
            hashes[index] = Convert.ToHexString(SHA256.HashData(data));
        }
        limited.Revalidate();
        return hashes;
    }

    internal static string WriteMbr(ISectorDestination disk, byte[] updated, Action<string> record, CancellationToken token)
    {
        var limited = new BoundedSectorDestination(disk, 0, Sector, Sector);
        if (updated.Length != Sector)
            throw new InvalidDataException("O setor MBR não tem 512 bytes.");
        token.ThrowIfCancellationRequested();
        record("Possível escrita [LBA 0, LBA 1)");
        token.ThrowIfCancellationRequested();
        limited.Write(0, updated);
        record("Setor MBR reconhecido. Flush pendente.");
        token.ThrowIfCancellationRequested();
        limited.Flush();
        record("Flush concluído");
        var observed = new byte[Sector];
        token.ThrowIfCancellationRequested();
        limited.Revalidate();
        if (limited.Read(0, observed) != Sector || !observed.AsSpan().SequenceEqual(updated))
            throw new IOException("A releitura do MBR divergiu.");
        limited.Revalidate();
        return Convert.ToHexString(SHA256.HashData(observed));
    }
}
