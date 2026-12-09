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

    private static StorageObservation Observation(CriticalDiskObservation critical, params DiskSnapshot[] disks) =>
        new(disks, [], [], critical);
}
