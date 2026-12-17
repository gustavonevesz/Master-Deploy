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
        if (mode is not ("deploy" or "smoke" or "clone" or "legacy" or "uefi") || !data.GetProperty("Success").GetBoolean())
            throw new InvalidOperationException("O boot exige um ensaio smoke, deploy ou clone aprovado.");

        var target = RequireLocalFile(Path.Combine(Path.GetDirectoryName(reportPath)!, "target.qcow2"), ".qcow2");
        using var image = OpenSequentialRead(target);
        long capacity = data.TryGetProperty("VirtualBytes", out var size) ? size.GetInt64() : LabGuest.DeployDiskBytes;
        _ = MasterDeploy.Application.PhysicalPlan.PreviewLayout(capacity,
            mode == "uefi" ? MasterDeploy.Domain.Firmware.Uefi : MasterDeploy.Domain.Firmware.Legacy);
        var imageHash = VerifyBootImage(image, capacity);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk =>
                disk.GetProperty("File").GetString() == Path.GetFileName(target) &&
                disk.GetProperty("AfterSha256").GetString() == imageHash))
            throw new InvalidOperationException("O SHA-256 do disco virtual diverge do relatório do ensaio.");

        await CaptureBootAsync(emulator, target, "qcow2", run, mode, useWhpx);
    }

    internal static async Task BootSparseAsync(string emulator, string run, string manifest, string manifestHash, bool recovery = false)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var target = RequireLocalFile(Path.Combine(Path.GetFullPath(run), "target.raw"), ".raw");
        using var image = OpenSequentialRead(target);
        LabSparseClone.VerifyBootClone(image.SafeFileHandle, manifest, manifestHash);
        await CaptureBootAsync(emulator, target, "raw", run, recovery ? "winre" : "smart", useWhpx: true);
    }

    private static async Task CaptureBootAsync(string emulator, string target, string format, string run, string? mode, bool useWhpx)
    {
        var accelerator = useWhpx ? "whpx" : "tcg,thread=multi";
        bool uefi = mode == "uefi";
        // OVMF uses APIC. WHPX on Windows 10 can flood the PIC interrupt path.
        var machine = uefi ? (useWhpx ? "q35,pic=off" : "q35") : "pc";
        var evidence = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(run),
            $"boot-{(useWhpx ? "whpx-" : "")}{Guid.NewGuid():N}"));
        var start = new ProcessStartInfo(emulator)
        {
            WorkingDirectory = evidence.FullName, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string[] arguments =
        [
            "-name", "Master Deploy Boot Lab", "-machine", machine, "-accel", accelerator, "-m", "3072", "-smp", useWhpx ? "1" : "2",
            "-nic", "none", "-nodefaults", "-display", "none", "-device", "VGA", "-monitor", "none", "-qmp", "stdio",
            "-serial", "none", "-snapshot",
            "-drive", $"if=none,format={format},id=boot,file={target.Replace(",", ",,")}",
            "-device", "ide-hd,bus=ide.0,unit=0,drive=boot,bootindex=0"
        ];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (uefi)
        {
            var share = Path.Combine(Path.GetDirectoryName(emulator)!, "share");
            var firmware = RequireLocalFile(Path.Combine(share, "edk2-x86_64-code.fd"), ".fd");
            var template = RequireLocalFile(Path.Combine(share, "edk2-i386-vars.fd"), ".fd");
            var variables = Path.Combine(evidence.FullName, "uefi-vars.fd");
            File.Copy(template, variables);
            foreach (var argument in new[] { "-drive", $"if=pflash,unit=0,format=raw,readonly=on,file={firmware.Replace(",", ",,")}",
                "-drive", "if=pflash,unit=1,format=raw,file=uefi-vars.fd" })
                start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar a VM de boot.");
        var stderr = process.StandardError.ReadToEndAsync();
        using var monitor = new Qmp(process);
        Console.WriteLine($"Capturas de boot: {evidence.FullName}");
        try
        {
            await monitor.ConnectAsync();
            var frames = mode is "winre" or "uefi" ? 90 : useWhpx ? 30 : mode == "smoke" ? 45 : 90;
            var recoveryStep = 0;
            for (var frame = 1; frame <= frames; frame++)
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                await monitor.ExecuteAsync("screendump", new { filename = $"boot-{frame:D2}.ppm" });
                if (mode == "winre")
                    recoveryStep = await RunRecoveryStepAsync(monitor, evidence.FullName, recoveryStep);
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

    private static async Task<int> RunRecoveryStepAsync(Qmp monitor, string directory, int step)
    {
        string[] markers = ["open-console", "recovery-info", "recovery-next-boot", "reboot-guest"];
        if (step == 2 && File.Exists(Path.Combine(directory, "enable-recovery")))
        {
            File.Move(Path.Combine(directory, "enable-recovery"), Path.Combine(directory, "enable-recovery-sent"));
            await SendGuestCommandAsync(monitor, "reagentc /enable");
            Console.WriteLine("WinRE: enable-recovery");
            return step;
        }
        if (step >= markers.Length || !File.Exists(Path.Combine(directory, markers[step])))
            return step;

        if (step == 0)
            await SendGuestKeysAsync(monitor, "shift", "f10");
        else
        {
            string[] commands = ["reagentc /info", "reagentc /boottore", "shutdown /r /t 0"];
            await SendGuestCommandAsync(monitor, commands[step - 1]);
        }
        Console.WriteLine($"WinRE: {markers[step]}");
        return step + 1;
    }

    private static async Task SendGuestCommandAsync(Qmp monitor, string command)
    {
        foreach (char character in command)
            await SendGuestKeysAsync(monitor, character switch { ' ' => "spc", '/' => "kp_divide", _ => character.ToString() });
        await SendGuestKeysAsync(monitor, "ret");
    }

    private static async Task SendGuestKeysAsync(Qmp monitor, params string[] keys)
    {
        await monitor.ExecuteAsync("send-key", new Dictionary<string, object>
        {
            ["keys"] = keys.Select(key => new { type = "qcode", data = key }),
            ["hold-time"] = 45
        });
        await Task.Delay(90);
    }

    private static string VerifyBootImage(FileStream image, long capacity)
    {
        MasterDeploy.Application.DeploymentImageSpec.ValidateStandaloneImage(image, capacity);
        return Convert.ToHexString(SHA256.HashData(image));
    }
}
