using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace MasterDeploy.StorageLab;

internal static partial class LabHost
{
    private static async Task CreateDeployDiskAsync(string emulator, string destination, long bytes)
    {
        var imageTool = RequireLocalFile(Path.Combine(Path.GetDirectoryName(emulator)!, "qemu-img.exe"), "qemu-img.exe");
        var start = new ProcessStartInfo(imageTool) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[] { "create", "-f", "qcow2", destination, bytes.ToString() })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar qemu-img.");
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException($"qemu-img encerrou com código {process.ExitCode}. {await stderr}");
    }

    internal static async Task BootAsync(string emulator, string run, bool useWhpx = false)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var reportPath = RequireLocalFile(Path.Combine(Path.GetFullPath(run), "relatorio.json"), ".json");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var data = report.RootElement;
        var mode = data.GetProperty("Mode").GetString();
        if (mode is not ("deploy" or "smoke" or "clone" or "legacy") || !data.GetProperty("Success").GetBoolean())
            throw new InvalidOperationException("O boot exige um ensaio smoke, deploy ou clone aprovado.");

        var target = RequireLocalFile(Path.Combine(Path.GetDirectoryName(reportPath)!, "target.qcow2"), ".qcow2");
        using var image = File.OpenRead(target);
        long capacity = data.TryGetProperty("VirtualBytes", out var size) ? size.GetInt64() : LabGuest.DeployDiskBytes;
        _ = MasterDeploy.Application.PhysicalPlan.PreviewLayout(capacity);
        var imageHash = VerifyBootImage(image, capacity);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk =>
                disk.GetProperty("File").GetString() == Path.GetFileName(target) &&
                disk.GetProperty("AfterSha256").GetString() == imageHash))
            throw new InvalidOperationException("O SHA-256 do disco virtual diverge do relatório do ensaio.");

        var accelerator = useWhpx ? "whpx" : "tcg,thread=multi";
        var evidence = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(reportPath)!,
            $"boot-{(useWhpx ? "whpx-" : "")}{Guid.NewGuid():N}"));
        var start = new ProcessStartInfo(emulator)
        {
            WorkingDirectory = evidence.FullName, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string[] arguments =
        [
            "-name", "Master Deploy Boot Lab", "-machine", "pc", "-accel", accelerator, "-m", "3072", "-smp", useWhpx ? "1" : "2",
            "-nic", "none", "-nodefaults", "-display", "none", "-device", "VGA", "-monitor", "none", "-qmp", "stdio",
            "-serial", "none", "-snapshot",
            "-drive", $"if=none,format=qcow2,id=boot,file={target.Replace(",", ",,")}",
            "-device", "ide-hd,bus=ide.0,unit=0,drive=boot,bootindex=0"
        ];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar a VM de boot.");
        var stderr = process.StandardError.ReadToEndAsync();
        using var monitor = new Qmp(process);
        Console.WriteLine($"Capturas de boot: {evidence.FullName}");
        try
        {
            await monitor.ConnectAsync();
            var frames = useWhpx ? 30 : mode == "smoke" ? 45 : 90;
            for (var frame = 1; frame <= frames; frame++)
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                await monitor.ExecuteAsync("screendump", new { filename = $"boot-{frame:D2}.ppm" });
                if (File.Exists(Path.Combine(evidence.FullName, "stop")))
                    break;
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    await monitor.ExecuteAsync("quit");
                    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await process.WaitForExitAsync(shutdown.Token);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        await process.WaitForExitAsync();
                    }
                }
            }
            await File.WriteAllTextAsync(Path.Combine(evidence.FullName, "qemu-stderr.log"), await stderr);
        }
    }

    private static string VerifyBootImage(FileStream image, long capacity)
    {
        // The lab creates a standalone QCOW2 v3 image with no backing file or external data file.
        Span<byte> header = stackalloc byte[104];
        image.ReadExactly(header);
        const ulong externalDataFile = 1UL << 2;
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x514649fb ||
            BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 3 ||
            BinaryPrimitives.ReadUInt64BigEndian(header[8..]) != 0 ||
            BinaryPrimitives.ReadUInt64BigEndian(header[24..]) != (ulong)capacity ||
            (BinaryPrimitives.ReadUInt64BigEndian(header[72..]) & externalDataFile) != 0)
            throw new IOException("O laboratório requer uma imagem QCOW2 autônoma com a capacidade prevista.");
        image.Position = 0;
        return Convert.ToHexString(SHA256.HashData(image));
    }
}
