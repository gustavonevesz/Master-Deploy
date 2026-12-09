using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.Tests;

public sealed class SafetyTests
{
    private const long GiB = 1L << 30;
    internal static readonly DiskSnapshot Usb = new(6, "SSD A", 128 * GiB, "USB", "id-a", "serial-a", "path-a",
        false, false, false, false, false, "Healthy", "Online", "GPT", []);
    internal static readonly DiskSnapshot Other = Usb with
    {
        Number = 2, Model = "SSD B", UniqueId = "id-b", Serial = "serial-b", DevicePath = "path-b", Size = 256 * GiB
    };
    internal static readonly SimulationImage Image = new("Fixture Windows 11 Pro", 11, "Pro", "x64", 25 * GiB, 6 * GiB, 5 * GiB);

    [Theory]
    [InlineData("internal", DiskSafety.Protected)]
    [InlineData("boot", DiskSafety.Protected)]
    [InlineData("system", DiskSafety.Protected)]
    [InlineData("offline", DiskSafety.Offline)]
    [InlineData("read-only", DiskSafety.ReadOnly)]
    [InlineData("cluster", DiskSafety.Incompatible)]
    [InlineData("zero", DiskSafety.Incompatible)]
    [InlineData("missing", DiskSafety.Unidentified)]
    [InlineData("generic", DiskSafety.Unidentified)]
    [InlineData("unknown", DiskSafety.Unidentified)]
    [InlineData("duplicate", DiskSafety.Unidentified)]
    [InlineData("unstable", DiskSafety.Unstable)]
    [InlineData("valid", DiskSafety.AvailableInSimulation)]
    public void PolicyFailsClosed(string scenario, DiskSafety expected)
    {
        var disk = scenario switch
        {
            "internal" => Usb with { Bus = "NVMe" },
            "boot" => Usb with { IsBoot = true },
            "system" => Usb with { IsSystem = true },
            "offline" => Usb with { IsOffline = true },
            "read-only" => Usb with { IsReadOnly = true },
            "cluster" => Usb with { IsClustered = true },
            "zero" => Usb with { Size = 0 },
            "missing" => Usb with { Serial = null },
            "generic" => Usb with { Serial = "0000" },
            "unknown" => Usb with { IsBoot = null },
            "unstable" => Usb with { Status = "Lost Communication" },
            _ => Usb
        };
        DiskSnapshot[] disks = scenario == "duplicate" ? [disk, Other with { Serial = Usb.Serial }] : [disk];
        Assert.Equal(expected, StoragePolicy.Classify(disk, new InventorySnapshot(0, disks), simulation: true));
    }

    [Fact]
    public void ReadOnlyInventoryNeverIssuesAnEligibleClassification()
    {
        Assert.Equal(DiskSafety.ReadOnlyInventory,
            StoragePolicy.Classify(Usb, new InventorySnapshot(0, [Usb]), simulation: false));
    }

    [Fact]
    public void MultipleOrNoCandidatesAreRejected()
    {
        var identification = new AssistedIdentification(new InventorySnapshot(0, []));
        var multiple = new InventorySnapshot(2, [Usb, Other]);
        var none = new InventorySnapshot(1, []);
        Assert.Throws<InvalidOperationException>(() => identification.Resolve(multiple, multiple));
        Assert.Throws<InvalidOperationException>(() => identification.Resolve(none, none));
    }

    [Fact]
    public void PlanningChecksModeFirmwareAndCapacity()
    {
        var direct = PartitionPlanner.ForSimulation(Usb, 1, Image, DeploymentMode.Direct, Firmware.Uefi);
        Assert.Equal(["EFI", "MSR", "Windows", "Recuperação"], direct.Partitions.Select(part => part.Role));
        Assert.Contains(OperationStep.ApplyingImage, direct.Steps);
        Assert.All(direct.Partitions, part => Assert.Equal(0, part.Offset % (1 << 20)));
        var installer = PartitionPlanner.ForSimulation(Other, 2, Image, DeploymentMode.Installer, Firmware.Uefi);
        Assert.True(installer.SplitWim);
        Assert.Contains(OperationStep.CopyingSetup, installer.Steps);
        Assert.DoesNotContain(OperationStep.ApplyingImage, installer.Steps);
        Assert.Throws<InvalidOperationException>(() =>
            PartitionPlanner.ForSimulation(Usb, 1, Image, DeploymentMode.Direct, Firmware.Legacy));
        Assert.Throws<InvalidOperationException>(() =>
            PartitionPlanner.ForSimulation(Usb with { Size = 16 * GiB }, 1, Image, DeploymentMode.Direct, Firmware.Uefi));
    }
}
