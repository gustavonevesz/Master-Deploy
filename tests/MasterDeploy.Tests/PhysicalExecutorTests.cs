using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Windows;
using Xunit;

namespace MasterDeploy.Tests;

public sealed class PhysicalExecutorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DiskGeometry Geometry = new(48L << 30, 512, 512, 0);
    private static readonly string RawHash = new('A', 64), ImageHash = new('B', 64), IsoHash = new('C', 64);
    private static readonly SectorImageSeal Seal = new(Geometry.Bytes, RawHash, ImageHash, IsoHash, 4, "raw");
    private static readonly DiskSnapshot Disk = new(5, "SSD de teste", Geometry.Bytes, "USB", "dev-A", "serial-A",
        "interface-A", false, false, false, false, false, "Healthy", "Online", "MBR", [], LogicalSector: 512, PhysicalSector: 512);
    private static readonly DeploymentSource Source = new("test.iso", IsoHash, 10, @"sources\install.esd",
        new(4, "Windows 10 Pro", "Professional", 9, 10, 0, 19045));

    [Theory]
    [InlineData("identity")]
    [InlineData("number")]
    [InlineData("geometry")]
    [InlineData("digest")]
    [InlineData("expired")]
    [InlineData("protected")]
    public void AuthorizationRefusesChangedConditionsAndCannotBeReplayed(string changed)
    {
        var original = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
        int checks = 0;
        using var permit = new PhysicalWritePermit(original, Geometry, Seal, () => checks++);
        var request = changed switch
        {
            "identity" => original with { Target = Disk with { Serial = "serial-B" } },
            "number" => original with { Target = Disk with { Number = 6 } },
            "protected" => original with { Target = Disk with { IsBoot = true } },
            _ => original
        };
        var geometry = changed == "geometry" ? Geometry with { AlignmentOffset = 512 } : Geometry;
        var seal = changed == "digest" ? Seal with { Sha256 = new string('F', 64) } : Seal;
        var time = changed == "expired" ? Now.AddMinutes(5) : Now;
        if (changed == "expired")
            Assert.Throws<InvalidOperationException>(() => permit.Consume(request, geometry, seal, time));
        else
            Assert.Throws<InvalidDataException>(() => permit.Consume(request, geometry, seal, time));
        Assert.Throws<InvalidOperationException>(() => permit.Consume(original, Geometry, Seal, Now));
        Assert.Equal(0, checks);
    }

    [Fact]
    public void LosingTheHeldHandlePermanentlyInvalidatesTheSession()
    {
        var plan = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
        bool lost = false;
        int calls = 0;
        using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () =>
        {
            calls++;
            if (lost)
                throw new IOException("disconnected");
        });
        permit.Consume(plan, Geometry, Seal, Now);
        lost = true;
        Assert.Throws<IOException>(permit.DemandLiveIdentity);
        lost = false;
        Assert.Throws<IOException>(permit.DemandLiveIdentity);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void JournalRecordsPartialWriteAndDoesNotReadBackAfterFailure()
    {
        var dir = Directory.CreateTempSubdirectory();
        string file = Path.Combine(dir.FullName, "transfer.jsonl");
        try
        {
            var plan = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
            using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () => { });
            permit.Consume(plan, Geometry, Seal, Now);
            var data = new byte[(1 << 20) + 512];
            var disk = new FixtureDisk(data.Length) { FailSecondWrite = true };
            using (var journal = new PhysicalTransferJournal(file, plan.Id))
            {
                var transfer = new JournaledSectorTransfer(disk, journal, permit, data.Length);
                Assert.Throws<IOException>(() => SectorTransfer.CopyAndVerify(new MemoryStream(data), data.Length, 512,
                    Convert.ToHexString(SHA256.HashData(data)), transfer, () => transfer.Record("intent"),
                    CancellationToken.None, verified: transfer.ConfirmRead));
                transfer.Record("failure");
            }
            var events = File.ReadLines(file).Select(line => JsonSerializer.Deserialize<PhysicalTransferEntry>(line)!).ToArray();
            Assert.Equal("intent", events[0].Stage);
            Assert.Equal(data.Length, events[1].PossibleWriteEnd);
            Assert.Equal(1 << 20, events[^1].AcknowledgedBytes);
            Assert.Equal(data.Length, events[^1].PossibleWriteEnd);
            Assert.False(events[^1].Flushed);
            Assert.Equal(0, disk.Reads);
            Assert.Equal(2, disk.Writes);
        }
        finally
        {
            File.Delete(file);
            dir.Delete();
        }
    }

    [Fact]
    public void IndependentReadbackChecksAllSectorsWithoutWrites()
    {
        var disk = new FixtureDisk(1536);
        byte[] content = disk.Content;
        string expected = Convert.ToHexString(SHA256.HashData(content));
        Assert.Equal(expected, SectorTransfer.VerifyReadback(disk, content.Length, 512, expected, CancellationToken.None));
        content[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => SectorTransfer.VerifyReadback(disk, content.Length, 512, expected, CancellationToken.None));
        Assert.Equal(0, disk.Writes);
        Assert.Equal(0, disk.Flushes);
        Assert.Equal(2, disk.Reads);
    }

    [Fact]
    public void FlushFailureLeavesWrittenBytesUnconfirmedAndSkipsReadback()
    {
        var dir = Directory.CreateTempSubdirectory();
        string path = Path.Combine(dir.FullName, "flush.jsonl");
        try
        {
            var plan = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
            using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () => { });
            permit.Consume(plan, Geometry, Seal, Now);
            var disk = new FixtureDisk(512) { FailFlush = true };
            byte[] data = new byte[512];
            using (var journal = new PhysicalTransferJournal(path, plan.Id))
            {
                var transfer = new JournaledSectorTransfer(disk, journal, permit, data.Length);
                Assert.Throws<IOException>(() => SectorTransfer.CopyAndVerify(new MemoryStream(data), data.Length, 512,
                    Convert.ToHexString(SHA256.HashData(data)), transfer, () => transfer.Record("intent"),
                    CancellationToken.None, verified: transfer.ConfirmRead));
                transfer.Record("failure");
            }
            var events = File.ReadLines(path).Select(line => JsonSerializer.Deserialize<PhysicalTransferEntry>(line)!).ToArray();
            Assert.Equal(512, events[^1].AcknowledgedBytes);
            Assert.Equal(512, events[^1].PossibleWriteEnd);
            Assert.False(events[^1].Flushed);
            Assert.Equal(0, disk.Reads);
        }
        finally
        {
            File.Delete(path);
            dir.Delete();
        }
    }

    private sealed class FixtureDisk(int bytes) : ISectorDestination
    {
        internal byte[] Content { get; } = new byte[bytes];
        internal bool FailSecondWrite { get; init; }
        internal bool FailFlush { get; init; }
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal int Flushes { get; private set; }
        public void Revalidate() { }
        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            Writes++;
            if (FailSecondWrite && Writes == 2)
            {
                data[..1].CopyTo(Content.AsSpan((int)offset));
                throw new IOException("partial write");
            }
            data.CopyTo(Content.AsSpan((int)offset));
        }
        public int Read(long offset, Span<byte> data)
        {
            Reads++;
            Content.AsSpan((int)offset, data.Length).CopyTo(data);
            return data.Length;
        }
        public void Flush()
        {
            Flushes++;
            if (FailFlush)
                throw new IOException("flush failed");
        }
    }
}
