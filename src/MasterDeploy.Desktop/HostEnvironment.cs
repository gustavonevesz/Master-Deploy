using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using MasterDeploy.Windows;

namespace MasterDeploy.Desktop;

internal static class HostEnvironment
{
    internal static string DataRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MasterDeploy");
    private static readonly Lazy<string> imageRoot = new(() => ReadImageRoot(DataRoot));
    internal static string ImageRoot => imageRoot.Value;

    internal static string ReadImageRoot(string dataRoot)
    {
        var settings = Path.Combine(dataRoot, "settings.json");
        if (!File.Exists(settings))
            return Path.Combine(dataRoot, "ImageRuns");
        using var json = JsonDocument.Parse(File.ReadAllText(settings));
        if (!json.RootElement.TryGetProperty("ImageDirectory", out var directory) || directory.ValueKind == JsonValueKind.Null)
            return Path.Combine(dataRoot, "ImageRuns");
        if (directory.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("ImageDirectory precisa ser um caminho local absoluto.");
        var path = directory.GetString()!;
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("ImageDirectory precisa ser um caminho local absoluto.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (path == Path.GetPathRoot(path) || !Directory.Exists(path))
            throw new IOException("Selecione uma pasta de imagens existente e dedicada, fora da raiz do volume.");
        for (DirectoryInfo? parent = new(path); parent is not null; parent = parent.Parent)
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("O diretório de imagens não pode usar redirecionamentos.");
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("O diretório de imagens exige um volume fixo NTFS.");
        return path;
    }

    internal static async Task ValidateImageVolumeAsync(CancellationToken token)
    {
        var root = ImageRoot;
        if (string.Equals(root, Path.Combine(DataRoot, "ImageRuns"), StringComparison.OrdinalIgnoreCase))
            return;
        var evidence = StorageVolumes.Observe("Armazenamento de imagens", root);
        var inventory = await new WindowsStorage().ReadAsync(token).ConfigureAwait(false);
        if (evidence.Issue is not null || evidence.Disks.Length == 0 || evidence.Disks.Any(number =>
                inventory.Disks.Count(disk => disk.Number == number && disk.Bus.ToUpperInvariant() is "SATA" or "NVME" or "RAID" or "SAS" or "ATA" or "SCSI") != 1))
            throw new IOException("O armazenamento de imagens precisa estar em disco local protegido, separado dos SSDs USB de destino.");
    }

    internal static void ValidateHost()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || RuntimeInformation.OSArchitecture != Architecture.X64 ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("O Master Deploy exige Windows 10 (2004 ou posterior) ou Windows 11 x64.");
    }

    internal static async Task<bool> SelectWhpxAsync(string qemu, IProgress<string> progress, CancellationToken token)
    {
        progress.Report($"Estação: Windows {Environment.OSVersion.Version.Build}, {Environment.ProcessorCount} processadores lógicos, " +
            $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30):N1} GiB de limite de memória do runtime. Verificando virtualização…");
        return await SelectAcceleratorAsync(HasWhpx(), (accelerator, ct) => ProbeAsync(qemu, accelerator, ct), progress, token).ConfigureAwait(false);
    }

    internal static async Task<bool> SelectAcceleratorAsync(bool whpxAvailable, Func<string, CancellationToken, Task<bool>> probe,
        IProgress<string> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (whpxAvailable && await probe("whpx", token).ConfigureAwait(false))
        {
            progress.Report("Virtualização WHPX disponível.");
            return true;
        }
        if (!await probe("tcg,thread=multi", token).ConfigureAwait(false))
            throw new IOException("O QEMU não conseguiu inicializar WHPX nem a emulação TCG. Confira os componentes e recursos da estação.");
        progress.Report("Usando QEMU TCG (emulação por software). A preparação poderá demorar mais.");
        return false;
    }

    private static bool HasWhpx()
    {
        try { return WHvGetCapability(0, out uint present, sizeof(uint), out uint written) == 0 && written == sizeof(uint) && present != 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    internal static async Task<bool> ProbeAsync(string qemu, string accelerator, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var info = new ProcessStartInfo(qemu) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(qemu)! };
        foreach (var argument in new[] { "-machine", "pc", "-accel", accelerator, "-m", "128", "-smp", "1", "-nodefaults",
            "-display", "none", "-nic", "none", "-S", "-qmp", "stdio" })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Não foi possível iniciar o QEMU.");
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            var greeting = await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (greeting is null || !greeting.Contains("\"QMP\"", StringComparison.Ordinal))
                return false;
            await process.StandardInput.WriteLineAsync("{\"execute\":\"qmp_capabilities\"}").ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            var answer = await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (answer is null || !answer.Contains("\"return\"", StringComparison.Ordinal))
                return false;
            await process.StandardInput.WriteLineAsync("{\"execute\":\"quit\"}").ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (IOException) when (!token.IsCancellationRequested) { return false; }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            await errors.ConfigureAwait(false);
        }
    }

    [DllImport("WinHvPlatform.dll")]
    private static extern int WHvGetCapability(int code, out uint value, uint size, out uint written);
}
