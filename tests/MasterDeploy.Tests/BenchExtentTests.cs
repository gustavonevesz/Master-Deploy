using System.Buffers.Binary;
using System.IO;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Windows;
using Xunit;

namespace MasterDeploy.Tests;

public sealed class BenchExtentTests
{
    [Fact]
    public void BoundedDestinationPreservesBothEdgesOfVirtualFile()
    {
        WithDisk(disk =>
        {
            const long start = 16L << 20;
            var bounded = new BoundedSectorDestination(disk, start + BenchExtent.Window, 2 * BenchExtent.Window, 512);
            byte[] marker = Enumerable.Repeat((byte)0x7e, 512).ToArray();
            disk.Write(start + BenchExtent.Window - 512, marker);
            disk.Write(start + 3 * BenchExtent.Window, marker);
            var prior = new BenchExtent(start).HashWindows(disk, CancellationToken.None);
            Assert.Throws<InvalidDataException>(() => bounded.Write(start + BenchExtent.Window - 512, marker));
            Assert.Throws<InvalidDataException>(() => bounded.Write(start + 3 * BenchExtent.Window, marker));
            Assert.Throws<InvalidDataException>(() => bounded.Write(start + BenchExtent.Window + 1, marker));
            Assert.Throws<InvalidDataException>(() => bounded.Read(start + 3 * BenchExtent.Window - 512, new byte[1024]));
            bounded.Write(start + BenchExtent.Window, marker);
            bounded.Flush();
            var after = new BenchExtent(start).HashWindows(disk, CancellationToken.None);
            Assert.Equal(prior[0], after[0]);
            Assert.Equal(prior[3], after[3]);
            Assert.NotEqual(prior[1], after[1]);
            Assert.Equal(prior[2], after[2]);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void VirtualPreparationChangesOnlyRecoveryEntryAndRecordsFailureBeforeReadback(bool writeFails, bool flushFails)
    {
        WithDisk(disk =>
        {
            const int mib = 1 << 20;
            PartitionSnapshot[] parts = [new(1, mib, 4 * mib, "IFS", null), new(2, 5 * mib, 7 * mib, "IFS", null),
                new(3, 12 * mib, 24 * mib, "Recovery", null)];
            var target = new DiskSnapshot(1, "Fixture", 40 * mib, "USB", null, null, null, false, false,
                false, false, false, "Healthy", "Online", "MBR", parts);
            byte[] mbr = new byte[512];
            mbr[510] = 0x55;
            mbr[511] = 0xaa;
            for (int index = 0; index < parts.Length; index++)
            {
                var entry = mbr.AsSpan(446 + 16 * index, 16);
                entry[0] = index == 0 ? (byte)0x80 : (byte)0;
                entry[4] = index == 2 ? (byte)0x27 : (byte)7;
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)(parts[index].Offset / 512));
                BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], (uint)(parts[index].Size / 512));
            }
            disk.Write(0, mbr);
            var plan = BenchExtent.Plan(mbr, target);
            Assert.Equal(16L * mib, plan.Area.Offset);
            Assert.Throws<InvalidDataException>(() => BenchExtent.Plan(mbr, target with { Partitions = parts[..2] }));
            var prior = plan.Area.HashWindows(disk, CancellationToken.None);
            var events = new List<string>();
            disk.FailWrite = writeFails;
            disk.FailFlush = flushFails;
            if (writeFails || flushFails)
            {
                Assert.Throws<IOException>(() => BenchExtent.WriteMbr(disk, plan.UpdatedSector, events.Add, CancellationToken.None));
                Assert.StartsWith("Possível escrita", events[0]);
                Assert.DoesNotContain("Flush concluído", events);
                return;
            }

            BenchExtent.WriteMbr(disk, plan.UpdatedSector, events.Add, CancellationToken.None);
            Assert.Equal("Flush concluído", events[^1]);
            Assert.Equal(prior, plan.Area.HashWindows(disk, CancellationToken.None));
            byte[] observed = new byte[512];
            Assert.Equal(512, disk.Read(0, observed));
            Assert.Equal(mbr[..478], observed[..478]);
            Assert.Equal(new byte[16], observed[478..494]);
            Assert.Equal(mbr[494..], observed[494..]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScopedIntelligentTrialCleansOnlyTheResidueAndRecordsAPartialFailure(bool interrupt)
    {
        WithDisk(disk =>
        {
            var area = new BenchExtent(16L << 20);
            var prior = area.HashWindows(disk, CancellationToken.None);
            string journalPath = Path.Combine(Path.GetTempPath(), $"masterdeploy-test-{Guid.NewGuid():N}.jsonl");
            try
            {
                using (var journal = new PhysicalTransferJournal(journalPath, Guid.NewGuid()))
                {
                    disk.FailAtWrite = interrupt ? 2 : 0;
                    if (interrupt)
                        Assert.Throws<IOException>(() => area.RunIntelligentTrial(disk, journal, () => { }, CancellationToken.None));
                    else
                        area.RunIntelligentTrial(disk, journal, () => { }, CancellationToken.None);
                }
                var events = File.ReadLines(journalPath)
                    .Select(line => System.Text.Json.JsonSerializer.Deserialize<PhysicalTransferEntry>(line)!).ToArray();
                var writes = events.Where(entry => entry.Stage.StartsWith("Janela de", StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, writes.Length);
                Assert.All(writes, entry =>
                {
                    Assert.Equal(area.Offset + BenchExtent.Window, entry.PossibleWriteStart);
                    Assert.Equal(area.Offset + 2 * BenchExtent.Window, entry.PossibleWriteEnd);
                });
                Assert.Equal(2, disk.Writes);
                Assert.Equal(interrupt ? 1 : 2, disk.Flushes);
                Assert.Equal(interrupt ? 0 : BenchExtent.Window, events[^1].AcknowledgedBytes);
                var after = area.HashWindows(disk, CancellationToken.None);
                Assert.Equal(prior[0], after[0]);
                Assert.Equal(prior[2..], after[2..]);
                Assert.Equal(!interrupt, prior[1] == after[1]);
            }
            finally { File.Delete(journalPath); }
        });
    }

    private static void WithDisk(Action<FileDisk> run)
    {
        var path = Path.GetTempFileName();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            stream.SetLength(40L << 20);
            run(new FileDisk(stream));
        }
        finally { File.Delete(path); }
    }

    private sealed class FileDisk(FileStream stream) : ISectorDestination
    {
        internal bool FailWrite { get; set; }
        internal bool FailFlush { get; set; }
        internal int FailAtWrite { get; set; }
        internal int Writes { get; private set; }
        internal int Flushes { get; private set; }

        public void Revalidate() => Assert.True(stream.CanRead);
        public int Read(long offset, Span<byte> data) => RandomAccess.Read(stream.SafeFileHandle, data, offset);
        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            Writes++;
            if (FailWrite || Writes == FailAtWrite)
            {
                RandomAccess.Write(stream.SafeFileHandle, data[..(data.Length / 2)], offset);
                throw new IOException("Falha de escrita simulada.");
            }
            RandomAccess.Write(stream.SafeFileHandle, data, offset);
        }

        public void Flush()
        {
            Flushes++;
            if (FailFlush)
                throw new IOException("Falha de flush simulada.");
            RandomAccess.FlushToDisk(stream.SafeFileHandle);
        }
    }
}
