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
    public void BridgeWithoutSerialStillRequiresTheNativeBoundSession()
    {
        var target = Disk with { Serial = null, UniqueId = "0000" };
        var plan = new PhysicalPlan(Guid.NewGuid(), target, Source, Now);
        int checks = 0;
        using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () => checks++);
        permit.Consume(plan, Geometry, Seal, Now);
        Assert.Equal(1, checks);
        using var changed = new PhysicalWritePermit(plan, Geometry, Seal, () => throw new InvalidOperationException("Unexpected native check"));
        Assert.Throws<InvalidDataException>(() => changed.Consume(plan with { Target = target with { DevicePath = "different-interface" } }, Geometry, Seal, Now));
        using var protectedPermit = new PhysicalWritePermit(plan, Geometry, Seal, () => throw new InvalidOperationException("Unexpected native check"));
        Assert.Throws<InvalidDataException>(() => protectedPermit.Consume(plan with { Target = target with { IsSystem = true } }, Geometry, Seal, Now));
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

    [Fact]
    public void SparseApprovalCannotAuthorizeAnotherMapOrTheIntegralMode()
    {
        var plan = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
        var identity = new PhysicalMediaIdentity("ATA", new string('D', 64), "0012");
        var mapHash = new string('E', 64);
        var challenge = new PhysicalWriteChallenge(plan.Id, Guid.NewGuid(), Now.AddMinutes(1), identity,
            Geometry, Seal, mapHash);
        Assert.True(challenge.Matches(plan, Geometry, Seal, identity, challenge.Nonce, Now, mapHash));
        Assert.False(challenge.Matches(plan, Geometry, Seal, identity, challenge.Nonce, Now));
        Assert.False(challenge.Matches(plan, Geometry, Seal, identity, challenge.Nonce, Now, new string('F', 64)));

        using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () => { }, sparseManifestSha256: mapHash);
        Assert.Throws<InvalidDataException>(() => permit.Consume(plan, Geometry, Seal, Now));
        Assert.Throws<InvalidOperationException>(() => permit.Consume(plan, Geometry, Seal, Now, mapHash));
    }

    [Fact]
    public void SparseSourceRejectsAValidRawHashWhenTheManifestOmitsNonzeroBytes()
    {
        var raw = new byte[3 * 512];
        raw[0] = 7;
        raw[512] = 9;
        var map = new SparseCloneSeal(1, raw.Length, Convert.ToHexString(SHA256.HashData(raw)),
            [new(0, 512, Convert.ToHexString(SHA256.HashData(raw.AsSpan(0, 512))))]);
        using var source = new MemoryStream(raw);
        Assert.Throws<InvalidDataException>(() => SectorTransfer.ValidateSparseSource(source, map, 512, CancellationToken.None));
    }

    [Theory]
    [InlineData("full", true)]
    [InlineData("legacy", true)]
    [InlineData("cached", false)]
    [InlineData("partial", false)]
    [InlineData("changed-map", false)]
    [InlineData("changed-raw", false)]
    [InlineData("changed-geometry", false)]
    [InlineData("changed-operation", false)]
    public void OnlyExactCompletedFullSourceValidationAuthenticatesManifest(string scenario, bool expected)
    {
        var operation = Guid.NewGuid();
        string mapHash = new('D', 64);
        var rows = new List<PhysicalTransferEntry>
        {
            new(operation, Now, "Validando destino e origem", 0, 0, 0, false,
                JsonSerializer.Serialize(new { Mode = "Inteligente", Geometry, RawSha256 = RawHash, SparseManifestSha256 = mapHash })),
            new(operation, Now, scenario == "cached" ? "Conferindo o RAW com prova integral anterior" : "Conferindo o RAW e todas as faixas do mapa selado", 0, 0, 0, false, null)
        };
        if (scenario is "legacy" or "partial")
        {
            rows.Add(new(operation, Now, "Bloqueando volumes do SSD autorizado", 0, 0, 0, false, null));
            rows.Add(new(operation, Now, "Intenção de gravação inteligente", 0, 0, 0, false, null));
            rows.Add(new(operation, Now, scenario == "partial" ? "Sessão interrompida" : "Gravação e releitura pelo handle concluídas", 512, 512, 512, true, null));
        }
        else
            rows.Add(new(scenario == "changed-operation" ? Guid.NewGuid() : operation, Now, "Validação integral do RAW concluída", 0, 0, 0, false, null));
        using var reader = new StringReader(string.Join('\n', rows.Select(row => JsonSerializer.Serialize(row))));
        Assert.Equal(expected, PhysicalTransferJournal.HasFullSourceValidation(reader, operation,
            scenario == "changed-geometry" ? Geometry with { Bytes = Geometry.Bytes + 512 } : Geometry,
            scenario == "changed-raw" ? new string('F', 64) : RawHash,
            scenario == "changed-map" ? new string('F', 64) : mapHash, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AuthenticatedMapStillRejectsChangesInDataAndOmittedRanges(bool changedOutsideMap)
    {
        var data = new byte[1536];
        data[0] = 7;
        var map = new SparseCloneSeal(1, data.Length, Convert.ToHexString(SHA256.HashData(data)),
            [new(0, 512, Convert.ToHexString(SHA256.HashData(data.AsSpan(0, 512))))]);
        using var unchanged = new MemoryStream(data);
        var original = SectorTransfer.ValidateSparseSource(unchanged, map, 512, CancellationToken.None);
        var cached = SectorTransfer.ValidatePreviouslyVerifiedSparseSource(unchanged, map, 512, CancellationToken.None);
        Assert.Equal(original.BytesRead, cached.BytesRead);
        Assert.Equal(1536, original.FullHashBytes);
        Assert.Equal(0, cached.FullHashBytes);
        Assert.Equal(512, cached.BlockHashBytes);
        data[changedOutsideMap ? 512 : 0] = 9;
        using var changed = new MemoryStream(data);
        Assert.Throws<InvalidDataException>(() => SectorTransfer.ValidatePreviouslyVerifiedSparseSource(changed, map, 512, CancellationToken.None));
    }

    [Fact]
    public void NtfsAllocationProofSkipsOnlyUnallocatedRangesAndRejectsOmittedData()
    {
        var root = Directory.CreateTempSubdirectory("md-source-proof-");
        try
        {
            string path = Path.Combine(root.FullName, "source.raw");
            var data = new byte[8 << 20];
            data[0] = 7;
            data[^512] = 9;
            using (var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Assert.True(StorageVolumes.DeviceIoControl(file, 0x000900c4, 0, 0, [], 0, out _, 0));
                RandomAccess.SetLength(file, data.Length);
                RandomAccess.Write(file, data.AsSpan(0, 512), 0);
                RandomAccess.Write(file, data.AsSpan(data.Length - 512), data.Length - 512);
            }

            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
            var ranges = AllocatedFileRanges.Read(source.SafeFileHandle, source.Length);
            Assert.True(ranges.Length >= 2);
            var blocks = ranges.Select(range => new SealedCloneBlock(range.Offset, checked((int)range.Length),
                Convert.ToHexString(SHA256.HashData(data.AsSpan((int)range.Offset, (int)range.Length))))).ToArray();
            var map = new SparseCloneSeal(1, data.Length, Convert.ToHexString(SHA256.HashData(data)), blocks);
            var proof = AllocatedFileRanges.TryProveUnallocated(source.SafeFileHandle, source.Length);
            Assert.NotNull(proof);
            Assert.True(proof(1 << 20, 1 << 20));
            Assert.False(proof(0, 512));
            var full = SectorTransfer.ValidateSparseSource(source, map, 512, CancellationToken.None, proveUnallocated: proof);
            var cached = SectorTransfer.ValidatePreviouslyVerifiedSparseSource(source, map, 512, CancellationToken.None, proveUnallocated: proof);
            Assert.Equal(full.BytesRead, cached.BytesRead);
            Assert.Equal(source.Length, cached.BytesRead + cached.ProvenZeroBytes);
            Assert.Equal(0, cached.FullHashBytes);
            Assert.Throws<InvalidDataException>(() => SectorTransfer.ValidatePreviouslyVerifiedSparseSource(source,
                map with { Blocks = blocks[..^1] }, 512, CancellationToken.None, proveUnallocated: proof));
            Assert.Throws<InvalidDataException>(() => SectorTransfer.ValidateSparseSource(source,
                map with { Blocks = blocks[..^1] }, 512, CancellationToken.None, proveUnallocated: proof));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void SmartTransferJournalsDisjointWritesAndSkipsCleanGaps(bool reused, bool failDuringCleanup, bool optimized)
    {
        var raw = new byte[5 * 512];
        raw[0] = 7;
        raw[3 * 512] = 9;
        string rawHash = Convert.ToHexString(SHA256.HashData(raw));
        var map = new SparseCloneSeal(1, raw.Length, rawHash, [BlockAt(0), BlockAt(3 * 512)]);
        using var source = new MemoryStream(raw);
        SectorTransfer.ValidateSparseSource(source, map, 512, CancellationToken.None);

        var directory = Directory.CreateTempSubdirectory();
        string path = Path.Combine(directory.FullName, "smart.jsonl");
        try
        {
            var plan = new PhysicalPlan(Guid.NewGuid(), Disk, Source, Now);
            using var permit = new PhysicalWritePermit(plan, Geometry, Seal, () => { });
            permit.Consume(plan, Geometry, Seal, Now);
            var disk = new FixtureDisk(raw.Length) { FailOnWrite = failDuringCleanup ? 3 : 0 };
            if (reused)
                disk.Content[512] = 0xD3;
            using (var journal = new PhysicalTransferJournal(path, plan.Id))
            {
                var transfer = new JournaledSectorTransfer(disk, journal, permit, raw.Length) { ReuseUnchangedZeros = optimized };
                if (failDuringCleanup)
                {
                    Assert.Throws<IOException>(() => transfer.CopyAndVerify(source, 512, rawHash, map, CancellationToken.None));
                    transfer.Record("failure");
                }
                else
                {
                    transfer.CopyAndVerify(source, 512, rawHash, map, CancellationToken.None);
                    transfer.Record("verified");
                    Assert.Equal(optimized ? (reused ? 5 : 4) : 6, disk.Reads);
                    Assert.Equal(rawHash, SectorTransfer.VerifyReadback(disk, raw.Length, 512, rawHash, CancellationToken.None));
                }
            }

            var events = File.ReadLines(path).Select(line => JsonSerializer.Deserialize<PhysicalTransferEntry>(line)!).ToArray();
            Assert.Equal(reused ? 3 : 2, disk.Writes);
            Assert.Equal(failDuringCleanup ? 0 : 1, disk.Flushes);
            Assert.Equal(reused && !failDuringCleanup ? 2048 : 1024, events[^1].AcknowledgedBytes);
            Assert.Equal(failDuringCleanup ? 0 : optimized ? (reused ? 2048 : 1024) : raw.Length, events[^1].VerifiedBytes);
            Assert.Equal(reused, events.Any(item => item.Stage == "Janela de limpeza de zeros reservada" &&
                item.PossibleWriteStart == 512));
            if (failDuringCleanup)
            {
                Assert.Equal(512, events[^1].PossibleWriteStart);
                Assert.Equal(1536, events[^1].PossibleWriteEnd);
            }
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }

        SealedCloneBlock BlockAt(int offset) =>
            new(offset, 512, Convert.ToHexString(SHA256.HashData(raw.AsSpan(offset, 512))));
    }

    [Fact]
    public void OptimizedReadbackStillRejectsCorruptedClearedWindows()
    {
        byte[] raw = new byte[3 * 512];
        raw[0] = 7;
        string sha = Convert.ToHexString(SHA256.HashData(raw));
        var map = new SparseCloneSeal(1, raw.Length, sha,
            [new(0, 512, Convert.ToHexString(SHA256.HashData(raw.AsSpan(0, 512))))]);
        var disk = new FixtureDisk(raw.Length) { CorruptOnFlushAt = 512 };
        disk.Content[512] = 9;
        string log = Path.Combine(Path.GetTempPath(), $"md-{Guid.NewGuid():N}.jsonl");
        try
        {
            using var journal = new PhysicalTransferJournal(log, Guid.NewGuid());
            var transfer = new JournaledSectorTransfer(disk, journal, () => { }, raw.Length,
                CancellationToken.None, null) { ReuseUnchangedZeros = true };
            Assert.Throws<InvalidDataException>(() =>
                transfer.CopyAndVerify(new MemoryStream(raw), 512, sha, map, CancellationToken.None));
        }
        finally { File.Delete(log); }
    }

    private sealed class FixtureDisk(int bytes) : ISectorDestination
    {
        internal byte[] Content { get; } = new byte[bytes];
        internal bool FailSecondWrite { get; init; }
        internal int FailOnWrite { get; init; }
        internal bool FailFlush { get; init; }
        internal int? CorruptOnFlushAt { get; init; }
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal int Flushes { get; private set; }
        public void Revalidate() { }
        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            Writes++;
            if (Writes == FailOnWrite || (FailSecondWrite && Writes == 2))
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
            if (CorruptOnFlushAt is { } offset)
                Content[offset] ^= 1;
        }
    }
}
