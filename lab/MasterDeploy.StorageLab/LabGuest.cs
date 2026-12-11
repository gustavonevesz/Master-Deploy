using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.StorageLab;

internal static partial class LabGuest
{
    internal const string Manufacturer = "MasterDeploy-QEMU";
    internal const string Product = "MasterDeploy-StorageLab";
    internal const string ProtectedSerial = "MDLAB-SYSTEM";
    internal const string TargetSerial = "MDLAB-TARGET";
    internal const string SpareSerial = "MDLAB-SPARE";
    internal const long DiskBytes = 32L * 1024 * 1024;
    internal const int MarkerOffset = 64 * 1024;
    internal static ReadOnlySpan<byte> Marker => "MASTERDEPLOY-VM-WRITE"u8;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint StorageQueryProperty = 0x002D1400;
    private const uint DiskGetLength = 0x0007405C;
    private const int UsbBus = 7;
    private static string? trace;

    internal static int Run()
    {
        StartGuest();

        var system = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        CheckBlocked("system", () => OpenForWrite(system, system.Number));

        using var original = OpenForWrite(target, target.Number);
        WriteMarker(original, target);
        WriteLog($"LAB:target-write-ok disk={target.Number}");
        WriteLog("LAB:swap-requested");

        var spare = Find(SpareSerial, TimeSpan.FromSeconds(50));
        CheckBlocked("held-handle", () => WriteMarker(original, target));
        CheckBlocked("replacement", () => OpenForWrite(target, spare.Number));
        WriteLog($"LAB:replacement-seen disk={spare.Number}");
        WriteLog("LAB:pass");
        return 0;
    }

    private static void StartGuest()
    {
        AssertGuest();
        trace = Environment.GetEnvironmentVariable("MDLAB_TRACE");
        if (trace is null || Path.GetFileName(trace) != "GUEST.LOG" ||
            !File.Exists(Path.Combine(Path.GetPathRoot(trace)!, "TRACE.TAG")))
        {
            trace = null;
            throw new InvalidOperationException("Mídia de relatório do laboratório indisponível.");
        }
        WriteLog("LAB:guest-started");
    }

    internal static void TryLogFailure(string message)
    {
        if (trace is not null)
            WriteLog($"LAB:error {message}");
    }

    private static readonly object TraceLock = new();

    private static void WriteLog(string line)
    {
        lock (TraceLock)
            AppendLog(line);
    }

    private static void AppendLog(string line)
    {
        using var file = new FileStream(trace!, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        file.Write(Encoding.UTF8.GetBytes(line + "\r\n"));
        file.Flush(flushToDisk: true);
    }

    private static void AssertGuest()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        using var winPe = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT");
        if (winPe is null || bios?.GetValue("SystemManufacturer") as string != Manufacturer ||
            bios.GetValue("SystemProductName") as string != Product)
        {
            throw new InvalidOperationException("O executor de laboratório requer WinPE com os identificadores da VM.");
        }
    }

    private static void CheckBlocked(string scenario, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException)
        {
            WriteLog($"LAB:{scenario}-blocked {error.Message}");
            return;
        }
        throw new InvalidOperationException($"O cenário {scenario} permitiu uma operação que deveria ser bloqueada.");
    }

    private static DiskIdentity Find(string serial, TimeSpan timeout)
    {
        var limit = DateTime.UtcNow + timeout;
        var lastSeen = new List<string>();
        do
        {
            var matches = new List<DiskIdentity>();
            lastSeen.Clear();
            for (var number = 0; number < 16; number++)
            {
                using var handle = Open(number, GenericRead);
                if (handle.IsInvalid)
                    continue;
                try
                {
                    var identity = ReadIdentity(handle, number);
                    lastSeen.Add($"{number}:{identity.Serial}:{identity.Bus}:{identity.Bytes}");
                    if (identity.Serial == serial)
                        matches.Add(identity);
                }
                catch (Win32Exception) { }
            }

            if (matches.Count == 1)
                return matches[0];
            if (matches.Count > 1)
                throw new InvalidOperationException($"Identidade duplicada no laboratório: {serial}.");
            Thread.Sleep(350);
        } while (DateTime.UtcNow < limit);

        throw new IOException($"Disco {serial} não apareceu. Última leitura: {string.Join(", ", lastSeen)}.");
    }

    private static SafeFileHandle OpenForWrite(DiskIdentity expected, int number, long bytes = DiskBytes)
    {
        // Check with a read-only handle, then verify again on the very handle that would perform the write.
        RequireTarget(expected, bytes);
        using (var reader = Open(number, GenericRead))
            RequireIdentity(reader, expected, number);

        var writer = Open(number, GenericRead | GenericWrite);
        try
        {
            RequireIdentity(writer, expected, number);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    private static void RequireTarget(DiskIdentity expected, long bytes = DiskBytes)
    {
        if (expected.Serial != TargetSerial || expected.Bus != UsbBus || expected.Bytes != bytes)
            throw new InvalidOperationException("O disco está fora do destino descartável permitido.");
    }

    private static void RequireIdentity(SafeFileHandle handle, DiskIdentity expected, int number)
    {
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível abrir o dispositivo.");
        if (ReadIdentity(handle, number) != expected)
            throw new InvalidOperationException("A identidade do destino mudou.");
    }

    private static DiskIdentity ReadIdentity(SafeFileHandle handle, int number)
    {
        var storage = new byte[1024];
        if (!DeviceIoControl(handle, StorageQueryProperty, new byte[12], 12, storage, storage.Length, out var used, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (used < 36 || used > storage.Length)
            throw new IOException("Descritor de armazenamento incompleto.");
        var length = new byte[8];
        if (!DeviceIoControl(handle, DiskGetLength, null, 0, length, length.Length, out var lengthUsed, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (lengthUsed < length.Length)
            throw new IOException("Tamanho do disco indisponível.");

        string Field(int position)
        {
            int offset = BinaryPrimitives.ReadInt32LittleEndian(storage.AsSpan(position, 4));
            if (offset < 36 || offset >= used)
                return "";
            int end = Array.IndexOf<byte>(storage, 0, offset, used - offset);
            return end < 0 ? "" : Encoding.ASCII.GetString(storage, offset, end - offset).Trim();
        }
        return new DiskIdentity(number, Field(24), Field(12), Field(16),
            BinaryPrimitives.ReadInt32LittleEndian(storage.AsSpan(28, 4)), BinaryPrimitives.ReadInt64LittleEndian(length));
    }

    private static void WriteMarker(SafeFileHandle handle, DiskIdentity target)
    {
        RequireTarget(target);
        RequireIdentity(handle, target, target.Number);
        byte[] sector = new byte[4096];
        Marker.CopyTo(sector);
        if (!SetFilePointerEx(handle, MarkerOffset, out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao posicionar marcador.");
        if (!WriteFile(handle, sector, sector.Length, out var written, 0) || written != sector.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Gravação do marcador bloqueada ou incompleta.");
        if (!FlushFileBuffers(handle))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao confirmar a gravação.");
    }

    private static SafeFileHandle Open(int number, uint access) =>
        CreateFileW($@"\\.\PhysicalDrive{number}", access, 3, 0, 3, access == GenericRead ? 0U : 0x80000000U, 0);

    private sealed record DiskIdentity(int Number, string Serial, string Vendor, string Model, int Bus, long Bytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint sharing, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[]? input, int inputSize,
        [Out] byte[] output, int outputSize, out int used, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilePointerEx(SafeFileHandle handle, long offset, out long position, uint origin);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle handle, byte[] bytes, int count, out int written, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle handle);
}
