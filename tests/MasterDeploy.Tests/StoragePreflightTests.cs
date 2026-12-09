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
