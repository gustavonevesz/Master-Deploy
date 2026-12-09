using System.Collections.ObjectModel;
using System.Security.Cryptography;

namespace MasterDeploy.Domain;

public enum DeploymentMode { Direct, Installer }
public enum Firmware { Uefi, Legacy }
public enum OperationStep { Preparing, Partitioning, Formatting, ApplyingImage, CopyingSetup, ConfiguringBoot, ConfiguringRecovery, Verifying }
public enum OperationState { Running, Completed, Cancelled, Failed, Interrupted, RequiresRecovery }

public sealed record SimulationImage(
    string Name, int WindowsVersion, string Edition, string Architecture,
    long ExpandedBytes, long MediaBytes, long InstallWimBytes, int Index = 1);

public sealed record PlannedPartition(string Role, string FileSystem, long Offset, long Size);
public sealed record OperationEvent(Guid Id, DateTimeOffset At, OperationState State, OperationStep? Step, string Detail);

public sealed class DeploymentPlan
{
    internal DeploymentPlan(DiskSnapshot disk, long revision, SimulationImage image, DeploymentMode mode,
        Firmware firmware, List<PlannedPartition> partitions, OperationStep[] steps, bool splitWim)
    {
        Disk = disk with { Partitions = Array.AsReadOnly(disk.Partitions.ToArray()) };
        InventoryRevision = revision;
        Image = image;
        Mode = mode;
        Firmware = firmware;
        Partitions = partitions.AsReadOnly();
        Steps = Array.AsReadOnly(steps);
        SplitWim = splitWim;
        Confirmation = $"SIMULAR {Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}";
    }

    public Guid Id { get; } = Guid.NewGuid();
    public DiskSnapshot Disk { get; }
    public long InventoryRevision { get; }
    public SimulationImage Image { get; }
    public DeploymentMode Mode { get; }
    public Firmware Firmware { get; }
    public ReadOnlyCollection<PlannedPartition> Partitions { get; }
    public ReadOnlyCollection<OperationStep> Steps { get; }
    public bool SplitWim { get; }
    public string Confirmation { get; }

    public bool MatchesConfirmation(string? input) =>
        string.Equals(input?.Trim(), Confirmation, StringComparison.OrdinalIgnoreCase);
}

public static class PartitionPlanner
{
    private const long MiB = 1L << 20;
    private const long GiB = 1L << 30;

    public static DeploymentPlan ForSimulation(DiskSnapshot disk, long revision, SimulationImage image,
        DeploymentMode mode, Firmware firmware)
    {
        if (!Enum.IsDefined(mode) || !Enum.IsDefined(firmware))
            throw new ArgumentException("Modalidade ou firmware desconhecido.");
        if (image.WindowsVersion is not (10 or 11) || image.Index <= 0 || image.Architecture != "x64" ||
            image.ExpandedBytes <= 0 || image.MediaBytes <= 0 || image.InstallWimBytes <= 0 ||
            image.InstallWimBytes > image.MediaBytes || string.IsNullOrWhiteSpace(image.Edition))
            throw new ArgumentException("Os metadados da edição simulada são inválidos.");
        if (image.WindowsVersion == 11 && firmware == Firmware.Legacy)
            throw new InvalidOperationException("O Windows 11 requer UEFI neste planejador.");
        if (firmware == Firmware.Legacy && disk.Size > 2_000 * GiB)
            throw new InvalidOperationException("A capacidade excede o limite conservador deste perfil MBR.");

        var partitions = new List<PlannedPartition>();
        var offset = MiB;
        var usableEnd = disk.Size >= 2 * MiB ? (disk.Size / MiB - 1) * MiB : MiB;
        void Add(string role, string fileSystem, long bytes)
        {
            if (bytes <= 0 || bytes > usableEnd - offset)
                throw new InvalidOperationException("Capacidade insuficiente para o layout.");
            partitions.Add(new PlannedPartition(role, fileSystem, offset, bytes));
            offset += bytes;
        }

        if (mode == DeploymentMode.Installer)
        {
            // This simulation profile targets the 32 GiB FAT32 formatting limit of older Windows tools.
            var capacity = firmware == Firmware.Uefi ? Math.Min(32 * GiB, usableEnd - offset) : usableEnd - offset;
            if (capacity < MiB || image.MediaBytes > capacity - MiB)
                throw new InvalidOperationException("A mídia excede a capacidade do perfil de partição.");
            Add("Instalador", firmware == Firmware.Uefi ? "FAT32" : "NTFS", capacity);
            return new DeploymentPlan(disk, revision, image, mode, firmware, partitions,
                [OperationStep.Preparing, OperationStep.Partitioning, OperationStep.Formatting,
                 OperationStep.CopyingSetup, OperationStep.ConfiguringBoot, OperationStep.Verifying],
                 firmware == Firmware.Uefi && image.InstallWimBytes >= 4 * GiB);
        }

        if (firmware == Firmware.Uefi)
        {
            Add("EFI", "FAT32", 300 * MiB);
            Add("MSR", "—", 16 * MiB);
        }
        else
        {
            Add("Sistema (ativa)", "NTFS", 550 * MiB);
        }
        var recovery = GiB;
        var availableWindows = usableEnd - offset - recovery;
        var minimumWindows = (image.WindowsVersion == 11 ? 64 : 32) * GiB;
        if (availableWindows < minimumWindows || image.ExpandedBytes > availableWindows - 8 * GiB)
            throw new InvalidOperationException("Espaço insuficiente para o Windows e a recuperação.");
        Add("Windows", "NTFS", availableWindows);
        Add("Recuperação", "NTFS", recovery);
        return new DeploymentPlan(disk, revision, image, mode, firmware, partitions,
            [OperationStep.Preparing, OperationStep.Partitioning, OperationStep.Formatting, OperationStep.ApplyingImage,
             OperationStep.ConfiguringBoot, OperationStep.ConfiguringRecovery, OperationStep.Verifying], false);
    }
}
