using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text.RegularExpressions;
using MasterDeploy.Application;

namespace MasterDeploy.StorageLab;

internal static partial class LabGuest
{
    internal const long DeployDiskBytes = 48L * 1024 * 1024 * 1024;
    private const string SystemVolume = @"S:\";
    private const string WindowsVolume = @"W:\";

    internal static int Deploy(int imageIndex, bool useWinPeImage = false, long? legacyBytes = null)
    {
        StartGuest();
        long capacity = legacyBytes ?? DeployDiskBytes;
        var layout = legacyBytes.HasValue ? PhysicalPlan.PreviewLayout(capacity) : null;
        var protectedDisk = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        CheckBlocked("system", () => RequireTarget(protectedDisk, capacity));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        RequireTarget(target, capacity);

        var sourceNames = useWinPeImage ? new[] { "boot.wim" } : new[] { "install.esd", "install.wim" };
        var media = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.CDRom)
            .SelectMany(drive => sourceNames
                .Select(name => Path.Combine(drive.RootDirectory.FullName, "sources", name)))
            .Where(File.Exists).Single();
        RunTool("image-info", SystemTool("dism.exe"),
            ["/English", "/Get-ImageInfo", $"/ImageFile:{media}", $"/Index:{imageIndex}"]);

        if (DriveInfo.GetDrives().Any(drive => drive.Name is SystemVolume or WindowsVolume || layout is not null && drive.Name == @"R:\"))
            throw new IOException("As letras reservadas para o ensaio estão em uso.");

        var script = Path.Combine(Path.GetTempPath(), $"mdlab-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(script, layout is null ?
            [
                $"select disk {target.Number}", "clean", "convert mbr", "create partition primary size=550",
                "format quick fs=ntfs label=LAB_SYSTEM", "active", "assign letter=S",
                "create partition primary", "format quick fs=ntfs label=LAB_WINDOWS", "assign letter=W"
            ] :
            [
                $"select disk {target.Number}", "clean", "convert mbr",
                $"create partition primary size={layout[0].Size >> 20} offset={layout[0].Offset >> 10}",
                "format quick fs=ntfs label=SYSTEM", "active", "assign letter=S",
                $"create partition primary size={layout[1].Size >> 20} offset={layout[1].Offset >> 10}",
                "format quick fs=ntfs label=WINDOWS", "assign letter=W",
                $"create partition primary size={layout[2].Size >> 20} offset={layout[2].Offset >> 10}",
                "format quick fs=ntfs label=RECOVERY", "assign letter=R"
            ]);
            VerifyDisk(target);
            RunTool("partitions", SystemTool("diskpart.exe"), ["/s", script]);
        }
        finally
        {
            File.Delete(script);
        }

        void VerifyVolumes()
        {
            VerifyDisk(target);
            if (VolumeDisk(SystemVolume) != target.Number || VolumeDisk(WindowsVolume) != target.Number ||
                layout is not null && VolumeDisk(@"R:\") != target.Number)
                throw new IOException("As partições do ensaio perderam o vínculo com o destino.");
        }

        try
        {
            RunTool("apply", SystemTool("dism.exe"),
                ["/English", "/Apply-Image", $"/ImageFile:{media}", $"/Index:{imageIndex}", $"/ApplyDir:{WindowsVolume}"],
                VerifyVolumes);
        }
        catch (DestinationLostException error)
        {
            WriteLog($"DEPLOY:target-lost {error.InnerException?.Message}");
            var spare = Find(SpareSerial, TimeSpan.FromSeconds(60));
            CheckBlocked("replacement", () => RequireTarget(spare, capacity));
            WriteLog($"DEPLOY:swap-stopped disk={spare.Number} expected={target.Number}");
            return 0;
        }

        VerifyVolumes();
        if (useWinPeImage)
        {
            RunTool("target-path", SystemTool("dism.exe"), ["/English", $"/Image:{WindowsVolume}", @"/Set-TargetPath:X:\"],
                VerifyVolumes);
        }
        RunTool("bcdboot", SystemTool("bcdboot.exe"),
            [Path.Combine(WindowsVolume, "Windows"), "/s", "S:", "/f", "BIOS", "/v"]);
        VerifyVolumes();
        var bootsect = Path.Combine(Path.GetPathRoot(media)!, "boot", "bootsect.exe");
        RunTool("bootsect", bootsect, ["/nt60", "S:", "/mbr"]);
        VerifyVolumes();
        RunTool("bcd", SystemTool("bcdedit.exe"), ["/store", @"S:\Boot\BCD", "/enum"]);
        if (layout is not null)
        {
            if (new[] { SystemVolume, WindowsVolume, @"R:\" }.Any(root => new DriveInfo(root).DriveFormat != "NTFS"))
                throw new IOException("O convidado não confirmou NTFS nas três partições do plano.");
            if (!File.Exists(@"S:\bootmgr") || !File.Exists(@"S:\Boot\BCD") || !File.Exists(@"W:\Windows\System32\winload.exe"))
                throw new IOException("A implantação não contém bootmgr, BCD e winload.exe.");
            ConfigureRecovery(target, script, VerifyVolumes);
        }
        WriteLog("DEPLOY:prepared");
        return 0;
    }

    private static void ConfigureRecovery(DiskIdentity target, string script, Action verifyVolumes)
    {
        const string winre = @"W:\Windows\System32\Recovery\Winre.wim";
        const string recovery = @"R:\Recovery\WindowsRE";
        const string reagent = @"W:\Windows\System32\ReAgentc.exe";
        if (!File.Exists(winre) || !File.Exists(reagent))
        {
            WriteLog("DEPLOY:recovery-unavailable");
            return;
        }
        verifyVolumes();
        try
        {
            Directory.CreateDirectory(recovery);
            File.Copy(winre, Path.Combine(recovery, "Winre.wim"));
            RunTool("recovery", reagent, ["/setreimage", "/path", recovery, "/target", @"W:\Windows"], verifyVolumes);
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            verifyVolumes();
            WriteLog($"DEPLOY:recovery-warning {error.Message.ReplaceLineEndings(" ")}");
            return;
        }
        try
        {
            File.WriteAllLines(script, [$"select disk {target.Number}", "select partition 3", "remove letter=R", "set id=27"]);
            verifyVolumes();
            RunTool("recovery-type", SystemTool("diskpart.exe"), ["/s", script]);
        }
        finally { File.Delete(script); }
    }

    private static void VerifyDisk(DiskIdentity target)
    {
        using var handle = Open(target.Number, GenericRead);
        RequireIdentity(handle, target, target.Number);
    }

    private static int VolumeDisk(string root)
    {
        const uint getVolumeDiskExtents = 0x00560000;
        using var handle = CreateFileW($@"\\.\{root[..2]}", 0, 3, 0, 3, 0, 0);
        var output = new byte[64];
        if (handle.IsInvalid || !DeviceIoControl(handle, getVolumeDiskExtents, null, 0, output, output.Length, out var used, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Falha ao consultar o volume {root}.");
        if (used < 32 || BinaryPrimitives.ReadInt32LittleEndian(output) != 1)
            throw new IOException($"O volume {root} precisa ter uma extensão de disco.");
        return BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(8));
    }

    private static string SystemTool(string executable) => Path.Combine(Environment.SystemDirectory, executable);

    private static void RunTool(string stage, string executable, string[] arguments, Action? revalidate = null)
    {
        revalidate?.Invoke();
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        foreach (var argument in arguments)
            Console.WriteLine($"{stage} {argument}");

        using var process = Process.Start(info) ?? throw new IOException($"Não foi possível iniciar {stage}.");
        var stdout = ReadToolOutputAsync(process.StandardOutput, stage);
        var stderr = process.StandardError.ReadToEndAsync();
        WriteLog($"DEPLOY:{stage}-start");
        try
        {
            while (!process.WaitForExit(500))
                revalidate?.Invoke();
            revalidate?.Invoke();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (!process.WaitForExit(10000))
                throw new IOException($"O processo {stage} permaneceu ativo após a perda do alvo.", error);
            throw new DestinationLostException(error);
        }
        finally
        {
            if (process.HasExited)
            {
                Console.WriteLine(stdout.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
                Console.Error.WriteLine(stderr.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
                WriteLog($"DEPLOY:{stage}-exit {process.ExitCode}");
            }
        }

        if (process.ExitCode != 0)
            throw new IOException($"{stage} encerrou com código {process.ExitCode}.");
    }

    private static async Task<string> ReadToolOutputAsync(StreamReader reader, string stage)
    {
        var output = new System.Text.StringBuilder();
        int lastPercent = -1;
        while (await reader.ReadLineAsync() is { } line)
        {
            output.AppendLine(line);
            if (stage != "apply")
                continue;
            var match = Regex.Match(line, @"(\d{1,3}(?:\.\d+)?)%");
            if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double value) && value is >= 0 and <= 100 && (int)value > lastPercent)
            {
                lastPercent = (int)value;
                WriteLog($"DEPLOY:apply-percent {lastPercent}");
            }
        }
        return output.ToString();
    }

    private sealed class DestinationLostException(Exception error) : IOException("O disco autorizado foi perdido durante a aplicação.", error);
}
