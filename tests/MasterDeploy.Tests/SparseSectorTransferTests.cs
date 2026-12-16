using System.IO;
using System.Security.Cryptography;
using MasterDeploy.Application;
using MasterDeploy.Windows;

namespace MasterDeploy.Tests;

public sealed class SparseSectorTransferTests
{
    [Fact]
    public void StaleZeroRegionsAreClearedAndVerifiedOnTheSameDestination()
    {
        using var source = new MemoryStream(new byte[1536]);
        var zero = new byte[512];
        var target = new Target();
        var proof = SectorTransfer.CopySparseAndVerify(source, Seal(zero), target.Bytes.Length, 512, target,
            () => { }, CancellationToken.None);

        Assert.Equal(new long[] { 0, 1024 }, target.Writes);
        Assert.Equal(1, target.Clears);
        Assert.Equal(1, target.Flushes);
        Assert.Equal(512, proof.AllocatedZeroBytesRead);
        Assert.Equal(source.ToArray(), target.Bytes);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("reset")]
    public void AnInterruptedCommandDoesNotIssueAnotherWriteClearOrFlush(string failure)
    {
        using var source = new MemoryStream(new byte[1536]);
        var target = new Target { Failure = failure == "timeout" ? new TimeoutException(failure) : new IOException(failure) };
        var error = Record.Exception(() => SectorTransfer.CopySparseAndVerify(source, Seal(new byte[512]),
            target.Bytes.Length, 512, target, () => { }, CancellationToken.None));

        Assert.Same(target.Failure, error);
        Assert.Equal(new long[] { 0 }, target.Writes);
        Assert.Equal(0, target.Clears);
        Assert.Equal(0, target.Flushes);
    }

    [Fact]
    public void FirstCauseIsRetainedWhenOtherEventsFollowAReset()
    {
        using var session = new PhysicalIdentityContinuity();
        session.Invalidate("reset de teste");
        session.Invalidate("evento de chegada posterior");
        Assert.True(session.Token.IsCancellationRequested);
        Assert.Contains("reset de teste", Assert.Throws<IOException>(session.Demand).Message);
    }

    [Fact]
    public void OverlappingManifestIsRejectedBeforeAnyIntent()
    {
        using var source = new MemoryStream(new byte[1536]);
        var target = new Target();
        var seal = Seal(new byte[512]);
        seal.Blocks[1] = seal.Blocks[1] with { Offset = 0 };
        Assert.Throws<InvalidDataException>(() => SectorTransfer.CopySparseAndVerify(source, seal,
            target.Bytes.Length, 512, target, () => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Empty(target.Writes);
    }

    private static SparseCloneSeal Seal(byte[] block)
    {
        string digest = Convert.ToHexString(SHA256.HashData(block));
        return new(1, 1536, Convert.ToHexString(SHA256.HashData(new byte[1536])),
            [new(0, 512, digest), new(1024, 512, digest)]);
    }

    private sealed class Target : ISparseSectorDestination
    {
        internal byte[] Bytes { get; } = Enumerable.Repeat((byte)0x91, 1536).ToArray();
        internal List<long> Writes { get; } = [];
        internal Exception? Failure { get; init; }
        internal int Clears { get; private set; }
        internal int Flushes { get; private set; }

        public void Revalidate() { }
        public void Flush() => Flushes++;
        public int Read(long offset, Span<byte> data)
        {
            Bytes.AsSpan((int)offset, data.Length).CopyTo(data);
            return data.Length;
        }

        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            Writes.Add(offset);
            if (Failure is { } error)
                throw error;
            data.CopyTo(Bytes.AsSpan((int)offset));
        }

        public void ClearZeroRange(ZeroSectorRange range, CancellationToken token)
        {
            Clears++;
            Bytes.AsSpan((int)range.Offset, (int)range.Bytes).Clear();
        }

        public long VerifyZeroRange(ZeroSectorRange range, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Bytes.AsSpan((int)range.Offset, (int)range.Bytes).ContainsAnyExcept((byte)0))
                throw new IOException("Resíduo antigo no destino.");
            return range.Bytes;
        }
    }
}
