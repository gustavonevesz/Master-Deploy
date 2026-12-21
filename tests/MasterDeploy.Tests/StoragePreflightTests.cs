using MasterDeploy.Domain;
using MasterDeploy.Windows;

namespace MasterDeploy.Tests;

public sealed class StoragePreflightTests
{
    private static readonly DiskSnapshot Windows = new(4, "Sistema", 256L << 30, "NVMe", "sys", "serial1", "path1",
        true, true, false, false, false, "Healthy", "Online", "GPT", []);
    private static readonly DiskSnapshot External = new(0, "Externo", 128L << 30, "USB", "ext", "serial2", "path2",
        false, false, false, false, false, "Healthy", "Online", "GPT", []);

    [Fact]
    public void WindowsDiskIsProtectedRegardlessOfNumber()
    {
        var data = Observation(new(4, [], []), Windows, External);
        Assert.Equal(DiskSafety.Protected, StoragePreflight.Recheck(Windows, data).Safety);
        Assert.Equal(DiskSafety.ReadOnlyInventory, StoragePreflight.Recheck(External, data).Safety);
    }

    [Theory]
    [InlineData("SATA")]
    [InlineData("NVMe")]
    [InlineData("RAID")]
    public void InternalStorageRemainsProtectedEvenWithoutBootFlags(string bus)
    {
        var disk = External with { Bus = bus, LogicalSector = 512, PhysicalSector = 512 };
        Assert.Equal(DiskSafety.Protected, StoragePreflight.Assess(disk, Observation(new(4, [], []), Windows, disk)).Safety);
    }

    [Theory]
    [InlineData("BOT", 512, 512, DiskSafety.ReadOnlyInventory)]
    [InlineData("UASP", 512, 512, DiskSafety.ReadOnlyInventory)]
    [InlineData("UASP", 512, 4096, DiskSafety.Incompatible)]
    [InlineData("BOT", 4096, 4096, DiskSafety.Incompatible)]
    public void PhysicalGeometryIsReportedIndependentlyOfUsbTransport(string transport, int logical, int physical, DiskSafety expected)
    {
        var disk = External with { Transport = transport, LogicalSector = logical, PhysicalSector = physical };
        var assessment = StoragePreflight.Assess(disk, Observation(new(4, [], []), Windows, disk));
        Assert.Equal(expected, assessment.Safety);
        if (expected == DiskSafety.Incompatible)
            Assert.Contains($"{logical}/{physical}", Assert.Single(assessment.Reasons));
    }

    [Theory]
    [InlineData(16L << 30)]
    [InlineData(3L << 40)]
    public void DetectedCapacityOutsideTheCurrentLayoutIsExplicitlyIncompatible(long bytes)
    {
        var disk = External with { Size = bytes, LogicalSector = 512, PhysicalSector = 512 };
        var assessment = StoragePreflight.Assess(disk, Observation(new(4, [], []), Windows, disk));
        Assert.Equal(DiskSafety.Incompatible, assessment.Safety);
        Assert.Contains("capacidade", Assert.Single(assessment.Reasons));
    }

    [Fact]
    public void MissingBridgeAliasesPermitOnlyAnUnambiguousInterfaceForNativePreflight()
    {
        var disk = External with { UniqueId = null, Serial = "00000000", LogicalSector = 512, PhysicalSector = 512 };
        var inventory = Observation(new(4, [], []), Windows, disk);
        Assert.Equal(DiskSafety.ReadOnlyInventory, StoragePreflight.Recheck(disk, inventory).Safety);
        Assert.False(StoragePolicy.SameDisk(disk, disk));
        Assert.True(StoragePolicy.SameInterfaceSnapshot(disk, disk));
        Assert.False(StoragePolicy.SameInterfaceSnapshot(disk, disk with { Serial = "different" }));
        Assert.False(StoragePolicy.SameInterfaceSnapshot(disk, disk with { PhysicalSector = 4096 }));
        var duplicate = disk with { Number = 5 };
        Assert.Equal(DiskSafety.Unidentified, StoragePreflight.Assess(disk, Observation(new(4, [], []), Windows, disk, duplicate)).Safety);
        var collision = disk with { Serial = Windows.Serial };
        Assert.Equal(DiskSafety.Unidentified, StoragePreflight.Assess(collision, Observation(new(4, [], []), Windows, collision)).Safety);
        var protectedUsb = disk with { IsBoot = true };
        Assert.Equal(DiskSafety.Protected, StoragePreflight.Assess(protectedUsb, Observation(new(4, [], []), Windows, protectedUsb)).Safety);
    }

    [Fact]
    public void TargetProtectionAcceptsConsistentEvidenceWithWindowsOnAnotherDisk()
    {
        var data = Observation(new(4, [], []), Windows, External);
        var issues = TargetProtection.FindIssues(External, data, new(0, 0, null), [new("ISO selecionada", [4], null)], new([], null));
        Assert.Empty(issues);
    }

    [Fact]
    public void TargetProtectionFlagsSourceOnTargetAndUnresolvedVolumes()
    {
        var data = Observation(new(4, [], []), Windows, External);
        var issues = TargetProtection.FindIssues(External, data, new(0, 0, null),
            [new("ISO selecionada", [0, 4], null), new("Aplicativo", [7], null), new("Temporários", [], "Falha")],
            new([], null));
        Assert.Contains(issues, issue => issue.StartsWith("ISO selecionada:", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.StartsWith("Aplicativo:", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.StartsWith("Temporários:", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetProtectionRejectsRenumberedInterfaceAndChangedPartitions()
    {
        var changed = External with { Partitions = [new PartitionSnapshot(1, 1048576, 1048576, "NTFS", "E")] };
        var data = Observation(new(4, [], []), Windows, changed);
        var issues = TargetProtection.FindIssues(External, data, new(0, 1, null), [new("ISO selecionada", [4], null)],
            new([new(1, [0], null)], null));
        Assert.Contains(issues, issue => issue.Contains("interface", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Contains("partições", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetProtectionRejectsVolumeThatSpansTheProtectedDisk()
    {
        var target = External with { Partitions = [new PartitionSnapshot(1, 1048576, 1048576, "NTFS", null)] };
        var data = Observation(new(4, [], []), Windows, target);
        var issues = TargetProtection.FindIssues(target, data, new(0, 0, null), [new("ISO selecionada", [4], null)],
            new([new(1, [0, 4], null)], null));
        Assert.Contains(issues, value => value.StartsWith("Partição 1:", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetVolumeObservationRejectsDriveLetterWithoutVolumeGuid()
    {
        var target = External with { Partitions = [new PartitionSnapshot(1, 1048576, 1048576, "NTFS", "E")] };
        var data = Observation(new(4, [], []), Windows, target) with { PartitionMounts = [new(0, 1, [@"E:\"])] };
        var evidence = Assert.Single(StorageVolumes.ObserveTargetVolumes(target, data).Volumes);
        Assert.NotNull(evidence.Issue);
        Assert.Empty(evidence.Disks);
    }

    [Fact]
    public void UsbPagingDiskRemainsProtected()
    {
        var data = Observation(new(4, [0], []), Windows, External);
        Assert.Equal(DiskSafety.Protected, StoragePreflight.Recheck(External, data).Safety);
    }

    [Fact]
    public void MissingCriticalEvidencePreventsARecognizedResult()
    {
        var data = Observation(new(null, [], ["Falha de consulta."]), Windows, External);
        Assert.Equal(DiskSafety.Unidentified, StoragePreflight.Recheck(External, data).Safety);
    }

    [Fact]
    public void ReplacementInSameSlotIsRejected()
    {
        var replacement = External with { Serial = "serial3" };
        var data = Observation(new(4, [], []), Windows, replacement);
        Assert.Equal(DiskSafety.Unidentified, StoragePreflight.Recheck(External, data).Safety);
    }

    [Fact]
    public void DetachedTargetStaysStaleAfterReconnectionUntilNewPreflight()
    {
        var session = new StorageSession();
        var attached = Observation(new(4, [], []), Windows, External);
        var detached = Observation(new(4, [], []), Windows);
        var start = DateTimeOffset.UnixEpoch;
        session.Observe(attached, start);
        session.Preflight(External, attached, start, session.NotificationRevision);

        var removed = start.AddSeconds(1);
        session.Observe(detached, removed);
        Assert.Equal(PreflightValidity.Stale, session.LastPreflight!.Validity);
        Assert.Equal(removed, session.LastPreflight.InvalidatedAt);
        session.Observe(attached, start.AddSeconds(2));
        Assert.Equal(PreflightValidity.Stale, session.LastPreflight.Validity);
        Assert.Equal(new[] { "AusenteNaLeitura", "DetectadoNaLeitura" }, session.Changes.Select(change => change.Event));

        session.Preflight(External, attached, start.AddSeconds(3), session.NotificationRevision);
        Assert.Equal(PreflightValidity.Current, session.LastPreflight!.Validity);
        Assert.Null(session.LastPreflight.InvalidatedAt);
    }

    [Fact]
    public void ReplacementWithSameNumberInvalidatesAndRecordsTwoChanges()
    {
        var session = new StorageSession();
        var original = Observation(new(4, [], []), Windows, External);
        var replacement = External with { Model = "Outro SSD", Serial = "serial3" };
        session.Observe(original, DateTimeOffset.UnixEpoch);
        session.Preflight(External, original, DateTimeOffset.UnixEpoch, 0);
        session.Observe(Observation(new(4, [], []), Windows, replacement), DateTimeOffset.UnixEpoch.AddSeconds(1));

        Assert.Equal(PreflightValidity.Stale, session.LastPreflight!.Validity);
        Assert.Equal(new[] { External.Model, replacement.Model }, session.Changes.Select(change => change.Model));
        Assert.All(session.Changes, change => Assert.Equal(External.Number, change.DiskNumber));
    }

    [Fact]
    public void WindowsNotificationInvalidatesPreflightEvenBetweenIdenticalInventories()
    {
        var session = new StorageSession();
        var inventory = Observation(new(4, [], []), Windows, External);
        var start = DateTimeOffset.UnixEpoch;
        session.Preflight(External, inventory, start, 0);
        session.ObserveNotification(start.AddSeconds(1), arrival: false);
        session.ObserveNotification(start.AddSeconds(2), arrival: true);
        session.Observe(inventory, start.AddSeconds(3));
        Assert.Equal(PreflightValidity.Stale, session.LastPreflight!.Validity);

        session.Preflight(External, inventory, start.AddSeconds(3), startingRevision: 1);
        Assert.Equal(PreflightValidity.Unconfirmed, session.LastPreflight!.Validity);
        Assert.Equal(new[] { "InterfaceDeDiscoRemovida", "InterfaceDeDiscoChegou" }, session.Changes.Select(change => change.Event));
    }

    [Fact]
    public void InventoryFailureMakesOldPreflightStale()
    {
        var session = new StorageSession();
        var inventory = Observation(new(4, [], []), Windows, External);
        session.Preflight(External, inventory, DateTimeOffset.UnixEpoch, 0);
        session.ObserveFailure(DateTimeOffset.UnixEpoch.AddSeconds(1), null, "Timeout");
        Assert.Equal(PreflightValidity.Stale, session.LastPreflight!.Validity);
        Assert.Equal("FalhaDeLeitura", Assert.Single(session.Changes).Event);
    }

    private static StorageObservation Observation(CriticalDiskObservation critical, params DiskSnapshot[] disks) =>
        new(disks, [], [], critical);
}
