using System.Security.Cryptography;

namespace MasterDeploy.Application;

public interface ISectorDestination
{
    void Revalidate();
    void Write(long offset, ReadOnlySpan<byte> data);
    int Read(long offset, Span<byte> data);
    void Flush();
}

public static partial class SectorTransfer
{
    public static void CopyAndVerify(Stream source, long capacity, int sectorSize, string expectedSha256,
        ISectorDestination destination, Action recordIntent, CancellationToken cancellationToken,
        IProgress<long>? progress = null, Action<long>? verified = null)
    {
        if (!source.CanRead || !source.CanSeek || capacity <= 0 || source.Length != capacity ||
            sectorSize is not (512 or 4096) || capacity % sectorSize != 0)
            throw new InvalidDataException("A imagem de setores precisa cobrir exatamente a capacidade autorizada.");
        if (expectedSha256 is not { Length: 64 } || !expectedSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("O SHA-256 da imagem de setores é obrigatório.");

        byte[] block = new byte[1 << 20], check = new byte[block.Length];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        source.Position = 0;
        for (long offset = 0; offset < capacity;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(block.Length, capacity - offset);
            source.ReadExactly(block.AsSpan(0, count));
            hash.AppendData(block, 0, count);
            offset += count;
        }
        if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A imagem de setores diverge do hash aprovado.");

        cancellationToken.ThrowIfCancellationRequested();
        destination.Revalidate();
        recordIntent();
        source.Position = 0;
        for (long offset = 0; offset < capacity;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(block.Length, capacity - offset);
            source.ReadExactly(block.AsSpan(0, count));
            destination.Revalidate();
            // Write every sector. Sparse holes are zeros in the raw stream and are written too.
            destination.Write(offset, block.AsSpan(0, count));
            offset += count;
            progress?.Report(offset);
        }
        destination.Revalidate();
        destination.Flush();

        source.Position = 0;
        for (long offset = 0; offset < capacity;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(block.Length, capacity - offset);
            source.ReadExactly(block.AsSpan(0, count));
            destination.Revalidate();
            if (destination.Read(offset, check.AsSpan(0, count)) != count ||
                !block.AsSpan(0, count).SequenceEqual(check.AsSpan(0, count)))
                throw new IOException($"A verificação da escrita divergiu no offset {offset}.");
            offset += count;
            verified?.Invoke(offset);
        }
        destination.Revalidate();
    }

    public static string VerifyReadback(ISectorDestination destination, long capacity, int sectorSize, string expectedSha256,
        CancellationToken token)
    {
        if (capacity <= 0 || sectorSize is not (512 or 4096) || capacity % sectorSize != 0 ||
            expectedSha256 is not { Length: 64 } || !expectedSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Capacidade, setores ou hash de releitura inválidos.");

        byte[] block = new byte[SparseBlockBytes];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long offset = 0; offset < capacity;)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(block.Length, capacity - offset);
            destination.Revalidate();
            if (destination.Read(offset, block.AsSpan(0, count)) != count)
                throw new IOException($"Leitura incompleta no offset {offset}.");
            hash.AppendData(block, 0, count);
            offset += count;
        }
        token.ThrowIfCancellationRequested();
        destination.Revalidate();
        string observed = Convert.ToHexString(hash.GetHashAndReset());
        if (!string.Equals(observed, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"O SHA-256 da releitura independente diverge: {observed}.");
        return observed;
    }
}
