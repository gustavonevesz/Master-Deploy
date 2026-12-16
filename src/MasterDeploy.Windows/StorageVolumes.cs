using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MasterDeploy.Domain;
using MasterDeploy.Application;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

public sealed record StoragePathEvidence(string Role, int[] Disks, string? Issue);
public sealed record StorageInterfaceEvidence(int ExpectedDisk, int? ObservedDisk, string? Issue);
public sealed record TargetVolumeEvidence(int PartitionNumber, int[] Disks, string? Issue, string? GuidPath = null,
    bool MicrosoftReserved = false);
public sealed record TargetVolumeObservation(IReadOnlyList<TargetVolumeEvidence> Volumes, string? Issue);

public static class StorageVolumes
{
    private const uint GetVolumeDiskExtents = 0x00560000;
    private const uint GetDeviceNumber = 0x002D1080;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint VolumeNameGuid = 1;
    private const string VolumePrefix = @"\\?\Volume{";
    private const string DiskInterfaceSuffix = "#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}";

    public static StorageInterfaceEvidence ObserveInterface(DiskSnapshot disk)
    {
        var path = disk.DevicePath;
        if (path is null || !path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            !path.EndsWith(DiskInterfaceSuffix, StringComparison.OrdinalIgnoreCase) || path.AsSpan(4).Contains('\\'))
            return new(disk.Number, null, "O inventário não trouxe uma interface PnP de disco válida.");

        try
        {
            using var device = OpenMetadata(path, 0);
            var info = new byte[12];
            if (!DeviceIoControl(device, GetDeviceNumber, 0, 0, info, info.Length, out int used, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            const uint diskDeviceType = 7;
            if (used != info.Length || BinaryPrimitives.ReadUInt32LittleEndian(info) != diskDeviceType)
                throw new IOException("A interface abriu um dispositivo de tipo incompatível.");

            int number = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(4));
            if (number < 0)
                throw new IOException("A interface retornou um número de disco inválido.");
            return new(disk.Number, number,
                number == disk.Number ? null : "A interface e o inventário apontam para discos diferentes.");
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            return new(disk.Number, null, error.Message);
        }
    }

    public static DiskGeometry ObserveGeometry(DiskSnapshot disk)
    {
        var device = ObserveInterface(disk);
        if (device.Issue is not null || device.ObservedDisk != disk.Number)
            throw new IOException(device.Issue ?? "A interface do SSD mudou durante a consulta.");
        using var handle = OpenMetadata(disk.DevicePath!, 0);
        var geometry = ReadGeometry(handle);
        if (geometry.Bytes != disk.Size || geometry.LogicalSector != disk.LogicalSector || geometry.PhysicalSector != disk.PhysicalSector)
            throw new IOException("A geometria da interface física diverge do inventário do Windows.");
        return geometry;
    }

    internal static DiskGeometry ReadGeometry(SafeFileHandle device)
    {
        const uint GetGeometry = 0x000700a0, QueryProperty = 0x002d1400;
        var geometry = new byte[256];
        if (!DeviceIoControl(device, GetGeometry, 0, 0, geometry, geometry.Length, out var geometryUsed, 0) || geometryUsed < 32)
            throw new IOException("Não foi possível confirmar a capacidade pelo handle.");
        var query = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, 6); // StorageAccessAlignmentProperty
        var alignment = new byte[28];
        if (!DeviceIoControl(device, QueryProperty, query, query.Length, alignment, alignment.Length, out var used, 0) ||
            used < alignment.Length)
            throw new IOException("Não foi possível confirmar o alinhamento pelo handle.");
        return new(BinaryPrimitives.ReadInt64LittleEndian(geometry.AsSpan(24)), BinaryPrimitives.ReadInt32LittleEndian(alignment.AsSpan(16)),
            BinaryPrimitives.ReadInt32LittleEndian(alignment.AsSpan(20)), BinaryPrimitives.ReadInt32LittleEndian(alignment.AsSpan(24)));
    }

    public static StoragePathEvidence Observe(string role, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal))
            return new(role, [], "Caminho local indisponível.");

        try
        {
            using var item = OpenMetadata(path, BackupSemantics);
            return ObserveOpened(role, item);
        }
        catch (Exception error) when (error is IOException or Win32Exception or ArgumentException or OverflowException)
        {
            return new(role, [], error.Message);
        }
    }

    internal static StoragePathEvidence ObserveOpened(string role, SafeFileHandle item)
    {
        try
        {
            var finalPath = new StringBuilder(512);
            uint length = GetFinalPathNameByHandleW(item, finalPath, (uint)finalPath.Capacity, VolumeNameGuid);
            if (length >= finalPath.Capacity)
            {
                finalPath.EnsureCapacity(checked((int)length + 1));
                length = GetFinalPathNameByHandleW(item, finalPath, (uint)finalPath.Capacity, VolumeNameGuid);
            }
            if (length == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (length >= finalPath.Capacity)
                throw new IOException("O caminho final mudou durante a consulta.");

            string resolved = finalPath.ToString();
            var boundary = resolved.IndexOf('}');
            if (!resolved.StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase) ||
                boundary < VolumePrefix.Length || !Guid.TryParse(resolved[VolumePrefix.Length..boundary], out _) ||
                boundary + 1 >= resolved.Length || resolved[boundary + 1] != '\\')
                throw new IOException("O caminho final não aponta para um volume local identificável.");

            return new(role, DiskNumbers(ReadExtents(resolved[..(boundary + 1)])), null);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception or ArgumentException or OverflowException)
        {
            return new(role, [], error.Message);
        }
    }

    public static TargetVolumeObservation ObserveTargetVolumes(DiskSnapshot selected, StorageObservation? inventory)
    {
        if (inventory?.PartitionMounts is not { } mounts ||
            inventory.Warnings.Any(warning => warning.StartsWith("Get-Partition:", StringComparison.Ordinal)))
            return new([], "Mapeamento de volumes do inventário indisponível.");
        if (StoragePreflight.FindTarget(selected, inventory) is not { } disk)
            return new([], "O SSD selecionado já não corresponde ao inventário.");

        var entries = mounts.Where(mount => mount.DiskNumber == disk.Number).ToLookup(mount => mount.PartitionNumber);
        if (entries.Count != disk.Partitions.Count)
            return new([], "As partições e os volumes informados pelo inventário divergem.");

        var volumes = disk.Partitions.Select(partition =>
        {
            var rows = entries[partition.Number].ToArray();
            return rows.Length == 1
                ? ObservePartition(disk.Number, partition, rows[0].AccessPaths)
                : new TargetVolumeEvidence(partition.Number, [], "Mapeamento de partição ausente ou ambíguo.");
        }).ToArray();
        return new(volumes, null);
    }

    private static TargetVolumeEvidence ObservePartition(int disk, PartitionSnapshot partition, string[] paths)
    {
        var names = paths.Where(path => path.StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (Guid.TryParse(partition.GptType, out var type) && type == new Guid("e3c9e316-0b5c-4db8-817d-f92df00215ae"))
            return paths.Length == 0 && string.IsNullOrEmpty(partition.Letter)
                ? new(partition.Number, [disk], null, MicrosoftReserved: true)
                : new(partition.Number, [], "A partição MSR apresenta ponto de montagem inesperado.");
        if (names.Length != 1 || names[0].Length != VolumePrefix.Length + 38 ||
            !names[0].EndsWith(@"}\", StringComparison.Ordinal) ||
            !Guid.TryParseExact(names[0].AsSpan(VolumePrefix.Length, names[0].Length - VolumePrefix.Length - 2), "D", out _))
            return new(partition.Number, [], "A partição não possui uma identificação de volume inequívoca.");

        try
        {
            var extents = ReadExtents(names[0][..^1]);
            bool matches = extents.Length == 1 && extents[0].Disk == disk &&
                extents[0].Offset == partition.Offset && extents[0].Length == partition.Size;
            return new(partition.Number, DiskNumbers(extents), matches
                ? null : "A extensão física do volume diverge da partição selecionada.", matches ? names[0][..^1] : null);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception)
        {
            return new(partition.Number, [], error.Message);
        }
    }

    private static DiskExtent[] ReadExtents(string volumePath)
    {
        using var volume = OpenMetadata(volumePath, 0);
        return ReadExtents(volume);
    }

    internal static DiskExtent[] ReadExtents(SafeFileHandle volume)
    {
        var extents = new byte[4096];
        if (!DeviceIoControl(volume, GetVolumeDiskExtents, 0, 0, extents, extents.Length, out int used, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (used < 0 || used > extents.Length)
            throw new InvalidDataException("O tamanho da resposta do volume é inválido.");
        return ParseExtents(extents.AsSpan(0, used));
    }

    private static DiskExtent[] ParseExtents(ReadOnlySpan<byte> buffer)
    {
        const int firstExtent = 8;
        const int extentSize = 24;
        if (buffer.Length < firstExtent + extentSize)
            throw new InvalidDataException("A resposta do volume está incompleta.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        if (count <= 0 || count > (buffer.Length - firstExtent) / extentSize)
            throw new InvalidDataException("A quantidade de extensões do volume é inválida.");

        var extents = new DiskExtent[count];
        for (int index = 0; index < count; index++)
        {
            var item = buffer[(firstExtent + index * extentSize)..];
            var disk = BinaryPrimitives.ReadInt32LittleEndian(item);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(item[8..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(item[16..]);
            if (disk < 0 || offset < 0 || length <= 0)
                throw new InvalidDataException("O volume retornou uma extensão inválida.");
            extents[index] = new(disk, offset, length);
        }
        return extents;
    }

    private static int[] DiskNumbers(DiskExtent[] extents) => extents.Select(item => item.Disk).Distinct().Order().ToArray();

    internal sealed record DiskExtent(int Disk, long Offset, long Length);

    private static SafeFileHandle OpenMetadata(string path, uint flags) => OpenDevice(path, 0, ShareAll, flags);

    internal static SafeFileHandle OpenDevice(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFileW(path, access, share, 0, OpenExisting, flags, 0);
        if (!handle.IsInvalid)
            return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputSize,
        [Out] byte[] output, int outputSize, out int used, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out int used, nint overlapped);
}
