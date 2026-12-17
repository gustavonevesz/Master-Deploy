using MasterDeploy.Domain;

namespace MasterDeploy.Application;

public sealed record WindowsEdition(int Index, string Name, string EditionId, int Architecture, int Major, int Minor, int Build)
{
    public bool IsWindows10ProX64 => EditionId == "Professional" && Architecture == 9 &&
        Major == 10 && Minor == 0 && Build is >= 10240 and < 22000;
}

public sealed record DeploymentSource(string Path, string Sha256, long Bytes, string Image, WindowsEdition Edition);

public sealed record PhysicalPlan(Guid Id, DiskSnapshot Target, DeploymentSource Source, DateTimeOffset RequestedAt,
    Firmware BootFirmware = Firmware.Legacy, string? StockSha256 = null)
{
    public const long SystemBytes = 500L << 20;
    public const long RecoveryBytes = 2L << 30;
    public const long MinimumDiskBytes = 32L << 30;

    public static IReadOnlyList<PlannedPartition> PreviewLayout(long bytes, Firmware firmware = Firmware.Legacy)
    {
        const long alignment = 1L << 20;
        const long maxMbrBytes = 2_000L << 30;
        if (bytes < MinimumDiskBytes + SystemBytes + RecoveryBytes + alignment * 2 || bytes > maxMbrBytes)
            throw new InvalidOperationException("A capacidade é incompatível com o layout MBR deste perfil.");
        long available = bytes / alignment * alignment - alignment * 2;
        if (firmware == Firmware.Uefi)
        {
            const long efi = 260L << 20, msr = 16L << 20;
            long windowsOffset = alignment + efi + msr;
            long uefiWindows = available - efi - msr - RecoveryBytes;
            return
            [
                new("EFI", "FAT32", alignment, efi),
                new("MSR", "", alignment + efi, msr),
                new("Windows", "NTFS", windowsOffset, uefiWindows),
                new("Recuperação", "NTFS", windowsOffset + uefiWindows, RecoveryBytes)
            ];
        }
        if (firmware != Firmware.Legacy)
            throw new InvalidDataException("Firmware inválido.");
        var windowsBytes = available - SystemBytes - RecoveryBytes;
        return
        [
            new("Sistema ativa", "NTFS", alignment, SystemBytes),
            new("Windows", "NTFS", alignment + SystemBytes, windowsBytes),
            new("Recuperação", "NTFS", alignment + SystemBytes + windowsBytes, RecoveryBytes)
        ];
    }

    public void Validate(Guid session, DateTimeOffset now)
    {
        if (Id == Guid.Empty || Id != session || RequestedAt > now || now - RequestedAt >= TimeSpan.FromMinutes(5))
            throw new InvalidOperationException("A autorização expirou ou pertence a outra sessão. Revise o plano novamente.");
        _ = PreviewLayout(Target.Size, BootFirmware);
        if (StockSha256 is not null && !SectorImageSeal.IsSha256(StockSha256))
            throw new InvalidDataException("O perfil Estoque exige a identificação do pacote.");
        if (!Source.Edition.IsWindows10ProX64 || Source.Edition.Index <= 0 ||
            Source.Bytes <= 0 || Source.Sha256 is not { Length: 64 } || !Source.Sha256.All(Uri.IsHexDigit) ||
            Source.Image is not (@"sources\install.wim" or @"sources\install.esd"))
            throw new InvalidOperationException("O plano está fora do perfil Windows 10 Pro x64.");
    }

    public static WindowsEdition SelectEdition(IReadOnlyList<WindowsEdition> editions)
    {
        var matches = editions.Where(edition => edition.IsWindows10ProX64).ToArray();
        if (matches.Length != 1 || matches[0].Index <= 0 ||
            editions.Count(edition => edition.Index == matches[0].Index) != 1)
            throw new InvalidDataException("A ISO precisa conter uma única imagem Windows 10 Pro x64 com índice inequívoco.");
        return matches[0];
    }
}

public sealed class PhysicalSession(Guid id)
{
    private int consumed;

    public void Consume(PhysicalPlan plan, DateTimeOffset now)
    {
        plan.Validate(id, now);
        if (Interlocked.Exchange(ref consumed, 1) != 0)
            throw new InvalidOperationException("A solicitação desta sessão já foi utilizada.");
    }
}
