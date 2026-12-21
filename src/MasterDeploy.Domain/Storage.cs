namespace MasterDeploy.Domain;

public sealed record PartitionSnapshot(int Number, long Offset, long Size, string Type, string? Letter, string? GptType = null);

public sealed record DiskSnapshot(
    int Number, string Model, long Size, string Bus, string? UniqueId, string? Serial, string? DevicePath,
    bool? IsBoot, bool? IsSystem, bool? IsOffline, bool? IsReadOnly, bool? IsClustered,
    string? Health, string? Status, string? Style, IReadOnlyList<PartitionSnapshot> Partitions,
    string? Manufacturer = null, int? LogicalSector = null, int? PhysicalSector = null, string? Transport = null)
{
    public string Capacity => $"{Size / 1_000_000_000d:N1} GB / {Size / (double)(1L << 30):N1} GiB";
}

public sealed record InventorySnapshot(long Revision, IReadOnlyList<DiskSnapshot> Disks);

public enum DiskSafety
{
    Protected, Incompatible, Offline, ReadOnly, Unidentified, Unstable, AvailableInSimulation, ReadOnlyInventory
}

public static class StoragePolicy
{
    public static DiskSafety Classify(DiskSnapshot disk, InventorySnapshot snapshot, bool simulation)
    {
        if (disk.IsSystem == true || disk.IsBoot == true || !Equal(disk.Bus, "USB"))
            return DiskSafety.Protected;
        if (disk.IsClustered == true || disk.Size <= 0)
            return DiskSafety.Incompatible;
        if (disk.IsOffline == true)
            return DiskSafety.Offline;
        if (disk.IsReadOnly == true)
            return DiskSafety.ReadOnly;
        if (disk.IsBoot is null || disk.IsSystem is null || disk.IsClustered is null ||
            disk.IsOffline is null || disk.IsReadOnly is null ||
            (simulation && (Missing(disk.UniqueId) || Missing(disk.Serial))) || Missing(disk.DevicePath) ||
            snapshot.Disks.Count(other => other.Number == disk.Number || SharesIdentifier(disk, other)) != 1)
            return DiskSafety.Unidentified;
        if (!Equal(disk.Health, "Healthy") || !Equal(disk.Status, "Online"))
            return DiskSafety.Unstable;
        return simulation ? DiskSafety.AvailableInSimulation : DiskSafety.ReadOnlyInventory;
    }

    public static bool SameDisk(DiskSnapshot left, DiskSnapshot right) =>
        !Missing(left.UniqueId) && !Missing(left.Serial) && !Missing(left.DevicePath) &&
        Equal(left.UniqueId, right.UniqueId) && Equal(left.Serial, right.Serial) &&
        Equal(left.DevicePath, right.DevicePath) && Equal(left.Bus, right.Bus) &&
        Equal(left.Model, right.Model) && left.Size == right.Size;

    // The Windows interface is a locator, not the identity of the physical medium.
    // Physical authorization additionally binds native identity on the persistent handle.
    public static bool SameInterfaceSnapshot(DiskSnapshot left, DiskSnapshot right) =>
        !Missing(left.DevicePath) && !Missing(right.DevicePath) &&
        Equal(left.DevicePath, right.DevicePath) && Equal(left.UniqueId, right.UniqueId) &&
        Equal(left.Serial, right.Serial) && Equal(left.Bus, right.Bus) && Equal(left.Model, right.Model) &&
        left.Size == right.Size && left.LogicalSector == right.LogicalSector && left.PhysicalSector == right.PhysicalSector;

    public static bool SharesIdentifier(DiskSnapshot left, DiskSnapshot right) =>
        Matches(left.UniqueId, right.UniqueId) || Matches(left.Serial, right.Serial) ||
        Matches(left.DevicePath, right.DevicePath);

    private static bool Matches(string? left, string? right) => !Missing(left) && Equal(left, right);

    private static bool Missing(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().All(character => character is '0' or '-' or ' ');

    private static bool Equal(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
