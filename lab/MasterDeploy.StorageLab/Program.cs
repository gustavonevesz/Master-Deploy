using DiscUtils.Iso9660;
using MasterDeploy.Domain;

namespace MasterDeploy.StorageLab;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["sparse-seal", var raw, var rawHash, var manifest]:
                    LabSparseClone.Seal(raw, rawHash, manifest);
                    return 0;
                case ["sparse-clone", var rawSource, var manifestFile, var manifestHash, var cloneArtifacts]:
                    LabSparseClone.Clone(rawSource, manifestFile, manifestHash, cloneArtifacts);
                    return 0;
                case ["boot-sparse" or "winre-sparse", var bootQemu, var bootRun, var bootManifest, var bootManifestHash]:
                    LabHost.BootSparseAsync(bootQemu, bootRun, bootManifest, bootManifestHash, recovery: args[0] == "winre-sparse").GetAwaiter().GetResult();
                    return 0;
                case ["sparse-check", var checkArtifacts]:
                    LabSparseClone.CheckFixtures(checkArtifacts);
                    return 0;
                case ["bench-source-validation", var sourceArtifacts]:
                    Console.WriteLine(LabSparseBenchmark.RunSourceValidation(sourceArtifacts));
                    return 0;
                case ["measure-validated-source", var measuredRaw, var measuredMap, var expectedMapHash]:
                    LabSparseClone.MeasureSealedSource(measuredRaw, measuredMap, expectedMapHash);
                    return 0;
                case ["bench-sparse", var benchmarkArtifacts]:
                    Console.WriteLine(LabSparseBenchmark.RunAsync(benchmarkArtifacts).GetAwaiter().GetResult());
                    return 0;
                case ["run", var qemu, var windowsIso, var artifacts]:
                    LabHost.RunAsync(qemu, windowsIso, artifacts).GetAwaiter().GetResult();
                    return 0;
                case ["guest"]:
                    return LabGuest.Run();
                case ["copy-swap", var qemu, var windowsIso, var artifacts]:
                    LabHost.RunAsync(qemu, windowsIso, artifacts, copyImage: true).GetAwaiter().GetResult();
                    return 0;
                case ["clone" or "clone-swap", var qemu, var windowsIso, var artifacts, var deployment]:
                    LabHost.RunCloneAsync(qemu, windowsIso, artifacts, deployment, args[0] == "clone-swap")
                        .GetAwaiter().GetResult();
                    return 0;
                case ["legacy" or "legacy-whpx" or "uefi" or "uefi-whpx", var qemu, var iso, var workspace, var indexText, var bytesText, var hash, ..]
                    when args.Length is 7 or 11 && int.TryParse(indexText, out var selectedIndex) && long.TryParse(bytesText, out var selectedBytes):
                    var spec = new MasterDeploy.Application.DeploymentImageSpec(new(selectedBytes, 512, 512, 0), selectedIndex, hash,
                        args[0].StartsWith("uefi", StringComparison.Ordinal) ? Firmware.Uefi : Firmware.Legacy, args.Length == 11 ? args[8] : null);
                    spec.Validate();
                    iso = Path.GetFullPath(iso);
                    using (var source = LabHost.OpenSequentialRead(iso))
                    {
                        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source)) != hash)
                            throw new IOException("A ISO mudou depois da pré-verificação.");
                        var whpx = args[0].EndsWith("-whpx", StringComparison.Ordinal);
                        if (spec.StockSha256 is null)
                            LabHost.RunAsync(qemu, iso, workspace, imageIndex: spec.ImageIndex, legacy: spec, useWhpx: whpx).GetAwaiter().GetResult();
                        else
                            LabHost.RunStockAsync(qemu, iso, workspace, spec, whpx, args[7], args[9], args[10]).GetAwaiter().GetResult();
                    }
                    return 0;
                case ["adapt" or "adapt-whpx" or "adapt-uefi" or "adapt-uefi-whpx", var qemu, var iso, var workspace, var master, var targetText, var isoHash, var indexText, ..]
                    when args.Length is 8 or 9 && long.TryParse(targetText, out var targetBytes) && int.TryParse(indexText, out var targetIndex):
                    LabHost.AdaptAsync(qemu, iso, workspace, master,
                        new(new(targetBytes, 512, 512, 0), targetIndex, isoHash, args[0].StartsWith("adapt-uefi", StringComparison.Ordinal) ? Firmware.Uefi : Firmware.Legacy, args.Length == 9 ? args[8] : null), args[0].EndsWith("-whpx", StringComparison.Ordinal)).GetAwaiter().GetResult();
                    return 0;
                case ["guest-adapt" or "guest-adapt-uefi", var masterText, var targetText]
                    when long.TryParse(masterText, out var masterBytes) && long.TryParse(targetText, out var targetBytes):
                    return LabGuest.ResizeLegacy(new(new(masterBytes, 512, 512, 0), new(targetBytes, 512, 512, 0)), args[0] == "guest-adapt-uefi" ? Firmware.Uefi : Firmware.Legacy);
                case ["guest-legacy" or "guest-uefi", var indexText, var bytesText]
                    when int.TryParse(indexText, out var selectedIndex) && long.TryParse(bytesText, out var selectedBytes):
                    return LabGuest.Deploy(selectedIndex, plannedBytes: selectedBytes,
                        firmware: args[0] == "guest-uefi" ? Firmware.Uefi : Firmware.Legacy);
                case ["guest-stock", "legacy" or "uefi", var stockBytes] when long.TryParse(stockBytes, out var stockCapacity):
                    return LabGuest.StageStockOnPreparedImage(stockCapacity, args[1] == "uefi" ? Firmware.Uefi : Firmware.Legacy);
                case ["clone-whpx", var qemu, var windowsIso, var workspace, var deployment]:
                    LabHost.RunCloneAsync(qemu, windowsIso, workspace, deployment, swap: false, useWhpx: true)
                        .GetAwaiter().GetResult();
                    return 0;
                case ["guest-clone" or "guest-clone-swap", var bytesText] when long.TryParse(bytesText, out var selectedBytes):
                    return LabGuest.TransferPreparedImage(args[0] == "guest-clone-swap", selectedBytes);
                case ["guest-clone" or "guest-clone-swap"]:
                    return LabGuest.TransferPreparedImage(args[0] == "guest-clone-swap");
                case ["guest-copy-swap"]:
                    return LabGuest.RunImageCopy();
                case ["deploy" or "deploy-swap", var qemu, var windowsIso, var artifacts, var index]
                    when int.TryParse(index, out var imageIndex) && imageIndex > 0:
                    LabHost.RunAsync(qemu, windowsIso, artifacts, imageIndex, args[0] == "deploy-swap")
                        .GetAwaiter().GetResult();
                    return 0;
                case ["guest-deploy", var index] when int.TryParse(index, out var imageIndex) && imageIndex > 0:
                    return LabGuest.Deploy(imageIndex);
                case ["smoke", var qemu, var windowsIso, var artifacts]:
                    LabHost.RunAsync(qemu, windowsIso, artifacts, 1, useWinPeImage: true).GetAwaiter().GetResult();
                    return 0;
                case ["guest-smoke"]:
                    return LabGuest.Deploy(1, useWinPeImage: true);
                case ["materialize-raw", var qemu, var run]:
                    LabHost.MaterializeRawAsync(qemu, run).GetAwaiter().GetResult();
                    return 0;
                case ["materialize-sparse", var sparseQemu, var sparseRun]:
                    LabHost.MaterializeRawAsync(sparseQemu, sparseRun, includeMap: true).GetAwaiter().GetResult();
                    return 0;
                case ["materialize-sparse", var sparseQemu, var sparseRun, var sparseOutput]:
                    LabHost.MaterializeRawAsync(sparseQemu, sparseRun, sparseOutput, includeMap: true).GetAwaiter().GetResult();
                    return 0;
                case ["materialize-raw", var rawQemu, var rawRun, var rawOutput]:
                    LabHost.MaterializeRawAsync(rawQemu, rawRun, rawOutput).GetAwaiter().GetResult();
                    return 0;
                case ["boot" or "boot-whpx", var qemu, var run]:
                    LabHost.BootAsync(qemu, run, useWhpx: args[0] == "boot-whpx").GetAwaiter().GetResult();
                    return 0;
                default:
                    Console.Error.WriteLine("Uso: MasterDeploy.StorageLab run|copy-swap|smoke|deploy|deploy-swap <qemu.exe> <Windows.iso> <artifacts> [índice]");
                    Console.Error.WriteLine("Uso: MasterDeploy.StorageLab boot|boot-whpx <qemu.exe> <pasta do ensaio smoke, deploy ou clone>");
                    Console.Error.WriteLine("Uso: MasterDeploy.StorageLab clone|clone-swap <qemu.exe> <Windows.iso> <artifacts> <pasta deploy>");
                    return 2;
            }
        }
        catch (Exception error)
        {
            LabGuest.TryLogFailure(error.Message);
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    internal static void BuildSeedIso(string path, string guestCommand, bool includeFixtures, string? extentMap = null, string? stockArchive = null)
    {
        const string unattended = """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend"
                      xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64"
                           publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <RunSynchronous>
                    <RunSynchronousCommand wcm:action="add">
                      <Order>1</Order>
                      <Path>cmd.exe /c for %d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do @if exist %d:\MDLAB.TAG call %d:\STARTLAB.CMD %d:</Path>
                    </RunSynchronousCommand>
                  </RunSynchronous>
                </component>
              </settings>
            </unattend>
            """;
        const string launcher = """
            @echo off
            set "LOG="
            for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do if exist %%d:\TRACE.TAG set "LOG=%%d:\GUEST.LOG"
            if not defined LOG exit /b 3
            echo LAB:bootstrap> "%LOG%"
            set "MDLAB_TRACE=%LOG%"
            set "MDLAB_SOURCE=%~1"
            "%~1\MasterDeploy.StorageLab.exe" guest > "%LOG%.ERR" 2>&1
            echo LAB:exit=%errorlevel%>> "%LOG%"
            """;

        var builder = new CDBuilder { UseJoliet = true, VolumeIdentifier = "MASTERDEPLOY_LAB" };
        builder.AddFile("MDLAB.TAG", "Master Deploy QEMU laboratory"u8.ToArray());
        builder.AddFile("AUTOUNATTEND.XML", System.Text.Encoding.UTF8.GetBytes(unattended));
        var command = launcher.Replace(" guest >", $" {guestCommand} >");
        builder.AddFile("STARTLAB.CMD", System.Text.Encoding.ASCII.GetBytes(command.ReplaceLineEndings("\r\n") + "\r\n"));
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
            builder.AddFile(Path.GetFileName(file), file);
        if (includeFixtures)
        {
            var folder = Path.GetDirectoryName(path)!;
            builder.AddFile("FIRST.RAW", Path.Combine(folder, "FIRST.RAW"));
            builder.AddFile("SECOND.RAW", Path.Combine(folder, "SECOND.RAW"));
        }
        if (extentMap is not null)
            builder.AddFile("EXTENTS.TXT", System.Text.Encoding.UTF8.GetBytes(extentMap));
        if (stockArchive is not null)
            builder.AddFile("STOCK.ZIP", stockArchive);
        builder.Build(path);
    }
}
