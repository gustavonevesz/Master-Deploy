using System.Buffers.Binary;
using MasterDeploy.Domain;

namespace MasterDeploy.Application;

public sealed record DiskGeometry(long Bytes, int LogicalSector, int PhysicalSector, int AlignmentOffset)
{
    public void ValidateLegacy() => Validate(Firmware.Legacy);

    public void Validate(Firmware firmware)
    {
        if (LogicalSector != 512 || PhysicalSector != 512 || AlignmentOffset != 0 ||
            Bytes <= 0 || Bytes % LogicalSector != 0)
            throw new InvalidDataException("O perfil homologável exige setores lógicos e físicos de 512 bytes, alinhados.");
        _ = PhysicalPlan.PreviewLayout(Bytes, firmware);
    }
}

public sealed record DeploymentImageSpec(DiskGeometry Geometry, int ImageIndex, string IsoSha256,
    Firmware BootFirmware = Firmware.Legacy, string? StockSha256 = null)
{
    public IReadOnlyList<PlannedPartition> Layout => PhysicalPlan.PreviewLayout(Geometry.Bytes, BootFirmware);

    public void Validate()
    {
        Geometry.Validate(BootFirmware);
        if (ImageIndex <= 0 || IsoSha256 is not { Length: 64 } || !IsoSha256.All(Uri.IsHexDigit) ||
            StockSha256 is not null && !SectorImageSeal.IsSha256(StockSha256))
            throw new InvalidDataException("A identificação da ISO e o índice do Windows são obrigatórios.");
    }

    public static void ValidateStandaloneImage(Stream image, long capacity)
    {
        Span<byte> header = stackalloc byte[104];
        image.ReadExactly(header);
        const ulong externalDataFile = 1UL << 2;
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x514649fb ||
            BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 3 ||
            BinaryPrimitives.ReadUInt64BigEndian(header[8..]) != 0 ||
            BinaryPrimitives.ReadUInt64BigEndian(header[24..]) != (ulong)capacity ||
            (BinaryPrimitives.ReadUInt64BigEndian(header[72..]) & externalDataFile) != 0)
            throw new IOException("O motor requer uma imagem QCOW2 autônoma com a capacidade prevista.");
        image.Position = 0;
    }

    public static void ValidateGptSignatures(Stream image, long capacity)
    {
        const int sector = 512;
        if (!image.CanSeek || image.Length != capacity || capacity < 3 * sector || capacity % sector != 0)
            throw new InvalidDataException("A imagem GPT precisa cobrir a capacidade autorizada.");
        Span<byte> header = stackalloc byte[sector];
        image.Position = 0;
        image.ReadExactly(header);
        if (header[450] != 0xee || !header[^2..].SequenceEqual(new byte[] { 0x55, 0xaa }))
            throw new InvalidDataException("O MBR protetor da imagem GPT é inválido.");
        image.ReadExactly(header);
        long backupSector = capacity / sector - 1;
        if (!header[..8].SequenceEqual("EFI PART"u8) ||
            BinaryPrimitives.ReadInt64LittleEndian(header[24..]) != 1 ||
            BinaryPrimitives.ReadInt64LittleEndian(header[32..]) != backupSector)
            throw new InvalidDataException("O cabeçalho GPT primário diverge do destino.");
        image.Position = capacity - sector;
        image.ReadExactly(header);
        if (!header[..8].SequenceEqual("EFI PART"u8) ||
            BinaryPrimitives.ReadInt64LittleEndian(header[24..]) != backupSector ||
            BinaryPrimitives.ReadInt64LittleEndian(header[32..]) != 1)
            throw new InvalidDataException("O cabeçalho GPT de backup diverge do destino.");
        image.Position = 0;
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

public sealed record LegacyResizePlan(DiskGeometry Master, DiskGeometry Target)
{
    public long WorkspaceBytes => Math.Max(Master.Bytes, Target.Bytes);

    public long WindowsDeltaMiB()
    {
        Master.ValidateLegacy();
        Target.ValidateLegacy();
        var before = PhysicalPlan.PreviewLayout(Master.Bytes);
        var after = PhysicalPlan.PreviewLayout(Target.Bytes);
        return (after[1].Size - before[1].Size) >> 20;
    }
}

public sealed record SectorImageSeal(long Bytes, string Sha256, string ImageSha256, string SourceIsoSha256, int ImageIndex,
    string Format, Firmware BootFirmware = Firmware.Legacy, string? StockSha256 = null)
{
    public void Validate(DeploymentSource source, DiskGeometry geometry, string authorizedImageSha256,
        Firmware firmware = Firmware.Legacy, string? stockSha256 = null)
    {
        geometry.Validate(firmware);
        if (BootFirmware != firmware || StockSha256 != stockSha256 || stockSha256 is not null && !IsSha256(stockSha256) ||
            Format != "raw" || Bytes != geometry.Bytes || ImageIndex != source.Edition.Index ||
            !SameHash(source.Sha256, SourceIsoSha256) || !SameHash(authorizedImageSha256, ImageSha256) ||
            Sha256 is not { Length: 64 } || !Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("O selo RAW não corresponde à origem, à imagem ou ao SSD autorizados.");
    }

    private static bool SameHash(string expected, string observed) =>
        IsSha256(expected) &&
        string.Equals(expected, observed, StringComparison.OrdinalIgnoreCase);

    internal static bool IsSha256(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
