using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.StorageLab;

internal sealed record AdaptationSource(string File, string Sha256, LegacyResizePlan Plan, FileStream Lease);

internal static partial class LabHost
{
    internal static async Task AdaptAsync(string emulator, string iso, string artifacts, string master,
        DeploymentImageSpec target, bool whpx)
    {
        target.Validate();
        emulator = RequireLocalFile(emulator, "qemu-system-x86_64.exe");
        var reportPath = RequireLocalFile(Path.Combine(Path.GetFullPath(master), "relatorio.json"), ".json");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var data = report.RootElement;
        var mode = target.BootFirmware == Firmware.Uefi ? "uefi" : "legacy";
        if (data.GetProperty("Mode").GetString() != mode || !data.GetProperty("Success").GetBoolean() ||
            !data.GetProperty("LayoutVerified").GetBoolean() || data.GetProperty("ImageIndex").GetInt32() != target.ImageIndex ||
            !string.Equals(data.GetProperty("IsoSha256").GetString(), target.IsoSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O mestre não pertence ao perfil autorizado.");
        if ((data.TryGetProperty("StockSha256", out var stock) ? stock.GetString() : null) != target.StockSha256)
            throw new InvalidDataException("O perfil Estoque do mestre diverge do destino.");
        using var media = OpenSequentialRead(RequireLocalFile(iso, ".iso"));
        var volume = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(artifacts))!);
        if (volume.AvailableFreeSpace < DeploymentImageSpec.RequiredTemporaryBytes(media.Length, includeClone: true))
            throw new IOException("Espaço temporário insuficiente para o overlay e a imagem consolidada.");
        if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(media)), target.IsoSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A ISO do ambiente de adaptação mudou depois da inspeção.");
        var layout = new LegacyResizePlan(new(data.GetProperty("VirtualBytes").GetInt64(), 512, 512, 0), target.Geometry);
        _ = layout.WindowsDeltaMiB();
        if (target.BootFirmware == Firmware.Uefi && layout.Target.Bytes < layout.Master.Bytes)
            throw new InvalidOperationException("A adaptação GPT permite apenas expansão nesta versão.");
        if (layout.Master.Bytes == layout.Target.Bytes)
            throw new InvalidOperationException("A capacidade do mestre já corresponde ao destino.");
        var path = RequireLocalFile(Path.Combine(Path.GetDirectoryName(reportPath)!, "target.qcow2"), ".qcow2");
        using var lease = OpenSequentialRead(path);
        var hash = VerifyBootImage(lease, layout.Master.Bytes);
        if (!data.GetProperty("Disks").EnumerateArray().Any(disk =>
            disk.GetProperty("File").GetString() == "target.qcow2" &&
            disk.GetProperty("AfterSha256").GetString() == hash))
            throw new InvalidDataException("O SHA-256 do mestre diverge do relatório.");
        await RunAsync(emulator, iso, artifacts, imageIndex: target.ImageIndex, legacy: target, useWhpx: whpx,
            adaptation: new(path, hash, layout, lease));
    }

    private static async Task FinishAdaptationAsync(string emulator, string overlay, DeploymentImageSpec spec,
        string run, AdaptationSource master)
    {
        // Resize the virtual container only after the guest has reduced and verified the NTFS partition.
        if (spec.BootFirmware == Firmware.Legacy)
            await VerifyLegacyLayoutAsync(emulator, overlay, spec, run, requireRecoveryType: true);
        if (master.Plan.WorkspaceBytes != spec.Geometry.Bytes)
            await ImageToolAsync(emulator, ["resize", "-f", "qcow2", "--shrink", overlay,
                spec.Geometry.Bytes.ToString(CultureInfo.InvariantCulture)]);
        var output = Path.Combine(run, "flattened.qcow2");
        try
        {
            Console.WriteLine("MD|stage|Consolidando a imagem adaptada sem dependência do mestre");
            await ImageToolAsync(emulator, ["convert", "-f", "qcow2", "-O", "qcow2", overlay, output]);
            await ImageToolAsync(emulator, ["compare", "-f", "qcow2", "-F", "qcow2", overlay, output]);
            using (var standalone = OpenSequentialRead(output))
                DeploymentImageSpec.ValidateStandaloneImage(standalone, spec.Geometry.Bytes);
            master.Lease.Position = 0;
            if (VerifyBootImage(master.Lease, master.Plan.Master.Bytes) != master.Sha256)
                throw new IOException("A imagem mestre mudou durante a adaptação.");
            File.Move(output, overlay, overwrite: true);
        }
        finally
        {
            File.Delete(output);
        }
    }
}

internal static partial class LabGuest
{
    internal static int ResizeLegacy(LegacyResizePlan plan, Firmware firmware = Firmware.Legacy)
    {
        StartGuest();
        bool uefi = firmware == Firmware.Uefi;
        int windowsPartition = uefi ? 3 : 2;
        int recoveryPartition = windowsPartition + 1;
        var targetLayout = PhysicalPlan.PreviewLayout(plan.Target.Bytes, firmware);
        var beforeLayout = PhysicalPlan.PreviewLayout(plan.Master.Bytes, firmware);
        var delta = (targetLayout[windowsPartition - 1].Size - beforeLayout[windowsPartition - 1].Size) >> 20;
        if (uefi && delta <= 0)
            throw new InvalidOperationException("A adaptação GPT exige expansão.");
        var capacity = plan.WorkspaceBytes;
        var protectedDisk = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        CheckBlocked("system", () => RequireTarget(protectedDisk, capacity));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        RequireTarget(target, capacity);

        const string recoveryVolume = @"R:\";
        const string winre = @"R:\Recovery\WindowsRE\Winre.wim";
        var letters = new[] { SystemVolume, WindowsVolume, recoveryVolume };
        if (DriveInfo.GetDrives().Any(drive => letters.Contains(drive.Name, StringComparer.OrdinalIgnoreCase)))
            throw new IOException("Letras reservadas ao ambiente virtual estão em uso.");
        var script = Path.Combine(Path.GetTempPath(), $"mdlab-adapt-{Guid.NewGuid():N}.txt");
        try
        {
            var mount = new List<string> { $"select disk {target.Number}", "select partition 1", "assign letter=S",
                $"select partition {windowsPartition}", "assign letter=W", $"select partition {recoveryPartition}" };
            if (!uefi)
                mount.Add("set id=07 override");
            mount.Add("assign letter=R");
            DiskPart("adapt-mount", mount.ToArray());
            RequireVolumes();
            if (!File.Exists(winre))
                throw new IOException("A adaptação requer uma imagem de recuperação válida no mestre.");
            var windows = new DriveInfo(WindowsVolume);
            long used = windows.TotalSize - windows.TotalFreeSpace;
            var windowsLayout = targetLayout[windowsPartition - 1];
            var recoveryLayout = targetLayout[recoveryPartition - 1];
            WriteLog($"DEPLOY:adapt-space used={used} planned={windowsLayout.Size}");
            if (windowsLayout.Size <= used)
                throw new IOException("A partição de destino não comporta o espaço usado pelo Windows.");
            var savedRecovery = Path.Combine(WindowsVolume, $"mdlab-recovery-{Guid.NewGuid():N}.wim");
            File.Copy(winre, savedRecovery);
            File.SetAttributes(savedRecovery, FileAttributes.Normal);
            RequireVolumes();
            var commands = new List<string> { $"select disk {target.Number}", $"select partition {recoveryPartition}" };
            if (uefi)
                commands.Add("remove letter=R");
            commands.AddRange(["delete partition override", "select volume W"]);
            if (delta < 0)
                commands.Add($"shrink desired={-delta} minimum={-delta}");
            else if (delta > 0)
                commands.Add($"extend size={delta}");
            commands.AddRange([$"select disk {target.Number}",
                $"create partition primary size={recoveryLayout.Size >> 20} offset={recoveryLayout.Offset >> 10}",
                "format quick fs=ntfs label=RECOVERY", "assign letter=R"]);
            DiskPart("adapt-layout", commands.ToArray());
            RequireVolumes();
            if (new DriveInfo(SystemVolume).DriveFormat != (uefi ? "FAT32" : "NTFS") ||
                new DriveInfo(WindowsVolume).DriveFormat != "NTFS" || new DriveInfo(recoveryVolume).DriveFormat != "NTFS")
                throw new IOException("A adaptação não confirmou os sistemas de arquivos esperados.");
            long ntfsBytes = new DriveInfo(WindowsVolume).TotalSize;
            if (ntfsBytes > windowsLayout.Size || windowsLayout.Size - ntfsBytes > (1L << 20))
                throw new IOException("O tamanho do NTFS não acompanha a partição Windows planejada.");
            Directory.CreateDirectory(Path.GetDirectoryName(winre)!);
            File.Copy(savedRecovery, winre);
            File.Delete(savedRecovery);
            RunTool("bcdboot", SystemTool("bcdboot.exe"), [Path.Combine(WindowsVolume, "Windows"), "/s", "S:", "/f", uefi ? "UEFI" : "BIOS", "/v"], RequireVolumes);
            if (!uefi)
            {
                var bootsect = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.CDRom)
                    .Select(drive => Path.Combine(drive.RootDirectory.FullName, "boot", "bootsect.exe")).Single(File.Exists);
                RunTool("bootsect", bootsect, ["/nt60", "S:", "/mbr"], RequireVolumes);
            }
            RunTool("bcd", SystemTool("bcdedit.exe"), ["/store", uefi ? @"S:\EFI\Microsoft\Boot\BCD" : @"S:\Boot\BCD", "/enum"], RequireVolumes);
            RunTool("recovery", @"W:\Windows\System32\ReAgentc.exe",
                ["/setreimage", "/path", Path.GetDirectoryName(winre)!, "/target", @"W:\Windows"], RequireVolumes);
            if (!File.Exists(uefi ? @"S:\EFI\Boot\bootx64.efi" : @"S:\bootmgr") || !File.Exists(uefi ? @"W:\Windows\System32\winload.efi" : @"W:\Windows\System32\winload.exe"))
                throw new IOException("Os arquivos de inicialização não foram encontrados após a adaptação.");
            DiskPart("recovery-type", uefi ?
                [$"select disk {target.Number}", $"select partition {recoveryPartition}", "remove letter=R", "set id=de94bba4-06d1-4d40-a16a-bfd50179d6ac", "gpt attributes=0x8000000000000001"] :
                [$"select disk {target.Number}", $"select partition {recoveryPartition}", "remove letter=R", "set id=27 override"]);
            WriteLog("DEPLOY:prepared");
            return 0;
        }
        finally
        {
            File.Delete(script);

        }

        void DiskPart(string stage, params string[] commands)
        {
            VerifyDisk(target);
            File.WriteAllLines(script, commands);
            RunTool(stage, SystemTool("diskpart.exe"), ["/s", script]);
        }

        void RequireVolumes()
        {
            VerifyDisk(target);
            if (letters.Any(root => VolumeDisk(root) != target.Number))
                throw new IOException("As partições deixaram de corresponder ao destino virtual do ensaio.");
        }
    }
}
