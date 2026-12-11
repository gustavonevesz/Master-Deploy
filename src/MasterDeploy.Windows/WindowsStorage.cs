using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

public sealed record PlugAndPlayObservation(string Name, string Service, string Class,
    int? ProblemCode, bool ReportedByDiskDrive);

public sealed record StoragePartitionMount(int DiskNumber, int PartitionNumber, string[] AccessPaths);

public sealed record StorageObservation(DiskSnapshot[] Disks, PlugAndPlayObservation[] PlugAndPlay, string[] Warnings,
    CriticalDiskObservation? CriticalDisks = null, StoragePartitionMount[]? PartitionMounts = null);

public sealed class WindowsStorage
{
    public async Task<StorageObservation> ReadAsync(CancellationToken cancellationToken)
    {
        using var resource = typeof(WindowsStorage).Assembly.GetManifestResourceStream("MasterDeploy.ReadStorage.ps1")
            ?? throw new InvalidOperationException("Consulta de armazenamento ausente.");
        using var reader = new StreamReader(resource);
        var script = await reader.ReadToEndAsync(cancellationToken);
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var startInfo = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            startInfo.ArgumentList.Add(argument);

        startInfo.Environment["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell)!, "Modules");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var process = Process.Start(startInfo) ?? throw new IOException("Não foi possível iniciar a consulta do Windows.");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, errors);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new TimeoutException("A consulta de armazenamento ultrapassou 20 segundos.");
        }

        var stderr = await errors;
        if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(stderr))
            throw new IOException($"A consulta do Windows falhou (código {process.ExitCode}). {stderr.Trim()}");

        return JsonSerializer.Deserialize<StorageObservation>(await output)
            ?? throw new InvalidDataException("O Windows retornou inventário vazio.");
    }
}

public sealed record DiagnosticFinding(string Observation, string? PossibleCause, string? Action);

public static class HardwareDiagnostics
{
    public static IReadOnlyList<DiagnosticFinding> Analyze(StorageObservation data)
    {
        var findings = new List<DiagnosticFinding>();
        findings.AddRange(data.Warnings.Select(warning =>
            new DiagnosticFinding(warning, "A fonte pode estar indisponível ou restrita.", "Verifique o acesso à fonte antes de interpretar ausências.")));
        foreach (var device in data.PlugAndPlay)
        {
            if (device.ProblemCode is > 0)
                findings.Add(new DiagnosticFinding($"{device.Name}: código PnP {device.ProblemCode}.",
                    "O dispositivo pode ter um problema de driver ou configuração.", "Confirme o código no Gerenciador de Dispositivos."));
            if (device.Class == "DiskDrive" && !device.ReportedByDiskDrive && !data.Warnings.Any(warning => warning.StartsWith("Win32_DiskDrive:", StringComparison.Ordinal)))
                findings.Add(new DiagnosticFinding($"{device.Name}: presente no PnP e sem correspondência em Win32_DiskDrive.",
                    "A interface pode ter enumerado sem disponibilizar o disco.", "Verifique a conexão, a alimentação e o adaptador."));
        }
        foreach (var disk in data.Disks)
        {
            if (disk.Bus != "USB" || disk.IsBoot == true || disk.IsSystem == true)
                continue;
            var observations = new List<string>();
            if (disk.Size == 0) observations.Add("capacidade zero");
            if (disk.IsOffline == true) observations.Add("offline");
            if (disk.IsReadOnly == true) observations.Add("somente leitura");
            if (disk.Partitions.Count == 0 && !data.Warnings.Any(warning => warning.StartsWith("Get-Partition:", StringComparison.Ordinal)))
                observations.Add("sem partições observadas");
            if (disk.Partitions.Count > 0 && disk.Partitions.All(part => part.Letter is null))
                observations.Add("sem letras de unidade");
            if (observations.Count > 0)
                findings.Add(new DiagnosticFinding($"Disco {disk.Number} ({disk.Model}): {string.Join(", ", observations)}.", null, null));
        }
        if (data.Disks.All(disk => disk.Bus != "USB") &&
            data.PlugAndPlay.Any(device => device.Service is "UASPStor" or "USBSTOR"))
        {
            findings.Add(new DiagnosticFinding("O Windows relatou uma interface de armazenamento USB e nenhum disco com barramento USB em Get-Disk.",
                "O adaptador pode ter enumerado sem um SSD acessível.", "Verifique conexão SATA, alimentação, adaptador e SSD."));
        }
        return findings;
    }
}
