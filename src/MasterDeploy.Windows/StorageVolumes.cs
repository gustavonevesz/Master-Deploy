using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

public sealed record StoragePathEvidence(string Role, int[] Disks, string? Issue);

public static class StorageVolumes
{
    private const uint GetVolumeDiskExtents = 0x00560000;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint VolumeNameGuid = 1;
    private const string VolumePrefix = @"\\?\Volume{";

    public static StoragePathEvidence Observe(string role, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal))
            return new(role, [], "Caminho local indisponível.");

        try
        {
            using var item = OpenMetadata(path, BackupSemantics);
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

            using var volume = OpenMetadata(resolved[..(boundary + 1)], 0);
            var extents = new byte[4096];
            if (!DeviceIoControl(volume, GetVolumeDiskExtents, 0, 0, extents, extents.Length, out int used, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return new(role, ReadDiskNumbers(extents.AsSpan(0, used)), null);
        }
        catch (Exception error) when (error is IOException or Win32Exception or ArgumentException or OverflowException)
        {
            return new(role, [], error.Message);
        }
    }

    private static int[] ReadDiskNumbers(ReadOnlySpan<byte> buffer)
    {
        const int firstExtent = 8;
        const int extentSize = 24;
        if (buffer.Length < firstExtent + extentSize)
            throw new InvalidDataException("A resposta do volume está incompleta.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        if (count <= 0 || count > (buffer.Length - firstExtent) / extentSize)
            throw new InvalidDataException("A quantidade de extensões do volume é inválida.");

        var disks = new SortedSet<int>();
        for (int index = 0; index < count; index++)
        {
            var disk = BinaryPrimitives.ReadInt32LittleEndian(buffer[(firstExtent + index * extentSize)..]);
            if (disk < 0)
                throw new InvalidDataException("O volume retornou um número de disco inválido.");
            disks.Add(disk);
        }
        return [.. disks];
    }

    private static SafeFileHandle OpenMetadata(string path, uint flags)
    {
        var handle = CreateFileW(path, 0, ShareAll, 0, OpenExisting, flags, 0);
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
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputSize,
        [Out] byte[] output, int outputSize, out int used, nint overlapped);
}
