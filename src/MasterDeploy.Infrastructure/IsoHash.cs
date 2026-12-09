using System.Security.Cryptography;

namespace MasterDeploy.Infrastructure;

public sealed record IsoHashResult(long Bytes, string Sha256, bool? MatchesReference);

public static class IsoHash
{
    public static async Task<IsoHashResult> ReadAsync(string path, string? reference, CancellationToken cancellationToken)
    {
        if (!string.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Selecione um arquivo com extensão .iso.", nameof(path));

        var expected = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (expected is not null && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new ArgumentException("O SHA-256 de referência precisa conter 64 dígitos hexadecimais.", nameof(reference));

        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = file.Length;
        if (bytes == 0)
            throw new InvalidDataException("O arquivo está vazio.");
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
        return new IsoHashResult(bytes, hash, expected is null ? null : string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase));
    }
}
