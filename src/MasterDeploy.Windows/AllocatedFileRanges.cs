using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

internal readonly record struct AllocatedFileRange(long Offset, long Length);

internal static class AllocatedFileRanges
{
    private const int QueryAllocated = 0x000940cf;

    internal static AllocatedFileRange[] Read(SafeFileHandle file, long length)
    {
        var input = new byte[16];
        var data = new byte[64 * 1024];
        var ranges = new List<AllocatedFileRange>();
        long cursor = 0;
        while (cursor < length)
        {
            BinaryPrimitives.WriteInt64LittleEndian(input, cursor);
            BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(8), length - cursor);
            bool complete = DeviceIoControl(file, QueryAllocated, input, input.Length, data, data.Length, out int bytes, 0);
            int error = complete ? 0 : Marshal.GetLastWin32Error();
            if (error is not (0 or 234))
                throw new Win32Exception(error);
            if (bytes < 0 || bytes > data.Length || bytes % 16 != 0 || (!complete && bytes == 0))
                throw new InvalidDataException("Página incompleta do mapa de alocação.");
            for (int index = 0; index < bytes; index += 16)
            {
                long start = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(index));
                long size = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(index + 8));
                if (start < cursor || start > length || size <= 0 || size > length - start)
                    throw new InvalidDataException("Faixa inválida no mapa de alocação.");
                ranges.Add(new(start, size));
                cursor = start + size;
            }
            if (complete)
                break;
        }
        return ranges.ToArray();
    }

    // The caller keeps the same file open with write sharing denied throughout validation.
    internal static Func<long, long, bool>? TryProveUnallocated(SafeFileHandle file, long length)
    {
        try
        {
            var fileSystem = new StringBuilder(32);
            if (!GetVolumeInformationByHandleW(file, null, 0, out _, out _, out _, fileSystem, fileSystem.Capacity) ||
                !fileSystem.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                return null;
            var ranges = Read(file, length);
            return (offset, count) => offset >= 0 && count > 0 && offset <= length - count &&
                !ranges.Any(range => range.Offset < offset + count && range.Offset + range.Length > offset);
        }
        catch (Win32Exception)
        {
            // Unsupported file systems use the existing content-based verifier.
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, int code, byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out int used, nint overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, StringBuilder? volumeName, int volumeNameSize,
        out uint serial, out uint maximumComponentLength, out uint flags, StringBuilder fileSystemName, int fileSystemNameSize);
}
