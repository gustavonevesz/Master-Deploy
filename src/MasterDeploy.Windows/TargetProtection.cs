using MasterDeploy.Domain;

namespace MasterDeploy.Windows;

public static class TargetProtection
{
    public static IReadOnlyList<string> FindIssues(DiskSnapshot selected, StorageObservation? inventory,
        StorageInterfaceEvidence? device, IReadOnlyList<StoragePathEvidence> paths, TargetVolumeObservation? volumes)
    {
        var issues = new List<string>();
        if (inventory is null)
            return ["Inventário de armazenamento indisponível."];

        var assessment = StoragePreflight.Recheck(selected, inventory);
        if (assessment.Safety != DiskSafety.ReadOnlyInventory)
            issues.AddRange(assessment.Reasons);

        if (device is null || device.Issue is not null ||
            device.ExpectedDisk != selected.Number || device.ObservedDisk != selected.Number)
            issues.Add(device?.Issue ?? "A interface do SSD não corresponde ao inventário.");

        if (inventory.Warnings.Any(warning => warning.StartsWith("Get-Partition:", StringComparison.Ordinal)))
            issues.Add("O inventário de partições está incompleto.");
        if (StoragePreflight.FindTarget(selected, inventory) is { } current &&
            (!string.Equals(current.Style, selected.Style, StringComparison.OrdinalIgnoreCase) ||
             !current.Partitions.OrderBy(partition => partition.Number)
                 .SequenceEqual(selected.Partitions.OrderBy(partition => partition.Number))))
            issues.Add("As partições do SSD mudaram desde a seleção.");

        if (paths.Count == 0)
            issues.Add("Os volumes que precisam ser protegidos não foram consultados.");
        foreach (var path in paths)
        {
            if (path.Issue is not null || path.Disks.Length == 0 ||
                path.Disks.Any(number => inventory.Disks.Count(disk => disk.Number == number) != 1))
                issues.Add($"{path.Role}: volume protegido indisponível ou inconclusivo.");
            else if (path.Disks.Contains(selected.Number))
                issues.Add($"{path.Role}: este volume está no SSD selecionado.");
        }

        if (volumes is null || volumes.Issue is not null)
            issues.Add(volumes?.Issue ?? "Os volumes do SSD selecionado não foram consultados.");
        else
        {
            var expected = selected.Partitions.Select(partition => partition.Number).Order();
            if (!expected.SequenceEqual(volumes.Volumes.Select(volume => volume.PartitionNumber).Order()))
                issues.Add("A consulta não confirmou a lista de volumes do SSD selecionado.");
            foreach (var volume in volumes.Volumes)
            {
                if (volume.Issue is not null || volume.Disks.Length != 1 || volume.Disks[0] != selected.Number)
                    issues.Add($"Partição {volume.PartitionNumber}: {volume.Issue ?? "o volume não corresponde ao SSD selecionado."}");
            }
        }
        return issues.AsReadOnly();
    }
}
