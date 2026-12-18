using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DiscUtils;
using DiscUtils.Fat;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.StorageLab;

internal static partial class LabHost
{
    internal static async Task<string> RunAsync(string emulator, string iso, string artifacts, int? imageIndex = null,
        bool swapDuringApply = false, bool useWinPeImage = false, bool copyImage = false, CloneSource? clone = null, DeploymentImageSpec? legacy = null, bool useWhpx = false,
        AdaptationSource? adaptation = null, StockSeed? stock = null)
    {
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        iso = RequireLocalFile(iso, ".iso");
        legacy?.Validate();
        long capacity = legacy?.Geometry.Bytes ?? clone?.Bytes ?? LabGuest.DeployDiskBytes;
        var run = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(artifacts),
            $"run-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")).FullName;
        string PathInRun(string name) => Path.Combine(run, name);

        bool deploying = imageIndex.HasValue && clone is null;
        bool usesQcow = deploying || clone is not null;
        var targetName = usesQcow ? "target.qcow2" : "target.raw";
        var spareName = clone is null ? "spare.raw" : "spare.qcow2";
        string protectedDisk = PathInRun("protected.raw"), targetDisk = PathInRun(targetName), spareDisk = PathInRun(spareName);
        CreateDisk(protectedDisk, 1);
        if (adaptation is not null)
            await ImageToolAsync(emulator, ["create", "-f", "qcow2", "-F", "qcow2", "-b", adaptation.File,
                targetDisk, adaptation.Plan.WorkspaceBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        else if (stock?.BaseImage is { } stockBase)
            await ImageToolAsync(emulator, ["create", "-f", "qcow2", "-F", "qcow2", "-b", stockBase, targetDisk]);
        else if (usesQcow)
            await CreateDeployDiskAsync(emulator, targetDisk, capacity);
        else
            CreateDisk(targetDisk, 2);
        if (clone is null)
            CreateDisk(spareDisk, 3);
        else
            await CreateDeployDiskAsync(emulator, spareDisk, capacity);
        var diskFiles = new[] { protectedDisk, targetDisk, spareDisk };
        var before = diskFiles.Select(Hash).ToArray();
        string?[] expected = [.. before];
        expected[1] = usesQcow ? null : ExpectedTargetHash(targetDisk);
        if (copyImage)
            expected[1] = CreateCopyFixtures(run);
        var guestCommand = copyImage ? "guest-copy-swap" : useWinPeImage ? "guest-smoke"
            : deploying ? $"guest-deploy {imageIndex}" : "guest";
        if (clone is not null)
            guestCommand = $"{(clone.Swap ? "guest-clone-swap" : "guest-clone")} {capacity}";
        if (legacy is not null)
            guestCommand = $"guest-{(legacy.BootFirmware == Firmware.Uefi ? "uefi" : "legacy")} {legacy.ImageIndex} {capacity}";
        if (adaptation is not null)
            guestCommand = $"{(legacy!.BootFirmware == Firmware.Uefi ? "guest-adapt-uefi" : "guest-adapt")} {adaptation.Plan.Master.Bytes} {capacity}";
        if (stock?.BaseImage is not null)
            guestCommand = $"guest-stock {(legacy!.BootFirmware == Firmware.Uefi ? "uefi" : "legacy")} {capacity}";
        Program.BuildSeedIso(PathInRun("lab-control.iso"), guestCommand, copyImage,
            clone is null ? null : JsonSerializer.Serialize(clone.Ranges), stock?.Archive);
        var traceDisk = PathInRun("trace.raw");
        CreateTraceDisk(traceDisk);

        var startInfo = new ProcessStartInfo
        {
            FileName = emulator, WorkingDirectory = run, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string Media(string file, string id, bool readOnly, string format = "raw") =>
            $"if=none,format={format},id={id},file={file.Replace(",", ",,")},readonly={(readOnly ? "on" : "off")}";
        string[] arguments =
        [
            "-name", "Master Deploy Storage Lab", "-machine", "pc", "-accel", useWhpx ? "whpx" : "tcg,thread=multi", "-m", clone is { Swap: true } ? "2048" : "3072",
            "-smp", useWhpx ? "1" : "2", "-no-reboot", "-nic", "none", "-nodefaults", "-display", "none",
            "-device", "VGA", "-monitor", "none", "-qmp", "stdio", "-serial", "none",
            "-smbios", $"type=1,manufacturer={LabGuest.Manufacturer},product={LabGuest.Product}",
            "-drive", Media(iso, "windows", true), "-device", "ide-cd,bus=ide.1,unit=0,drive=windows,bootindex=0",
            "-drive", Media("lab-control.iso", "control", true), "-device", "ide-cd,bus=ide.1,unit=1,drive=control",
            "-drive", Media("protected.raw", "protected", false),
            "-device", $"ide-hd,bus=ide.0,unit=0,drive=protected,serial={LabGuest.ProtectedSerial}",
            "-drive", Media(targetName, "target", false, usesQcow ? "qcow2" : "raw"),
            "-drive", Media(spareName, "spare", false, clone is null ? "raw" : "qcow2"),
            "-device", "qemu-xhci,id=labusb",
            "-blockdev", "driver=raw,node-name=trace,file.driver=file,file.filename=trace.raw,file.locking=off",
            "-device", "usb-storage,bus=labusb.0,port=2,drive=trace,id=trace-usb,serial=MDLAB-TRACE,removable=on",
            "-device", $"usb-storage,bus=labusb.0,port=1,drive=target,id=original,serial={LabGuest.TargetSerial}"
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        if (clone is not null)
        {
            Console.WriteLine($"MD|planned-bytes|{clone.Ranges.Sum(range => range.Length)}");
            startInfo.ArgumentList.Add("-drive");
            startInfo.ArgumentList.Add(Media(clone.File, "image", true, "qcow2"));
            startInfo.ArgumentList.Add("-device");
            startInfo.ArgumentList.Add($"usb-storage,bus=labusb.0,port=3,drive=image,serial={LabGuest.CloneSourceSerial}");
        }

        Console.WriteLine($"Arquivos do laboratório: {run}");
        Console.WriteLine("MD|stage|Preparando ambiente virtual");
        var began = DateTimeOffset.Now;
        using var process = Process.Start(startInfo) ?? throw new IOException("Não foi possível iniciar a VM.");
        var stderr = process.StandardError.ReadToEndAsync();
        using var monitor = new Qmp(process);
        string? failure = null;
        bool swapRequested = false, guestPassed = false;
        try
        {
            await monitor.ConnectAsync();
            Task CaptureStatus() => monitor.ExecuteAsync("screendump", new { filename = "boot-status.ppm" });
            if (deploying && adaptation is null && stock?.BaseImage is null)
            {
                await WaitForGuestAsync(process, traceDisk, "DEPLOY:apply-start", TimeSpan.FromMinutes(12), CaptureStatus, artifacts);
                Console.WriteLine("O DISM iniciou a aplicação da imagem na VM.");
            }
            if ((clone is null && !deploying) || swapDuringApply || clone?.Swap == true)
            {
                if (!deploying)
                    await WaitForGuestAsync(process, traceDisk, "LAB:swap-requested", TimeSpan.FromMinutes(8), CaptureStatus, artifacts);
                else
                    await Task.Delay(TimeSpan.FromSeconds(12));
                if (ReadGuestLog(traceDisk).Contains("DEPLOY:apply-exit", StringComparison.Ordinal))
                    throw new IOException("O DISM encerrou antes da troca planejada.");
                swapRequested = true;
                Console.WriteLine("Trocando a unidade USB dentro da VM.");
                await SwapUsbAsync(monitor);
            }
            var completion = !deploying ? "LAB:pass" : swapDuringApply ? "DEPLOY:swap-stopped" : "DEPLOY:prepared";
            if (clone is not null)
                completion = clone.Swap ? "CLONE:swap-verified" : "CLONE:copied";
            var completionTimeout = adaptation is not null ? TimeSpan.FromMinutes(25)
                : clone is { Swap: false } ? TimeSpan.FromHours(1)
                : useWinPeImage ? TimeSpan.FromMinutes(20)
                : deploying && !swapDuringApply ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(2);
            await WaitForGuestAsync(process, traceDisk, completion, completionTimeout, CaptureStatus, artifacts);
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
        if (guestPassed && adaptation is not null)
        {
            try
            {
                await FinishAdaptationAsync(emulator, targetDisk, legacy!, run, adaptation);
            }
            catch (Exception error)
            {
                guestPassed = false;
                failure = error.Message;
            }
        }
        if (guestPassed && stock?.BaseImage is not null)
        {
            try
            {
                await FlattenStockAsync(emulator, targetDisk, capacity, run);
            }
            catch (Exception error)
            {
                guestPassed = false;
                failure = error.Message;
            }
        }
        var after = diskFiles.Select(Hash).ToArray();
        var reportDisks = diskFiles.Select((file, index) => new
        {
            File = Path.GetFileName(file), BeforeSha256 = before[index], AfterSha256 = after[index],
            ExpectedSha256 = expected[index], MatchesExpectation = expected[index] is null
                ? after[index] != before[index] : after[index] == expected[index]
        }).ToArray();
        bool? layoutVerified = null;
        if (guestPassed && legacy is not null)
        {
            try
            {
                if (legacy.BootFirmware == Firmware.Uefi)
                {
                    Console.WriteLine("MD|stage|Validando layout GPT");
                    await VerifyGptLayoutAsync(emulator, targetDisk, legacy, run);
                }
                else
                {
                    Console.WriteLine("MD|stage|Validando layout MBR e setores de boot");
                    await VerifyLegacyLayoutAsync(emulator, targetDisk, legacy, run);
                }
                layoutVerified = true;
            }
            catch (Exception error)
            {
                layoutVerified = false;
                failure = error.Message;
            }
        }
        bool? sectorsVerified = null;
        if (guestPassed && clone is not null)
        {
            try
            {
                Console.WriteLine("MD|stage|Verificando todos os setores do clone");
                await VerifyCloneAsync(emulator, targetDisk, clone, run);
                sectorsVerified = Hash(clone.File) == clone.Sha256;
                if (sectorsVerified == false)
                    failure = "A imagem de origem foi alterada durante o ensaio.";
            }
            catch (Exception error)
            {
                sectorsVerified = false;
                failure = error.Message;
            }
        }
        string[] markers = stock?.BaseImage is not null
            ? ["LAB:system-blocked", "DEPLOY:stock-staged", "DEPLOY:prepared"]
            : adaptation is not null
            ? ["LAB:system-blocked", "DEPLOY:adapt-layout-exit 0", "DEPLOY:bcdboot-exit 0", legacy?.BootFirmware == Firmware.Uefi ? "DEPLOY:bcd-exit 0" : "DEPLOY:bootsect-exit 0",
                "DEPLOY:recovery-exit 0", "DEPLOY:recovery-type-exit 0", "DEPLOY:prepared"]
            : legacy?.BootFirmware == Firmware.Uefi
                ? ["LAB:system-blocked", "DEPLOY:partitions-exit 0", "DEPLOY:apply-exit 0", "DEPLOY:bcdboot-exit 0",
                    "DEPLOY:bcd-exit 0", "DEPLOY:recovery-exit 0", "DEPLOY:recovery-type-exit 0", "DEPLOY:prepared"]
            : clone is null ? Evidence(deploying, swapDuringApply, copyImage)
            : clone.Swap ? ["LAB:system-blocked", "CLONE:prefix-written", "LAB:clone-interrupted-blocked",
                "LAB:replacement-blocked", "CLONE:swap-verified"]
            : ["LAB:system-blocked", "CLONE:copied"];
        bool success = guestPassed && layoutVerified != false && sectorsVerified != false && process.ExitCode == 0 && reportDisks.All(disk => disk.MatchesExpectation) &&
            (!useWinPeImage || guestLog.Contains("DEPLOY:target-path-exit 0", StringComparison.Ordinal)) &&
            (stock is null || guestLog.Contains("DEPLOY:stock-staged", StringComparison.Ordinal)) &&
            markers.All(token => guestLog.Contains(token, StringComparison.Ordinal));
        var report = new
        {
            StartedAt = began, FinishedAt = DateTimeOffset.Now,
            Mode = clone is not null ? (clone.Swap ? "clone-swap" : "clone") : copyImage ? "copy-swap" : useWinPeImage ? "smoke"
                : legacy is not null ? (legacy.BootFirmware == Firmware.Uefi ? "uefi" : "legacy") : deploying ? (swapDuringApply ? "deploy-swap" : "deploy") : "QEMU WinPE com imagens RAW descartáveis",
            VirtualBytes = usesQcow ? capacity : LabGuest.DiskBytes, LayoutVerified = layoutVerified,
            ImageIndex = imageIndex, IsoSha256 = legacy?.IsoSha256 ?? (deploying ? Hash(iso) : null),
            StockSha256 = legacy?.StockSha256, StockBaseSha256 = stock?.BaseSha256,
            GoldenSource = adaptation is null ? null : new { adaptation.Sha256, VirtualBytes = adaptation.Plan.Master.Bytes },
            Source = clone is null ? null : new
            {
                clone.File, clone.Sha256, SectorBytes = CloneSource.SectorBytes, VirtualBytes = clone.Bytes,
                BytesExpected = clone.Swap ? clone.FirstWriteBytes : clone.Ranges.Sum(range => range.Length),
                SectorsVerified = sectorsVerified
            },
            SwapRequested = swapRequested, GuestPassed = guestPassed, Success = success, Failure = failure,
            EmulatorExitCode = process.ExitCode, EmulatorError = errors, GuestLog = guestLog, Disks = reportDisks
        };
        var reportPath = PathInRun("relatorio.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Relatório: {reportPath}");
        if (!success)
            throw new InvalidOperationException(failure ?? "O relatório da VM não contém todas as evidências exigidas.");
        Console.WriteLine($"MD|result|{run}");
        return run;
    }

    private static string[] Evidence(bool deploying, bool swapping, bool copyImage) =>
        copyImage ? ["LAB:system-blocked", "LAB:image-verified", "LAB:image-interrupted-blocked", "LAB:replacement-blocked"]
        : !deploying ? ["LAB:system-blocked", "LAB:target-write-ok", "LAB:held-handle-blocked", "LAB:replacement-blocked"]
        : swapping ? ["LAB:system-blocked", "DEPLOY:partitions-exit 0", "DEPLOY:apply-start", "DEPLOY:target-lost",
            "LAB:replacement-blocked", "DEPLOY:swap-stopped"]
        : ["LAB:system-blocked", "DEPLOY:partitions-exit 0", "DEPLOY:apply-exit 0", "DEPLOY:bcdboot-exit 0",
            "DEPLOY:bootsect-exit 0", "DEPLOY:bcd-exit 0", "DEPLOY:prepared"];

    private static async Task SwapUsbAsync(Qmp monitor)
    {
        await monitor.ExecuteAsync("device_del", new { id = "original" });
        await monitor.WaitForEventAsync("DEVICE_DELETED", "original");
        await monitor.ExecuteAsync("device_add", new
        {
            driver = "usb-storage", bus = "labusb.0", port = "1", drive = "spare",
            id = "replacement", serial = LabGuest.SpareSerial
        });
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

    private static string CreateCopyFixtures(string folder)
    {
        static byte[] Image(byte marker)
        {
            var data = new byte[LabGuest.DiskBytes];
            data.AsSpan(512).Fill(marker);
            data[440] = marker;
            data[510] = 0x55;
            data[511] = 0xAA;
            return data;
        }

        byte[] first = Image(0xA1);
        byte[] second = Image(0xB2);
        File.WriteAllBytes(Path.Combine(folder, "FIRST.RAW"), first);
        File.WriteAllBytes(Path.Combine(folder, "SECOND.RAW"), second);
        second.AsSpan(0, LabGuest.ImageBlockBytes).CopyTo(first);
        return Convert.ToHexString(SHA256.HashData(first));
    }

    internal static FileStream OpenSequentialRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);

    private static string Hash(string path)
    {
        using var file = OpenSequentialRead(path);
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

    private static async Task WaitForGuestAsync(Process process, string path, string token, TimeSpan timeout, Func<Task>? captureStatus = null, string? operation = null)
    {
        var timer = Stopwatch.StartNew();
        var nextCapture = TimeSpan.FromSeconds(20);
        string? previousProgress = null;
        var nextSpaceCheck = TimeSpan.Zero;
        while (timer.Elapsed < timeout && !process.HasExited)
        {
            if (operation is not null && File.Exists(Path.Combine(operation, "cancel")))
                throw new OperationCanceledException("Operação cancelada pelo usuário.");
            if (operation is not null && timer.Elapsed >= nextSpaceCheck)
            {
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(operation))!).AvailableFreeSpace < (4L << 30))
                    throw new IOException("O volume de trabalho atingiu a reserva mínima de 4 GiB. A VM será encerrada.");
                nextSpaceCheck = timer.Elapsed + TimeSpan.FromSeconds(5);
            }
            string log = ReadGuestLog(path);
            var progress = log.Split('\n').LastOrDefault(line => line.StartsWith("DEPLOY:", StringComparison.Ordinal)
                || line.StartsWith("CLONE:", StringComparison.Ordinal));
            if (progress is not null && progress != previousProgress)
            {
                previousProgress = progress;
                Console.WriteLine($"MD|guest|{progress.Trim()}");
            }
            if (log.Contains(token, StringComparison.Ordinal))
                return;
            if (log.Contains("LAB:exit=", StringComparison.Ordinal))
            {
                const string errorPrefix = "LAB:error ";
                var failure = log.Split('\n').LastOrDefault(line => line.StartsWith(errorPrefix, StringComparison.Ordinal));
                throw new InvalidOperationException(failure is null
                    ? $"O processo na VM encerrou antes de {token}."
                    : failure[errorPrefix.Length..].TrimEnd());
            }
            if (captureStatus is not null && timer.Elapsed >= nextCapture)
            {
                await captureStatus();
                nextCapture += TimeSpan.FromSeconds(25);
            }
            await Task.Delay(750);
        }
        if (process.HasExited)
            throw new IOException($"A VM encerrou com código {process.ExitCode} enquanto aguardava {token}.");
        throw new TimeoutException($"Tempo limite da VM aguardando {token}.");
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
