using System.Security.Cryptography;

namespace MasterDeploy.Application;

public sealed record SealedCloneBlock(long Offset, int Bytes, string Sha256);
public sealed record SparseCloneSeal(int Version, long Bytes, string RawSha256, SealedCloneBlock[] Blocks);
public sealed record ZeroSectorRange(long Offset, long Bytes);
public sealed record SparseReadback(int DataBlocks, long AllocatedZeroBytesRead);
public sealed record SparseSourceValidation(long LogicalBytes, long BytesRead, long ProvenZeroBytes, long BlockHashBytes, long FullHashBytes);

public interface ISparseSectorDestination : ISectorDestination
{
    // The adapter is responsible for enforcing the approved zero strategy and proving logical zeros.
    void ClearZeroRange(ZeroSectorRange range, CancellationToken token);
    long VerifyZeroRange(ZeroSectorRange range, CancellationToken token);
}

public static partial class SectorTransfer
{
    public const int SparseBlockBytes = 4 << 20;

    // The caller authenticates the manifest and holds immutable source and destination sessions.
    public static SparseReadback CopySparseAndVerify(Stream source, SparseCloneSeal seal, long destinationBytes,
        int sectorSize, ISparseSectorDestination destination, Action recordIntent, CancellationToken token)
    {
        if (!source.CanRead || !source.CanSeek || source.Length != seal.Bytes || destinationBytes != seal.Bytes)
            throw new InvalidDataException("A imagem deve corresponder à capacidade autorizada.");
        var blocks = SnapshotSparseBlocks(seal, sectorSize, out var holes);
        var buffer = new byte[SparseBlockBytes];
        token.ThrowIfCancellationRequested();
        destination.Revalidate();
        recordIntent();
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            var data = buffer.AsSpan(0, block.Bytes);
            source.Position = block.Offset;
            source.ReadExactly(data);
            ValidateSparseBlock(block, data);
            token.ThrowIfCancellationRequested();
            destination.Revalidate();
            destination.Write(block.Offset, data);
        }
        foreach (var hole in holes)
        {
            token.ThrowIfCancellationRequested();
            destination.Revalidate();
            destination.ClearZeroRange(hole, token);
        }

        token.ThrowIfCancellationRequested();
        destination.Revalidate();
        destination.Flush();
        return VerifySparse(destination, blocks, holes, buffer, token);
    }

    public static SparseReadback VerifySparse(ISparseSectorDestination destination, SparseCloneSeal seal,
        int sectorSize, CancellationToken token)
    {
        var blocks = SnapshotSparseBlocks(seal, sectorSize, out var holes);
        return VerifySparse(destination, blocks, holes, new byte[SparseBlockBytes], token);
    }

    public static void ValidateSparseSeal(SparseCloneSeal seal, int sectorSize) => SnapshotSparseBlocks(seal, sectorSize, out _);

    // Confirm the entire RAW and every omitted range before allowing a physical write.
    public static SparseSourceValidation ValidateSparseSource(Stream source, SparseCloneSeal seal, int sectorSize, CancellationToken token,
        Action<long>? progress = null, Func<long, long, bool>? proveUnallocated = null) =>
        ValidateSparseSourceCore(source, seal, sectorSize, token, progress, proveUnallocated, verifyFullHash: true);

    // Only use with independent trusted evidence that this exact manifest previously matched the full RAW SHA-256.
    // All data and logical zeros are still checked against the authenticated manifest on the current leased handle.
    public static SparseSourceValidation ValidatePreviouslyVerifiedSparseSource(Stream source, SparseCloneSeal seal, int sectorSize,
        CancellationToken token, Action<long>? progress = null, Func<long, long, bool>? proveUnallocated = null) =>
        ValidateSparseSourceCore(source, seal, sectorSize, token, progress, proveUnallocated, verifyFullHash: false);

    private static SparseSourceValidation ValidateSparseSourceCore(Stream source, SparseCloneSeal seal, int sectorSize,
        CancellationToken token, Action<long>? progress, Func<long, long, bool>? proveUnallocated, bool verifyFullHash)
    {
        if (!source.CanRead || !source.CanSeek || source.Length != seal.Bytes)
            throw new InvalidDataException("A origem RAW diverge da capacidade do manifesto.");
        var blocks = SnapshotSparseBlocks(seal, sectorSize, out _);
        using var hash = verifyFullHash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        var buffer = new byte[SparseBlockBytes];
        var zeros = verifyFullHash ? new byte[SparseBlockBytes] : null;
        long bytesRead = 0, provenZeroBytes = 0, blockHashBytes = 0;
        source.Position = 0;
        foreach (var block in blocks)
        {
            ValidateZeroRangesUntil(block.Offset);
            token.ThrowIfCancellationRequested();
            var data = buffer.AsSpan(0, block.Bytes);
            source.ReadExactly(data);
            bytesRead += data.Length;
            ValidateSparseBlock(block, data);
            blockHashBytes += data.Length;
            hash?.AppendData(data);
            progress?.Invoke(source.Position);
        }
        ValidateZeroRangesUntil(seal.Bytes);
        token.ThrowIfCancellationRequested();
        if (hash is not null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(seal.RawSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O RAW diverge do SHA-256 aprovado.");
        return new(seal.Bytes, bytesRead, provenZeroBytes, blockHashBytes, verifyFullHash ? seal.Bytes : 0);

        void ValidateZeroRangesUntil(long end)
        {
            token.ThrowIfCancellationRequested();
            // A successful kernel allocation query on the same leased RAW proves these bytes read as zero.
            if (end > source.Position && proveUnallocated?.Invoke(source.Position, end - source.Position) == true)
            {
                provenZeroBytes += end - source.Position;
                if (hash is not null)
                {
                    long offset = source.Position;
                    while (offset < end)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = (int)Math.Min(buffer.Length, end - offset);
                        hash.AppendData(zeros!, 0, count);
                        offset += count;
                        progress?.Invoke(offset);
                    }
                }
                source.Position = end;
                progress?.Invoke(end);
                return;
            }
            while (source.Position < end)
            {
                token.ThrowIfCancellationRequested();
                long offset = source.Position;
                var data = buffer.AsSpan(0, (int)Math.Min(buffer.Length, end - offset));
                source.ReadExactly(data);
                bytesRead += data.Length;
                if (data.ContainsAnyExcept((byte)0))
                    throw new InvalidDataException($"O mapa omite dados do RAW no offset {offset}.");
                hash?.AppendData(data);
                progress?.Invoke(source.Position);
            }
        }
    }

    private static SealedCloneBlock[] SnapshotSparseBlocks(SparseCloneSeal seal, int sectorSize, out List<ZeroSectorRange> holes)
    {
        if (seal.Version != 1 || sectorSize is not (512 or 4096) || seal.Bytes <= 0 ||
            seal.Bytes % sectorSize != 0 || !ValidSha256(seal.RawSha256) || seal.Blocks is not { Length: > 0 })
            throw new InvalidDataException("Formato ou geometria do manifesto incompatível.");
        var blocks = seal.Blocks.ToArray();
        holes = [];
        long end = 0;
        foreach (var block in blocks)
        {
            if (block is null || block.Offset < end || block.Offset > seal.Bytes ||
                block.Bytes <= 0 || block.Bytes > SparseBlockBytes || block.Bytes > seal.Bytes - block.Offset ||
                block.Offset % sectorSize != 0 || block.Bytes % sectorSize != 0 || !ValidSha256(block.Sha256))
                throw new InvalidDataException("Bloco fora dos limites ou desalinhado no manifesto.");
            if (block.Offset != end)
                holes.Add(new(end, block.Offset - end));
            end = block.Offset + block.Bytes;
        }
        if (end < seal.Bytes)
            holes.Add(new(end, seal.Bytes - end));
        return blocks;
    }

    private static SparseReadback VerifySparse(ISparseSectorDestination destination, SealedCloneBlock[] blocks,
        List<ZeroSectorRange> holes, byte[] buffer, CancellationToken token)
    {
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            destination.Revalidate();
            var data = buffer.AsSpan(0, block.Bytes);
            if (destination.Read(block.Offset, data) != block.Bytes)
                throw new IOException($"Leitura incompleta no offset {block.Offset}.");
            ValidateSparseBlock(block, data);
        }

        long allocatedZeroBytes = 0;
        foreach (var hole in holes)
        {
            token.ThrowIfCancellationRequested();
            destination.Revalidate();
            allocatedZeroBytes += destination.VerifyZeroRange(hole, token);
        }
        token.ThrowIfCancellationRequested();
        destination.Revalidate();
        return new(blocks.Length, allocatedZeroBytes);
    }

    private static void ValidateSparseBlock(SealedCloneBlock block, ReadOnlySpan<byte> bytes)
    {
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(block.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Bloco divergente no offset {block.Offset}.");
    }

    private static bool ValidSha256(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
}
