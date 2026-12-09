using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Streams;
using DiscUtils.Udf;

namespace MasterDeploy.Infrastructure;

public sealed record IsoInspection(long Bytes, string Sha256, string? FileSystem, string? InstallImage,
    string? StructureIssue, long ModifiedUtcTicks, DateTimeOffset CheckedAt);

public sealed record IsoInspectionResult(IsoInspection Inspection, bool? MatchesReference);

public static class IsoInspector
{
    public static async Task<IsoInspectionResult> VerifyAsync(string path, string? reference, CancellationToken cancellationToken)
    {
        var expected = IsoHash.NormalizeReference(reference);
        cancellationToken.ThrowIfCancellationRequested();
        await using var file = IsoHash.OpenRead(path);
        var modified = File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks;
        var hash = await IsoHash.HashAsync(file, expected, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var (format, setupImage, issue) = InspectStructure(file);
        return new IsoInspectionResult(new IsoInspection(hash.Bytes, hash.Sha256, format, setupImage, issue,
            modified, DateTimeOffset.UtcNow), hash.MatchesReference);
    }

    private static (string? Format, string? InstallImage, string? Issue) InspectStructure(Stream file)
    {
        string? format = null;
        try
        {
            using var disk = SparseStream.FromStream(file, Ownership.None);
            var isUdf = UdfReader.Detect(disk);
            if (!isUdf && !CDReader.Detect(disk))
                return (null, null, "A estrutura UDF ou ISO 9660 não foi reconhecida.");

            format = isUdf ? "UDF" : "ISO 9660";
            disk.Position = 0;
            using DiscFileSystem image = isUdf ? new UdfReader(disk) : new CDReader(disk, joliet: true);

            if (!HasSignature(image, "setup.exe", "MZ"u8) ||
                !HasSignature(image, @"sources\boot.wim", "MSWIM\0\0\0"u8))
                return (format, null, "O setup.exe ou o sources\\boot.wim está ausente ou com cabeçalho inválido.");

            foreach (var name in new[] { "install.wim", "install.esd", "install.swm" })
            {
                var path = $@"sources\{name}";
                if (HasSignature(image, path, "MSWIM\0\0\0"u8))
                    return (format, path, null);
            }

            return (format, null, "Nenhum cabeçalho válido de instalação WIM, ESD ou SWM foi encontrado em sources.");
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return (format, null, $"Não foi possível ler a estrutura da imagem. {error.Message}");
        }
    }

    private static bool HasSignature(DiscFileSystem image, string path, ReadOnlySpan<byte> signature)
    {
        if (!image.FileExists(path))
            return false;

        using var payload = image.OpenFile(path, FileMode.Open, FileAccess.Read);
        if (payload.Length < signature.Length)
            return false;

        Span<byte> header = stackalloc byte[signature.Length];
        payload.ReadExactly(header);
        return header.SequenceEqual(signature);
    }
}
