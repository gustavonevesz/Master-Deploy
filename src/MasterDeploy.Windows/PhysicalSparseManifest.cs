using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

internal sealed class PhysicalSparseManifest : IDisposable
{
    private const int MaximumBytes = 32 << 20;
    private readonly FileStream file;

    private PhysicalSparseManifest(FileStream file, string sha256, SparseCloneSeal seal)
    {
        this.file = file;
        Sha256 = sha256;
        Seal = seal;
    }

    internal string Sha256 { get; }
    internal SparseCloneSeal Seal { get; }
    internal SafeFileHandle Handle => file.SafeFileHandle;

    internal static PhysicalSparseManifest Open(string path, SectorImageSeal raw, DiskGeometry geometry)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selecione um mapa JSON local.");

        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length is <= 0 or > MaximumBytes)
                throw new InvalidDataException("O tamanho do mapa selado é inválido.");
            byte[] contents = new byte[(int)file.Length];
            file.ReadExactly(contents);
            var seal = JsonSerializer.Deserialize<SparseCloneSeal>(contents)
                ?? throw new InvalidDataException("O mapa selado está vazio.");
            SectorTransfer.ValidateSparseSeal(seal, geometry.LogicalSector);
            if (seal.Bytes != geometry.Bytes || !seal.RawSha256.Equals(raw.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("O mapa selado diverge do RAW ou da capacidade autorizada.");
            return new(file, Convert.ToHexString(SHA256.HashData(contents)), seal);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Dispose() => file.Dispose();
}
