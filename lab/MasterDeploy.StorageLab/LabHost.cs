using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DiscUtils;
using DiscUtils.Fat;

namespace MasterDeploy.StorageLab;

internal static class LabHost
{
    internal static async Task RunAsync(string emulator, string iso, string artifacts)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        iso = RequireLocalFile(iso, ".iso");
        var run = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(artifacts),
            $"run-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")).FullName;
        string PathInRun(string name) => Path.Combine(run, name);

        string protectedDisk = PathInRun("protected.raw"), targetDisk = PathInRun("target.raw"), spareDisk = PathInRun("spare.raw");
        CreateDisk(protectedDisk, 1);
        CreateDisk(targetDisk, 2);
        CreateDisk(spareDisk, 3);
        var diskFiles = new[] { protectedDisk, targetDisk, spareDisk };
        var before = diskFiles.Select(Hash).ToArray();
        var expected = before.ToArray();
        expected[1] = ExpectedTargetHash(targetDisk);
        Program.BuildSeedIso(PathInRun("lab-control.iso"));
        var traceDisk = PathInRun("trace.raw");
        CreateTraceDisk(traceDisk);

        var startInfo = new ProcessStartInfo
        {
            FileName = emulator, WorkingDirectory = run, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string Media(string file, string id, bool readOnly) =>
            $"if=none,format=raw,id={id},file={file.Replace(",", ",,")},readonly={(readOnly ? "on" : "off")}";
        foreach (var argument in new[]
        {
            "-name", "Master Deploy Storage Lab", "-machine", "pc", "-accel", "tcg,thread=multi", "-m", "3072",
            "-smp", "2", "-no-reboot", "-nic", "none", "-nodefaults", "-display", "none",
            "-device", "VGA", "-monitor", "none", "-qmp", "stdio", "-serial", "none",
            "-smbios", $"type=1,manufacturer={LabGuest.Manufacturer},product={LabGuest.Product}",
            "-drive", Media(iso, "windows", true), "-device", "ide-cd,bus=ide.1,unit=0,drive=windows,bootindex=0",
            "-drive", Media("lab-control.iso", "control", true), "-device", "ide-cd,bus=ide.1,unit=1,drive=control",
            "-drive", Media("protected.raw", "protected", false),
            "-device", $"ide-hd,bus=ide.0,unit=0,drive=protected,serial={LabGuest.ProtectedSerial}",
            "-drive", Media("target.raw", "target", false),
            "-drive", Media("spare.raw", "spare", false),
            "-device", "qemu-xhci,id=labusb",
            "-blockdev", "driver=raw,node-name=trace,file.driver=file,file.filename=trace.raw,file.locking=off",
            "-device", "usb-storage,bus=labusb.0,port=2,drive=trace,id=trace-usb,serial=MDLAB-TRACE,removable=on",
            "-device", $"usb-storage,bus=labusb.0,port=1,drive=target,id=original,serial={LabGuest.TargetSerial}"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        Console.WriteLine($"Arquivos do laboratório: {run}");
        var began = DateTimeOffset.Now;
        using var process = Process.Start(startInfo) ?? throw new IOException("Não foi possível iniciar a VM.");
        var stderr = process.StandardError.ReadToEndAsync();
        using var monitor = new Qmp(process);
        string? failure = null;
        bool swapRequested = false, guestPassed = false;
        try
        {
            await monitor.ConnectAsync();
            await WaitForGuestAsync(process, traceDisk, "LAB:swap-requested", TimeSpan.FromMinutes(5), async () =>
                await monitor.ExecuteAsync("screendump", new { filename = "boot-status.ppm" }));
            swapRequested = true;
            Console.WriteLine("O alvo de laboratório foi gravado. Trocando a unidade USB dentro da VM.");
            await monitor.ExecuteAsync("device_del", new { id = "original" });
            await monitor.WaitForEventAsync("DEVICE_DELETED", "original");
            await monitor.ExecuteAsync("device_add", new
            {
                driver = "usb-storage", bus = "labusb.0", port = "1", drive = "spare",
                id = "replacement", serial = LabGuest.SpareSerial
            });
            await WaitForGuestAsync(process, traceDisk, "LAB:pass", TimeSpan.FromSeconds(70));
            guestPassed = true;
        }
        catch (Exception error)
        {
            failure = error.Message;
            if (!process.HasExited)
            {
                try { await monitor.ExecuteAsync("screendump", new { filename = "guest.ppm" }); }
                catch (Exception diagnosticError) { Console.Error.WriteLine(diagnosticError.Message); }
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                try { await monitor.ExecuteAsync("quit"); }
                catch (Exception stopError) { Console.Error.WriteLine(stopError.Message); }
            }

            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(shutdown.Token); }
            catch (OperationCanceledException) when (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
        }

        var guestLog = ReadGuestLog(traceDisk);
        await File.WriteAllTextAsync(PathInRun("guest.log"), guestLog);
        await File.WriteAllTextAsync(PathInRun("guest-stderr.log"), ReadGuestLog(traceDisk, "GUEST.LOG.ERR"));
        var errors = await stderr;
        await File.WriteAllTextAsync(PathInRun("qemu-stderr.log"), errors);
        var after = diskFiles.Select(Hash).ToArray();
        var reportDisks = diskFiles.Select((file, index) => new
        {
            File = Path.GetFileName(file), BeforeSha256 = before[index], AfterSha256 = after[index],
            ExpectedSha256 = expected[index], MatchesExpectation = after[index] == expected[index]
        }).ToArray();
        bool success = guestPassed && reportDisks.All(disk => disk.MatchesExpectation) &&
            new[] { "LAB:system-blocked", "LAB:target-write-ok", "LAB:held-handle-blocked", "LAB:replacement-blocked" }
                .All(token => guestLog.Contains(token, StringComparison.Ordinal));
        var report = new
        {
            StartedAt = began, FinishedAt = DateTimeOffset.Now, Mode = "QEMU WinPE com imagens RAW descartáveis",
            SwapRequested = swapRequested, GuestPassed = guestPassed, Success = success, Failure = failure,
            EmulatorError = errors, GuestLog = guestLog, Disks = reportDisks
        };
        var reportPath = PathInRun("relatorio.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Relatório: {reportPath}");
        if (!success)
            throw new InvalidOperationException(failure ?? "O relatório da VM não contém todas as evidências exigidas.");
    }

    private static string RequireLocalFile(string value, string expected)
    {
        if (!Path.IsPathFullyQualified(value))
            throw new ArgumentException("Use o caminho absoluto para o executável ou a ISO.");
        var file = new FileInfo(value);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            !file.Name.EndsWith(expected, StringComparison.OrdinalIgnoreCase) ||
            file.FullName.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("O laboratório aceita somente arquivos locais da extensão e formato previstos.");
        return file.FullName;
    }

    private static void CreateDisk(string path, byte canary)
    {
        using var disk = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        disk.SetLength(LabGuest.DiskBytes);
        disk.Position = 440;
        disk.WriteByte(canary);
        disk.Position = 510;
        disk.WriteByte(0x55);
        disk.WriteByte(0xAA);
        disk.Position = 8192;
        disk.WriteByte(canary);
    }

    private static string ExpectedTargetHash(string path)
    {
        byte[] expected = File.ReadAllBytes(path);
        LabGuest.Marker.CopyTo(expected.AsSpan(LabGuest.MarkerOffset));
        return Convert.ToHexString(SHA256.HashData(expected));
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void CreateTraceDisk(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        const int bytes = 64 * 1024 * 1024;
        stream.SetLength(bytes);
        using var fat = FatFileSystem.FormatPartition(stream, "MDLABTRACE", Geometry.FromCapacity(bytes), 0, bytes / 512, 1);
        using var marker = fat.OpenFile("TRACE.TAG", FileMode.CreateNew, FileAccess.Write);
        marker.Write("Master Deploy QEMU lab log"u8);
    }

    private static string ReadGuestLog(string path, string name = "GUEST.LOG")
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var fat = new FatFileSystem(stream);
            if (!fat.FileExists(name))
                return "";
            using var content = fat.OpenFile(name, FileMode.Open, FileAccess.Read);
            using var reader = new StreamReader(content);
            return reader.ReadToEnd().Replace("\0", "");
        }
        catch (IOException) { return ""; }
        catch (InvalidDataException) { return ""; }
    }

    private static async Task WaitForGuestAsync(Process process, string path, string token, TimeSpan timeout, Func<Task>? captureStatus = null)
    {
        var timer = Stopwatch.StartNew();
        var nextCapture = TimeSpan.FromSeconds(20);
        while (timer.Elapsed < timeout && !process.HasExited)
        {
            string log = ReadGuestLog(path);
            if (log.Contains(token, StringComparison.Ordinal))
                return;
            if (log.Contains("LAB:exit=", StringComparison.Ordinal))
                throw new InvalidOperationException($"O processo na VM encerrou antes de {token}.");
            if (captureStatus is not null && timer.Elapsed >= nextCapture)
            {
                await captureStatus();
                nextCapture += TimeSpan.FromSeconds(25);
            }
            await Task.Delay(750);
        }
        throw new TimeoutException($"Tempo limite ou encerramento da VM aguardando {token}.");
    }

    private sealed class Qmp(Process process) : IDisposable
    {
        private readonly List<(string Name, string? Device)> events = new();
        private readonly CancellationTokenSource disposed = new();

        public async Task ConnectAsync()
        {
            using var timeout = Timeout();
            var message = await ReadAsync(timeout.Token);
            if (!message.TryGetProperty("QMP", out _))
                throw new IOException("Saudação do monitor QMP inválida.");
            await ExecuteAsync("qmp_capabilities");
        }

        public async Task ExecuteAsync(string command, object? arguments = null)
        {
            using var timeout = Timeout();
            var request = arguments is null ? JsonSerializer.Serialize(new { execute = command })
                : JsonSerializer.Serialize(new { execute = command, arguments });
            await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
            while (true)
            {
                var response = await ReadAsync(timeout.Token);
                if (response.TryGetProperty("return", out _))
                    return;
                if (response.TryGetProperty("error", out var error))
                    throw new IOException($"{command}: {error.GetProperty("desc").GetString()}");
            }
        }

        public async Task WaitForEventAsync(string name, string device)
        {
            using var timeout = Timeout();
            while (!events.Remove((name, device)))
                await ReadAsync(timeout.Token);
        }

        private async Task<JsonElement> ReadAsync(CancellationToken cancellationToken)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken)
                ?? throw new IOException("O monitor QMP foi encerrado.");
            using var json = JsonDocument.Parse(line);
            var result = json.RootElement.Clone();
            if (result.TryGetProperty("event", out var name))
            {
                string? device = result.TryGetProperty("data", out var data) && data.TryGetProperty("device", out var value)
                    ? value.GetString() : null;
                events.Add((name.GetString()!, device));
            }
            return result;
        }

        private CancellationTokenSource Timeout()
        {
            var timeout = CancellationTokenSource.CreateLinkedTokenSource(disposed.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            return timeout;
        }

        public void Dispose() => disposed.Dispose();
    }
}
