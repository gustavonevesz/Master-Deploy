using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.StorageLab;

internal static partial class LabHost
{
    internal static async Task MaterializeRawAsync(string emulator, string run, string? outputDirectory = null, bool includeMap = false)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var reportPath = RequireLocalFile(Path.Combine(Path.GetFullPath(run), "relatorio.json"), ".json");
        run = Path.GetDirectoryName(reportPath)!;
        using var report = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var data = report.RootElement;
        var mode = data.GetProperty("Mode").GetString();
        if (mode is not ("legacy" or "uefi") || !data.GetProperty("Success").GetBoolean() ||
            !data.GetProperty("LayoutVerified").GetBoolean())
            throw new InvalidDataException("A exportação exige uma imagem preparada e verificada.");
        var source = RequireLocalFile(Path.Combine(run, "target.qcow2"), ".qcow2");
        using var locked = OpenSequentialRead(source);
        long bytes = data.GetProperty("VirtualBytes").GetInt64();
        var firmware = mode == "uefi" ? Firmware.Uefi : Firmware.Legacy;
        _ = PhysicalPlan.PreviewLayout(bytes, firmware);
        var hash = VerifyBootImage(locked, bytes);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk => disk.GetProperty("File").GetString() == "target.qcow2" &&
            disk.GetProperty("AfterSha256").GetString() == hash))
            throw new InvalidDataException("A imagem preparada diverge do SHA-256 registrado.");

        string outputRoot = Path.GetFullPath(outputDirectory ?? run);
        if (!Directory.Exists(outputRoot) || File.GetAttributes(outputRoot).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("O diretório de exportação precisa ser local.");
        string destination = Path.Combine(outputRoot, "sectors.raw");
        string seal = Path.Combine(outputRoot, "sectors.json");
        string mapFile = Path.Combine(outputRoot, "sectors.map.json");
        var destinationDrive = new DriveInfo(Path.GetPathRoot(outputRoot)!);
        if (File.Exists(destination) || File.Exists(seal) || includeMap && File.Exists(mapFile) || !string.Equals(destinationDrive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("A exportação esparsa exige uma nova origem RAW em NTFS local.");
        using var map = System.Text.Json.JsonDocument.Parse(await ImageToolAsync(emulator, ["map", "-f", "qcow2", "--output=json", source]));
        long estimate = map.RootElement.EnumerateArray().Where(range => !range.GetProperty("zero").GetBoolean())
            .Sum(range => range.GetProperty("length").GetInt64());
        if (destinationDrive.AvailableFreeSpace < checked(estimate + (4L << 30)))
            throw new IOException("Espaço temporário insuficiente para exportar os setores.");
        bool createdImage = false, createdSeal = false, createdMap = false;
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
            using var raw = includeMap ? new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess) : OpenSequentialRead(destination);
            if (raw.Length != bytes)
                throw new InvalidDataException("O RAW exportado tem capacidade diferente da validada.");
            Console.WriteLine("MD|stage|Comparando os setores do RAW com a origem");
            await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "raw", source, destination]);
            if (firmware == Firmware.Uefi)
                DeploymentImageSpec.ValidateGptSignatures(raw, bytes);
            Console.WriteLine("MD|stage|Calculando o SHA-256 dos setores exportados");
            // QEMU already compared the RAW against the verified QCOW2. Hash allocated bytes and logical holes once.
            var sparse = includeMap ? LabSparseClone.Generate(raw.SafeFileHandle, null) : null;
            if (sparse is not null)
            {
                SectorTransfer.ValidateSparseSeal(sparse, 512);
                await using var output = new FileStream(mapFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                createdMap = true;
                await System.Text.Json.JsonSerializer.SerializeAsync(output, sparse);
                output.Flush(true);
            }
            var metadata = new SectorImageSeal(raw.Length, sparse?.RawSha256 ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)),
                hash, data.GetProperty("IsoSha256").GetString()!, data.GetProperty("ImageIndex").GetInt32(), "raw", firmware,
                data.TryGetProperty("StockSha256", out var stock) ? stock.GetString() : null);
            await using (var output = new FileStream(seal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdSeal = true;
                await System.Text.Json.JsonSerializer.SerializeAsync(output, metadata);
            }
            Console.WriteLine($"MD|raw|{destination}");
        }
        catch
        {
            if (createdMap)
                File.Delete(mapFile);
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

    private static async Task VerifyGptLayoutAsync(string emulator, string disk, DeploymentImageSpec spec, string run)
    {
        var path = Path.Combine(run, "gpt.bin");
        await ImageToolAsync(emulator, ["dd", "-f", "qcow2", "-O", "raw", "bs=512", "count=34", $"if={disk}", $"of={path}"]);
        var data = await File.ReadAllBytesAsync(path);
        if (data.Length != 34 * 512 || data[450] != 0xee || data[510] != 0x55 || data[511] != 0xaa ||
            !data.AsSpan(512, 8).SequenceEqual("EFI PART"u8) ||
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(544)) != spec.Geometry.Bytes / 512 - 1 ||
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(584)) != 2 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(592)) != 128 ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(596)) != 128)
            throw new InvalidDataException("Cabeçalhos da imagem GPT divergentes.");
        Guid[] types =
        [
            new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b"), new("e3c9e316-0b5c-4db8-817d-f92df00215ae"),
            new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7"), new("de94bba4-06d1-4d40-a16a-bfd50179d6ac")
        ];
        for (var index = 0; index < types.Length; index++)
        {
            var entry = data.AsSpan(1024 + index * 128, 128);
            var part = spec.Layout[index];
            if (new Guid(entry[..16]) != types[index] ||
                BinaryPrimitives.ReadInt64LittleEndian(entry[32..]) != part.Offset / 512 ||
                BinaryPrimitives.ReadInt64LittleEndian(entry[40..]) != (part.Offset + part.Size) / 512 - 1 ||
                (index == 3 && BinaryPrimitives.ReadUInt64LittleEndian(entry[48..]) != 0x8000000000000001))
                throw new InvalidDataException($"A partição GPT {index + 1} diverge do plano.");
        }
        if (data.AsSpan(1024 + 4 * 128).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("A tabela GPT contém entradas adicionais.");
    }

    private static async Task VerifyLegacyLayoutAsync(string emulator, string disk, DeploymentImageSpec spec, string run, bool requireRecoveryType = false)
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
