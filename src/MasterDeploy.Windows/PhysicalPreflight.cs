using System.Diagnostics;
using System.Text.RegularExpressions;
using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

public sealed record PhysicalPreflight(
    DateTimeOffset CapturedAt, DiskSnapshot Target, CriticalDiskObservation? CriticalDisks,
    StoragePathEvidence[] ProtectedPaths, StorageInterfaceEvidence Interface, TargetVolumeObservation Volumes,
    IReadOnlyList<string> IdentificationIssues)
{
    public const string WriteBlock =
        "A gravação está bloqueada. Ainda falta comprovar que as ferramentas mantêm o vínculo com o SSD durante toda a escrita.";
}

public static class PhysicalPreflightReader
{
    public static async Task<PhysicalPreflight> ReadAsync(DiskSnapshot selected, string isoPath,
        CancellationToken cancellationToken, bool checkRecovery = false)
    {
        var inventory = await new WindowsStorage().ReadAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        StoragePathEvidence[] paths =
        [
            StorageVolumes.Observe("Aplicativo", Environment.ProcessPath),
            StorageVolumes.Observe("Dados da aplicação", Path.Combine(profile, "MasterDeploy")),
            StorageVolumes.Observe("Temporários", Path.GetTempPath()),
            StorageVolumes.Observe("ISO selecionada", isoPath)
        ];
        if (checkRecovery)
            paths = [.. paths, await ObserveRecoveryAsync(inventory, cancellationToken).ConfigureAwait(false)];
        var device = StorageVolumes.ObserveInterface(selected);
        var volumes = StorageVolumes.ObserveTargetVolumes(selected, inventory);
        var issues = TargetProtection.FindIssues(selected, inventory, device, paths, volumes);
        return new(DateTimeOffset.UtcNow, selected, inventory.CriticalDisks, paths, device, volumes, issues);
    }

    private static async Task<StoragePathEvidence> ObserveRecoveryAsync(StorageObservation inventory, CancellationToken token)
    {
        const string role = "Recuperação da estação";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reagentc.exe"), "/info")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using var process = Process.Start(start) ?? throw new IOException("ReAgentC indisponível.");
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                var location = Regex.Matches(await output.ConfigureAwait(false), @"\\device\\harddisk(\d+)\\partition(\d+)\\",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (process.ExitCode == 0 && location.Count == 1 && int.TryParse(location[0].Groups[1].Value, out int disk) &&
                    int.TryParse(location[0].Groups[2].Value, out int partition) &&
                    inventory.Disks.Count(item => item.Number == disk && item.Partitions.Any(p => p.Number == partition)) == 1)
                    return new(role, [disk], null);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                }
                token.ThrowIfCancellationRequested();
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        return new(role, [], "O ReAgentC e o inventário não confirmaram a localização da recuperação ativa.");
    }
}
