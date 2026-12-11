using System.Buffers.Binary;
using MasterDeploy.Application;

namespace MasterDeploy.StorageLab;

internal static partial class LabHost
{
    internal static async Task MaterializeRawAsync(string emulator, string run)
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
        using var locked = File.OpenRead(source);
        long bytes = data.GetProperty("VirtualBytes").GetInt64();
        _ = PhysicalPlan.PreviewLayout(bytes);
        var hash = VerifyBootImage(locked, bytes);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk => disk.GetProperty("File").GetString() == "target.qcow2" &&
            disk.GetProperty("AfterSha256").GetString() == hash))
            throw new InvalidDataException("A imagem preparada diverge do SHA-256 registrado.");

        string destination = Path.Combine(run, "sectors.raw");
        string seal = Path.Combine(run, "sectors.json");
        var destinationDrive = new DriveInfo(Path.GetPathRoot(run)!);
        if (File.Exists(destination) || File.Exists(seal) || !string.Equals(destinationDrive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("A exportação esparsa exige uma nova origem RAW em NTFS local.");
        using var map = System.Text.Json.JsonDocument.Parse(await ImageToolAsync(emulator, ["map", "-f", "qcow2", "--output=json", source]));
        long estimate = map.RootElement.EnumerateArray().Where(range => !range.GetProperty("zero").GetBoolean())
            .Sum(range => range.GetProperty("length").GetInt64());
        if (destinationDrive.AvailableFreeSpace < checked(estimate + (4L << 30)))
            throw new IOException("Espaço temporário insuficiente para exportar os setores.");
        try
        {
            await ImageToolAsync(emulator, ["convert", "-f", "qcow2", "-O", "raw", "-S", "4k", source, destination]);
            using var raw = File.OpenRead(destination);
            if (raw.Length != bytes)
                throw new InvalidDataException("O RAW exportado tem capacidade diferente da validada.");
            await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "raw", source, destination]);
            var metadata = new SectorImageSeal(raw.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)),
                hash, data.GetProperty("IsoSha256").GetString()!, data.GetProperty("ImageIndex").GetInt32(), "raw");
            await File.WriteAllTextAsync(seal, System.Text.Json.JsonSerializer.Serialize(metadata));
            Console.WriteLine($"MD|raw|{destination}");
        }
        catch
        {
            File.Delete(seal);
            File.Delete(destination);
            throw;
        }
    }

    private static async Task VerifyLegacyLayoutAsync(string emulator, string disk, LegacyImageSpec spec, string run)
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
