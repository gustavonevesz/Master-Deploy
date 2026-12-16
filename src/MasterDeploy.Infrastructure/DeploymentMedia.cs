using System.Buffers.Binary;
using System.Xml;
using System.Xml.Linq;
using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Streams;
using DiscUtils.Udf;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.Infrastructure;

public static class DeploymentMedia
{
    public static async Task<DeploymentSource> InspectAsync(string path, CancellationToken cancellationToken,
        IsoInspection? cached = null, Firmware firmware = Firmware.Legacy)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selecione uma ISO em um caminho local.");
        await using var iso = IsoHash.OpenRead(path);
        // This is a desktop cache hint. The elevated helper validates the ISO without it.
        var hash = MatchesCachedInspection(iso, cached)
            ? new IsoHashResult(cached!.Bytes, cached.Sha256, null)
            : await IsoHash.HashAsync(iso, null, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        iso.Position = 0;
        using var disk = SparseStream.FromStream(iso, Ownership.None);
        var udf = UdfReader.Detect(disk);
        if (!udf && !CDReader.Detect(disk))
            throw new InvalidDataException("A ISO não contém um sistema de arquivos reconhecido.");
        disk.Position = 0;
        using DiscFileSystem image = udf ? new UdfReader(disk) : new CDReader(disk, joliet: true);
        var requiredBootFile = firmware switch
        {
            Firmware.Legacy => @"boot\bootsect.exe",
            Firmware.Uefi => @"efi\boot\bootx64.efi",
            _ => throw new InvalidDataException("Firmware inválido.")
        };
        if (!image.FileExists(requiredBootFile) || !image.FileExists("setup.exe"))
            throw new InvalidDataException("A ISO não inclui a inicialização para o firmware escolhido.");
        var payloads = new[] { @"sources\install.wim", @"sources\install.esd" }.Where(image.FileExists).ToArray();
        if (payloads.Length != 1)
            throw new InvalidDataException("É necessário encontrar exatamente um install.wim ou install.esd.");
        using var payload = image.OpenFile(payloads[0], FileMode.Open, FileAccess.Read);
        var edition = PhysicalPlan.SelectEdition(ReadEditions(payload));
        return new(Path.GetFullPath(path), hash.Sha256, hash.Bytes, payloads[0], edition);
    }

    internal static bool MatchesCachedInspection(FileStream iso, IsoInspection? cached) =>
        cached is { Sha256.Length: 64, StructureIssue: null, Bytes: > 0 } &&
        cached.Sha256.All(Uri.IsHexDigit) && iso.Length == cached.Bytes &&
        File.GetLastWriteTimeUtc(iso.SafeFileHandle).Ticks == cached.ModifiedUtcTicks;

    public static IReadOnlyList<WindowsEdition> ReadEditions(Stream payload)
    {
        // The WIM file header locates the uncompressed XML metadata resource, including in solid ESD media.
        Span<byte> header = stackalloc byte[96];
        payload.ReadExactly(header);
        if (!header[..8].SequenceEqual("MSWIM\0\0\0"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[40..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[42..]) != 1)
            throw new InvalidDataException("A imagem WIM ou ESD é inválida ou está dividida em partes.");
        var size = BinaryPrimitives.ReadUInt64LittleEndian(header[72..]) & 0x00ff_ffff_ffff_ffffUL;
        var offset = BinaryPrimitives.ReadInt64LittleEndian(header[80..]);
        var fullSize = BinaryPrimitives.ReadUInt64LittleEndian(header[88..]);
        if (size != fullSize || size is 0 or > 8 * 1024 * 1024 || (header[79] & 4) != 0 ||
            offset < header.Length || offset > payload.Length || (long)size > payload.Length - offset)
            throw new InvalidDataException("Os metadados da WIM ou ESD estão ausentes ou usam um formato incompatível.");

        payload.Position = offset;
        var buffer = new byte[(int)size];
        payload.ReadExactly(buffer);
        using var xml = XmlReader.Create(new MemoryStream(buffer), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = buffer.Length
        });
        var root = XDocument.Load(xml).Root;
        if (root?.Name != "WIM")
            throw new InvalidDataException("O catálogo de edições da imagem é inválido.");

        var editions = root.Elements("IMAGE").Select(image =>
        {
            var windows = image.Element("WINDOWS");
            var version = windows?.Element("VERSION");
            return new WindowsEdition((int?)image.Attribute("INDEX") ?? 0,
                (string?)image.Element("NAME") ?? "", (string?)windows?.Element("EDITIONID") ?? "",
                (int?)windows?.Element("ARCH") ?? -1, (int?)version?.Element("MAJOR") ?? 0,
                (int?)version?.Element("MINOR") ?? 0, (int?)version?.Element("BUILD") ?? 0);
        }).ToArray();
        if (editions.Length != BinaryPrimitives.ReadInt32LittleEndian(header[44..]) ||
            editions.Any(edition => edition.Index <= 0) ||
            editions.Select(edition => edition.Index).Distinct().Count() != editions.Length)
            throw new InvalidDataException("A lista de índices da imagem está incompleta ou é ambígua.");
        return editions;
    }
}
