using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.StorageLab;

internal static class LabSparseFiles
{
    private const int SetSparse = 0x000900c4;
    private const int SetZero = 0x000980c8;
    private const int QueryAllocated = 0x000940cf;

    internal static void MarkSparse(SafeFileHandle file) => Control(file, SetSparse);

    internal static ImageRange[] ReadAllocated(SafeFileHandle file, long length)
    {
        var input = new byte[16];
        var data = new byte[64 * 1024];
        var ranges = new List<ImageRange>();
        long cursor = 0;
        while (cursor < length)
        {
            BinaryPrimitives.WriteInt64LittleEndian(input, cursor);
            BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(8), length - cursor);
            bool complete = DeviceIoControl(file, QueryAllocated, input, input.Length, data, data.Length, out int bytes, 0);
            // ERROR_MORE_DATA still returns the complete descriptors that fit in the buffer.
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

    internal static ImageRange[] Complement(ImageRange[] ranges, long capacity)
    {
        var holes = new List<ImageRange>();
        long end = 0;
        foreach (var range in ranges)
        {
            if (range.Start < end || range.Length <= 0 || range.Start > capacity ||
                range.Length > capacity - range.Start || range.Start % 512 != 0 || range.Length % 512 != 0)
                throw new InvalidDataException("Limites ou alinhamento do mapa sintético inválidos.");
            if (range.Start > end)
                holes.Add(new(end, range.Start - end));
            end = range.Start + range.Length;
        }
        if (end < capacity)
            holes.Add(new(end, capacity - end));
        return holes.ToArray();
    }

    internal static void ZeroRange(SafeFileHandle file, ImageRange range)
    {
        var region = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(region, range.Start);
        BinaryPrimitives.WriteInt64LittleEndian(region.AsSpan(8), range.Start + range.Length);
        Control(file, SetZero, region);
    }

    private static void Control(SafeFileHandle file, int operation, byte[]? input = null)
    {
        if (!DeviceIoControl(file, operation, input, input?.Length ?? 0, null, 0, out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(SafeFileHandle file, int code, byte[]? input, int inputSize,
        [Out] byte[]? output, int outputSize, out int used, nint overlapped);


}
