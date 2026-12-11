using MasterDeploy.Domain;

namespace MasterDeploy.Application;

public sealed record DiskGeometry(long Bytes, int LogicalSector, int PhysicalSector, int AlignmentOffset)
{
    public void ValidateLegacy()
    {
        if (LogicalSector != 512 || PhysicalSector != 512 || AlignmentOffset != 0 ||
            Bytes <= 0 || Bytes % LogicalSector != 0)
            throw new InvalidDataException("O perfil homologável exige setores lógicos e físicos de 512 bytes, alinhados.");
        _ = PhysicalPlan.PreviewLayout(Bytes);
    }
}

public sealed record LegacyImageSpec(DiskGeometry Geometry, int ImageIndex, string IsoSha256)
{
    public IReadOnlyList<PlannedPartition> Layout => PhysicalPlan.PreviewLayout(Geometry.Bytes);

    public void Validate()
    {
        Geometry.ValidateLegacy();
        if (ImageIndex <= 0 || IsoSha256 is not { Length: 64 } || !IsoSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("A identificação da ISO e o índice do Windows são obrigatórios.");
    }

    public static long RequiredTemporaryBytes(long isoBytes, bool includeClone)
    {
        if (isoBytes <= 0)
            throw new InvalidDataException("Tamanho da ISO inválido.");
        // QCOW2 is dynamic. Budget each Windows copy separately and keep space for snapshots and logs.
        var perImage = Math.Max(16L << 30, checked(isoBytes * 3));
        return checked(perImage * (includeClone ? 2 : 1) + (4L << 30));
    }
}

public sealed record SectorImageSeal(long Bytes, string Sha256, string ImageSha256, string SourceIsoSha256, int ImageIndex,
    string Format)
{
    public void Validate(DeploymentSource source, DiskGeometry geometry, string authorizedImageSha256)
    {
        geometry.ValidateLegacy();
        if (Format != "raw" || Bytes != geometry.Bytes || ImageIndex != source.Edition.Index ||
            !SameHash(source.Sha256, SourceIsoSha256) || !SameHash(authorizedImageSha256, ImageSha256) ||
            Sha256 is not { Length: 64 } || !Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("O selo RAW não corresponde à origem, à imagem ou ao SSD autorizados.");
    }

    private static bool SameHash(string expected, string observed) =>
        expected is { Length: 64 } && expected.All(Uri.IsHexDigit) &&
        string.Equals(expected, observed, StringComparison.OrdinalIgnoreCase);
}
