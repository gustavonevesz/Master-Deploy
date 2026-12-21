using MasterDeploy.Domain;
using MasterDeploy.Application;

namespace MasterDeploy.Windows;

public sealed record CriticalDiskObservation(int? WindowsDisk, int[] PagingDisks, string[] Issues);

public sealed record TargetAssessment(int Number, DiskSafety Safety, IReadOnlyList<string> Reasons);

public static class StoragePreflight
{
    public static TargetAssessment Recheck(DiskSnapshot selected, StorageObservation data)
    {
        var disk = FindTarget(selected, data);
        if (disk is null)
        {
            return new TargetAssessment(selected.Number, DiskSafety.Unidentified,
                ["O disco não pôde ser reconhecido na nova leitura. Atualize o inventário e selecione o disco novamente."]);
        }

        return Assess(disk, data);
    }

    internal static DiskSnapshot? FindTarget(DiskSnapshot target, StorageObservation data)
    {
        var matches = data.Disks.Where(disk => StoragePolicy.SameInterfaceSnapshot(target, disk)).ToArray();
        return matches.Length == 1 && matches[0].Number == target.Number ? matches[0] : null;
    }

    public static TargetAssessment Assess(DiskSnapshot disk, StorageObservation data)
    {
        var reasons = new List<string>();
        if (!string.Equals(disk.Bus?.Trim(), "USB", StringComparison.OrdinalIgnoreCase))
            reasons.Add($"Barramento {disk.Bus}: dispositivo detectado, protegido da gravação física por não ser USB externo qualificado.");
        if (disk.IsBoot == true)
            reasons.Add("Disco marcado pelo Windows como disco de inicialização.");
        if (disk.IsSystem == true)
            reasons.Add("Disco marcado pelo Windows como disco de sistema.");
        if (data.CriticalDisks?.WindowsDisk == disk.Number)
            reasons.Add("A unidade do Windows em execução está neste disco.");
        if (data.CriticalDisks?.PagingDisks.Contains(disk.Number) == true)
            reasons.Add("O Windows informou arquivo de paginação neste disco.");
        if (reasons.Count > 0)
            return new TargetAssessment(disk.Number, DiskSafety.Protected, reasons);

        var baseSafety = StoragePolicy.Classify(disk, new InventorySnapshot(0, data.Disks), simulation: false);
        if (baseSafety != DiskSafety.ReadOnlyInventory)
        {
            var reason = baseSafety switch
            {
                DiskSafety.Offline => "O disco está offline.",
                DiskSafety.ReadOnly => "O dispositivo está marcado como somente leitura.",
                DiskSafety.Incompatible => "Capacidade inválida ou configuração de cluster.",
                DiskSafety.Unstable => "O estado operacional ou de saúde exige diagnóstico.",
                _ => "A identificação do Windows é incompleta ou ambígua; série/UniqueId da ponte não comprovam a mídia."
            };
            return new TargetAssessment(disk.Number, baseSafety, [reason]);
        }

        if (disk.LogicalSector is int logical && logical != 512 || disk.PhysicalSector is int physical && physical != 512)
            return new TargetAssessment(disk.Number, DiskSafety.Incompatible,
                [$"Geometria detectada {disk.LogicalSector?.ToString() ?? "?"}/{disk.PhysicalSector?.ToString() ?? "?"} bytes; o executor homologado exige 512/512."]);
        try { _ = PhysicalPlan.PreviewLayout(disk.Size); }
        catch (InvalidOperationException)
        {
            return new TargetAssessment(disk.Number, DiskSafety.Incompatible,
                ["A capacidade detectada está fora dos limites do layout homologado."]);
        }

        if (data.CriticalDisks is not { WindowsDisk: int windowsDisk } critical ||
            critical.Issues.Length != 0 ||
            data.Disks.Count(item => item.Number == windowsDisk && item.IsBoot == true) != 1 ||
            !data.Disks.Any(item => item.IsSystem == true))
        {
            return new TargetAssessment(disk.Number, DiskSafety.Unidentified,
                ["As fontes do Windows não confirmaram todos os discos críticos."]);
        }

        return new TargetAssessment(disk.Number, DiskSafety.ReadOnlyInventory,
            ["Interface USB reconhecida. Confirme a identidade nativa da mídia e o alinhamento antes da gravação."]);
    }
}
