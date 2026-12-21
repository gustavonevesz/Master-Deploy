using System.IO.Compression;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.StorageLab;

internal sealed record StockSeed(string Archive, string? BaseImage, string? BaseSha256);

internal static partial class LabHost
{
    internal static async Task RunStockAsync(string emulator, string iso, string work, DeploymentImageSpec spec,
        bool whpx, string package, string baseImage, string baseHash)
    {
        var archive = RequireLocalFile(Path.GetFullPath(package), ".zip");
        using var stock = OpenSequentialRead(archive);
        if (Convert.ToHexString(await SHA256.HashDataAsync(stock)) != spec.StockSha256)
            throw new InvalidDataException("O pacote Estoque diverge do manifesto da instalação.");

        string? image = baseImage.Length == 0 ? null : RequireLocalFile(Path.GetFullPath(baseImage), ".qcow2");
        using var master = image is null ? null : OpenSequentialRead(image);
        if (master is not null && VerifyBootImage(master, spec.Geometry.Bytes) != baseHash)
            throw new InvalidDataException("O mestre Windows básico diverge da imagem verificada.");
        Console.WriteLine(image is null ? "MD|stage|Preparando Windows e o pacote Estoque" :
            "MD|stage|Adicionando Estoque a uma cópia virtual do Windows básico");
        await RunAsync(emulator, iso, work, imageIndex: spec.ImageIndex, legacy: spec, useWhpx: whpx,
            stock: new(archive, image, image is null ? null : baseHash));
    }

    private static async Task FlattenStockAsync(string emulator, string target, long capacity, string run)
    {
        var flattened = Path.Combine(run, "flattened.qcow2");
        await ImageToolAsync(emulator, ["convert", "-f", "qcow2", "-O", "qcow2", target, flattened]);
        using (var standalone = OpenSequentialRead(flattened))
            DeploymentImageSpec.ValidateStandaloneImage(standalone, capacity);
        await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "qcow2", target, flattened]);
        File.Move(flattened, target, overwrite: true);
    }
}

internal static partial class LabGuest
{
    private static string StockArchive() =>
        Path.Combine((Environment.GetEnvironmentVariable("MDLAB_SOURCE") ?? "X:") + @"\", "STOCK.ZIP");

    internal static int StageStockOnPreparedImage(long capacity, Firmware firmware)
    {
        StartGuest();
        var protectedDisk = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        CheckBlocked("system", () => RequireTarget(protectedDisk, capacity));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        RequireTarget(target, capacity);
        if (Directory.Exists(WindowsVolume))
            throw new IOException("A letra do Windows virtual já está em uso.");

        var script = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(script, [$"select disk {target.Number}",
                $"select partition {(firmware == Firmware.Uefi ? 3 : 2)}", "assign letter=W"]);
            VerifyDisk(target);
            RunTool("stock-mount", SystemTool("diskpart.exe"), ["/s", script]);
        }
        finally { File.Delete(script); }
        StageStock(() =>
        {
            VerifyDisk(target);
            if (VolumeDisk(WindowsVolume) != target.Number)
                throw new IOException("O Windows virtual perdeu o vínculo com o destino.");
        }, StockArchive());
        WriteLog("DEPLOY:prepared");
        return 0;
    }

    private static void StageStock(Action verifyVolume, string archive)
    {
        const string destination = @"W:\Program Files\Master Health Estoque";
        const string panther = @"W:\Windows\Panther";
        verifyVolume();
        if (!File.Exists(@"W:\Windows\System32\Config\SYSTEM") || Directory.Exists(destination) ||
            new[] { panther, Path.Combine(panther, "Unattend"), @"W:\Windows\System32\Sysprep" }
                .Any(folder => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*unattend.xml").Any()))
            throw new IOException("O Windows virtual precisa estar generalizado, com o OOBE livre para o perfil Estoque.");
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Any(entry => entry.Name.Length == 0 || entry.FullName != entry.Name ||
            Path.GetExtension(entry.Name).ToLowerInvariant() is not (".ps1" or ".json" or ".xml" or ".msi" or ".exe" or ".jpg" or ".jpeg" or ".bmp" or ".png")) ||
            new DriveInfo(WindowsVolume).AvailableFreeSpace < zip.Entries.Sum(entry => entry.Length) + (4L << 30))
            throw new IOException("O pacote Estoque exige arquivos simples e espaço suficiente no Windows virtual.");
        Directory.CreateDirectory(destination);
        foreach (var entry in zip.Entries)
        {
            verifyVolume();
            entry.ExtractToFile(Path.Combine(destination, entry.Name));
        }
        if (new[] { "catalog.json", "Start-Stock.ps1", "Invoke-MasterHealthStock.ps1" }
            .Any(file => !File.Exists(Path.Combine(destination, file))))
            throw new InvalidDataException("O pacote Estoque está incompleto.");

        verifyVolume();
        Directory.CreateDirectory(panther);
        File.WriteAllText(Path.Combine(panther, "Unattend.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <FirstLogonCommands>
                    <SynchronousCommand wcm:action="add">
                      <Order>1</Order>
                      <Description>Master Health Estoque</Description>
                      <RequiresUserInput>true</RequiresUserInput>
                      <CommandLine>cmd.exe /d /c powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%ProgramFiles%\Master Health Estoque\Start-Stock.ps1" -Interactive</CommandLine>
                    </SynchronousCommand>
                  </FirstLogonCommands>
                </component>
              </settings>
            </unattend>
            """);
        verifyVolume();
        using var volume = CreateFileW(@"\\.\W:", GenericWrite, 3, 0, 3, 0, 0);
        if (volume.IsInvalid || !FlushFileBuffers(volume))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao persistir a preparação do Estoque no Windows virtual.");
        WriteLog("DEPLOY:stock-staged");
    }
}
