using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.StorageLab;

internal sealed record ImageRange(long Start, long Length);
internal sealed record CloneSource(string File, string Sha256, bool Swap, ImageRange[] Ranges, long Bytes)
{
    internal const int SectorBytes = 512;
    internal long FirstWriteBytes => Math.Min(Ranges[0].Length, LabGuest.ImageBlockBytes);
}

internal static partial class LabHost
{
    internal static async Task<string> RunCloneAsync(string emulator, string iso, string artifacts, string deployment, bool swap, bool useWhpx = false)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var reportPath = RequireLocalFile(Path.Combine(Path.GetFullPath(deployment), "relatorio.json"), ".json");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var data = report.RootElement;
        if (data.GetProperty("Mode").GetString() is not ("deploy" or "legacy") || !data.GetProperty("Success").GetBoolean())
            throw new InvalidOperationException("A transferência exige um ensaio de implantação Windows aprovado.");
        var file = RequireLocalFile(Path.Combine(Path.GetDirectoryName(reportPath)!, "target.qcow2"), ".qcow2");
        using var stream = OpenSequentialRead(file);
        long capacity = data.TryGetProperty("VirtualBytes", out var size) ? size.GetInt64() : LabGuest.DeployDiskBytes;
        _ = MasterDeploy.Application.PhysicalPlan.PreviewLayout(capacity);
        var hash = VerifyBootImage(stream, capacity);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk => disk.GetProperty("File").GetString() == "target.qcow2" &&
            disk.GetProperty("AfterSha256").GetString() == hash))
            throw new InvalidDataException("A imagem de origem diverge do SHA-256 do ensaio de implantação.");

        using var map = JsonDocument.Parse(await ImageToolAsync(emulator, ["map", "-f", "qcow2", "--output=json", file]));
        var ranges = new List<ImageRange>();
        long end = 0;
        foreach (var entry in map.RootElement.EnumerateArray())
        {
            long start = entry.GetProperty("start").GetInt64(), length = entry.GetProperty("length").GetInt64();
            if (start != end || length <= 0 || length > capacity - end || length % CloneSource.SectorBytes != 0)
                throw new InvalidDataException("O mapa da imagem não descreve uma sequência de setores válida.");
            end += length;
            if (entry.GetProperty("zero").GetBoolean())
                continue;
            if (ranges.Count != 0 && ranges[^1].Start + ranges[^1].Length == start)
                ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + length };
            else
                ranges.Add(new(start, length));
        }
        if (end != capacity || ranges.Count == 0 || ranges[0].Start != 0)
            throw new InvalidDataException("A imagem não tem mapa completo ou setor inicial com dados.");
        return await RunAsync(emulator, iso, artifacts, imageIndex: data.GetProperty("ImageIndex").GetInt32(),
            clone: new(file, hash, swap, ranges.ToArray(), capacity), useWhpx: useWhpx);
    }

    private static async Task VerifyCloneAsync(string emulator, string target, CloneSource source, string run)
    {
        string file = source.File;
        if (source.Swap)
        {
            // Build the expected interrupted state independently: first block, followed by zeros.
            var prefix = Path.Combine(run, "expected-prefix.raw");
            file = Path.Combine(run, "expected-partial.qcow2");
            await ImageToolAsync(emulator, ["dd", "-f", "qcow2", "-O", "raw", $"bs={source.FirstWriteBytes}",
                "count=1", $"if={source.File}", $"of={prefix}"]);
            if (new FileInfo(prefix).Length != source.FirstWriteBytes)
                throw new IOException("O prefixo esperado da imagem tem tamanho incorreto.");
            await ImageToolAsync(emulator, ["convert", "-f", "raw", "-O", "qcow2", prefix, file]);
            await ImageToolAsync(emulator, ["resize", "-f", "qcow2", file, source.Bytes.ToString()]);
        }
        await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "qcow2", file, target]);
    }

    private static async Task<string> ImageToolAsync(string emulator, string[] arguments)
    {
        var tool = RequireLocalFile(Path.Combine(Path.GetDirectoryName(emulator)!, "qemu-img.exe"), "qemu-img.exe");
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar qemu-img.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException($"qemu-img {arguments[0]} encerrou com código {process.ExitCode}. {await output} {await errors}");
        return await output;
    }
}

internal static partial class LabGuest
{
    internal const string CloneSourceSerial = "MDLAB-IMAGE";

    internal static int TransferPreparedImage(bool swap, long capacity = DeployDiskBytes)
    {
        StartGuest();
        var root = Environment.GetEnvironmentVariable("MDLAB_SOURCE") + @"\";
        var ranges = JsonSerializer.Deserialize<ImageRange[]>(File.ReadAllText(Path.Combine(root, "EXTENTS.TXT")))
            ?? throw new InvalidDataException("Mapa da imagem indisponível.");
        if (ranges.Length == 0 || ranges[0].Start != 0 || ranges[0].Length <= 0 ||
            ranges[0].Length % CloneSource.SectorBytes != 0)
            throw new InvalidDataException("Prefixo inválido no mapa da imagem.");
        var system = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        var source = Find(CloneSourceSerial, TimeSpan.FromSeconds(30));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        if (source.Bytes != capacity || source.Bus != UsbBus || source.Number == target.Number)
            throw new IOException("A mídia de origem não corresponde ao disco virtual do ensaio.");
        CheckBlocked("system", () =>
        {
            using var forbidden = OpenForWrite(system, system.Number, capacity);
        });
        using var reader = Open(source.Number, GenericRead);
        using var writer = OpenForWrite(target, target.Number, capacity);
        var timer = Stopwatch.StartNew();
        WriteLog("CLONE:started");

        if (swap)
        {
            var size = checked((int)Math.Min(ranges[0].Length, ImageBlockBytes));
            byte[] prefix = new byte[size];
            TransferBlock(reader, source, writer, target, 0, prefix, size);
            FlushImage(writer);
            WriteLog($"CLONE:prefix-written bytes={size}");
            WriteLog("LAB:swap-requested");
            var spare = Find(SpareSerial, TimeSpan.FromSeconds(90));
            CheckBlocked("clone-interrupted", () =>
            {
                PositionImage(writer, target, size, capacity);
                WriteImageBlock(writer, prefix, size);
            });
            CheckBlocked("replacement", () =>
            {
                using var rejected = OpenForWrite(target, spare.Number, capacity);
            });
            if (spare.Number != target.Number)
                throw new IOException("O substituto precisa reutilizar o número original neste cenário.");
            WriteLog($"CLONE:swap-verified disk={spare.Number}");
            return 0;
        }

        byte[] buffer = new byte[ImageBlockBytes];
        long previousEnd = 0, written = 0, nextProgress = 1L << 30;
        foreach (var range in ranges)
        {
            if (range.Start < previousEnd || range.Start % CloneSource.SectorBytes != 0 ||
                range.Length <= 0 || range.Length % CloneSource.SectorBytes != 0 ||
                range.Start > capacity || range.Length > capacity - range.Start)
                throw new InvalidDataException("O mapa contém um intervalo de setores inválido.");
            previousEnd = range.Start + range.Length;
            for (long offset = range.Start; offset < previousEnd;)
            {
                var count = (int)Math.Min(buffer.Length, previousEnd - offset);
                TransferBlock(reader, source, writer, target, offset, buffer, count);
                offset += count;
                written += count;
                if (written >= nextProgress)
                {
                    WriteLog($"CLONE:progress bytes={written}");
                    nextProgress += 1L << 30;
                }
            }
        }
        FlushImage(writer);
        WriteLog($"CLONE:copied bytes={written} elapsed-ms={timer.ElapsedMilliseconds}");
        return 0;
    }

    private static void TransferBlock(SafeFileHandle reader, DiskIdentity source, SafeFileHandle writer,
        DiskIdentity target, long offset, byte[] buffer, int count)
    {
        RequireIdentity(reader, source, source.Number);
        if (!SetFilePointerEx(reader, offset, out _, 0) || !ReadFile(reader, buffer, count, out int got, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao ler os setores de origem.");
        if (got != count)
            throw new IOException("A leitura dos setores retornou um bloco incompleto.");
        PositionImage(writer, target, offset, source.Bytes);
        WriteImageBlock(writer, buffer, count);
    }
}
