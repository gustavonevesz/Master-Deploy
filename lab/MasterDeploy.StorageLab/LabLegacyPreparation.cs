using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MasterDeploy.Application;

namespace MasterDeploy.StorageLab;

internal static partial class LabHost
{
    internal static async Task MaterializeRawAsync(string emulator, string run, string? outputDirectory = null)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var reportPath = RequireLocalFile(Path.Combine(Path.GetFullPath(run), "relatorio.json"), ".json");
        run = Path.GetDirectoryName(reportPath)!;
        using var report = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var data = report.RootElement;
        if (data.GetProperty("Mode").GetString() != "legacy" || !data.GetProperty("Success").GetBoolean() ||
            !data.GetProperty("LayoutVerified").GetBoolean())
            throw new InvalidDataException("A exportação exige uma imagem Legacy preparada e verificada.");
        var source = RequireLocalFile(Path.Combine(run, "target.qcow2"), ".qcow2");
        using var locked = OpenSequentialRead(source);
        long bytes = data.GetProperty("VirtualBytes").GetInt64();
        _ = PhysicalPlan.PreviewLayout(bytes);
        var hash = VerifyBootImage(locked, bytes);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk => disk.GetProperty("File").GetString() == "target.qcow2" &&
            disk.GetProperty("AfterSha256").GetString() == hash))
            throw new InvalidDataException("A imagem preparada diverge do SHA-256 registrado.");

        string outputRoot = Path.GetFullPath(outputDirectory ?? run);
        if (!Directory.Exists(outputRoot) || File.GetAttributes(outputRoot).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("O diretório de exportação precisa ser local.");
        string destination = Path.Combine(outputRoot, "sectors.raw");
        string seal = Path.Combine(outputRoot, "sectors.json");
        var destinationDrive = new DriveInfo(Path.GetPathRoot(outputRoot)!);
        if (File.Exists(destination) || File.Exists(seal) || !string.Equals(destinationDrive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("A exportação esparsa exige uma nova origem RAW em NTFS local.");
        using var map = System.Text.Json.JsonDocument.Parse(await ImageToolAsync(emulator, ["map", "-f", "qcow2", "--output=json", source]));
        long estimate = map.RootElement.EnumerateArray().Where(range => !range.GetProperty("zero").GetBoolean())
            .Sum(range => range.GetProperty("length").GetInt64());
        if (destinationDrive.AvailableFreeSpace < checked(estimate + (4L << 30)))
            throw new IOException("Espaço temporário insuficiente para exportar os setores.");
        bool createdImage = false, createdSeal = false;
        try
        {
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdImage = true;
                const uint setSparse = 0x000900c4;
                if (!DeviceIoControl(output.SafeFileHandle, setSparse, 0, 0, 0, 0, out _, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível criar um RAW esparso no NTFS.");
                output.SetLength(bytes);
            }

            Console.WriteLine("MD|stage|Exportando setores para RAW esparso");
            // The newly created NTFS sparse ranges read as zeros. QEMU can skip fully zero regions.
            await ImageToolAsync(emulator, ["convert", "-f", "qcow2", "-O", "raw", "-n", "--target-is-zero",
                "-S", "4k", source, destination]);
            using var raw = OpenSequentialRead(destination);
            if (raw.Length != bytes)
                throw new InvalidDataException("O RAW exportado tem capacidade diferente da validada.");
            Console.WriteLine("MD|stage|Comparando os setores do RAW com a origem");
            await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "raw", source, destination]);
            Console.WriteLine("MD|stage|Calculando o SHA-256 dos setores exportados");
            var metadata = new SectorImageSeal(raw.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)),
                hash, data.GetProperty("IsoSha256").GetString()!, data.GetProperty("ImageIndex").GetInt32(), "raw");
            await using (var output = new FileStream(seal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdSeal = true;
                await System.Text.Json.JsonSerializer.SerializeAsync(output, metadata);
            }
            Console.WriteLine($"MD|raw|{destination}");
        }
        catch
        {
            if (createdSeal)
                File.Delete(seal);
            if (createdImage)
                File.Delete(destination);
            throw;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint operation, nint input, uint inputBytes,
        nint output, uint outputBytes, out uint returned, nint overlapped);

    private static async Task VerifyLegacyLayoutAsync(string emulator, string disk, LegacyImageSpec spec, string run, bool requireRecoveryType = false)
    {
        spec.Validate();
        var mbrPath = Path.Combine(run, "mbr.bin");
        await ImageToolAsync(emulator, ["dd", "-f", "qcow2", "-O", "raw", "bs=512", "count=1", $"if={disk}", $"of={mbrPath}"]);
        var mbr = await File.ReadAllBytesAsync(mbrPath);
        if (mbr.Length != 512 || mbr[510] != 0x55 || mbr[511] != 0xaa || mbr[..440].All(value => value == 0))
            throw new InvalidDataException("O disco virtual não tem MBR com código de boot válido.");
        for (var index = 0; index < spec.Layout.Count; index++)
        {
            var expected = spec.Layout[index];
            int entry = 446 + 16 * index;
            int type = mbr[entry + 4];
            if (requireRecoveryType && index == 2 && type != 0x27)
                throw new InvalidDataException("A partição adaptada não está marcada como recuperação.");
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(entry + 8, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(entry + 12, 4));
            if (mbr[entry] != (index == 0 ? 0x80 : 0) || (type != 7 && (index != 2 || type != 0x27)) ||
                offset * 512L != expected.Offset || length * 512L != expected.Size)
                throw new InvalidDataException($"A partição {index + 1} do MBR diverge do layout autorizado.");
        }
        if (mbr.AsSpan(494, 16).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("O MBR contém uma quarta partição inesperada.");
    }
}
