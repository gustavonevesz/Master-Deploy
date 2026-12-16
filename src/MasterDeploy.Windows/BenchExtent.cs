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
