using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Desktop;
using MasterDeploy.Domain;
using MasterDeploy.Windows;
using Xunit;

namespace MasterDeploy.Tests;

public sealed class IntermediateImageTests
{
    private static readonly DiskGeometry Geometry = new(48L << 30, 512, 512, 0);
    private static readonly DeploymentSource Source = new(@"C:\iso\Windows 10.iso", new string('A', 64), 4L << 30,
        @"sources\install.esd", new WindowsEdition(4, "Windows 10 Pro", "Professional", 9, 10, 0, 19045));

    [Theory]
    [InlineData(512, 4096, 0)]
    [InlineData(4096, 4096, 0)]
    [InlineData(512, 512, 512)]
    public void BlocksUnqualifiedGeometry(int logical, int physical, int offset) =>
        Assert.Throws<InvalidDataException>(() => (Geometry with { LogicalSector = logical, PhysicalSector = physical, AlignmentOffset = offset }).ValidateLegacy());

    [Theory]
    [InlineData(120034123776L)]
    [InlineData(240000000000L)]
    [InlineData(1000000000000L)]
    public void GptPlanContainsAlignedPartitionsAndRoomForBackup(long bytes)
    {
        var geometry = Geometry with { Bytes = bytes };
        var plan = new DeploymentImageSpec(geometry, Source.Edition.Index, Source.Sha256, Firmware.Uefi);
        plan.Validate();
        var parts = plan.Layout;
        Assert.Equal(new[] { "EFI", "MSR", "Windows", "Recuperação" }, parts.Select(part => part.Role));
        Assert.Equal(260L << 20, parts[0].Size);
        Assert.Equal(16L << 20, parts[1].Size);
        Assert.Equal("FAT32", parts[0].FileSystem);
        Assert.All(parts, part => Assert.Equal(0, part.Offset % (1 << 20)));
        for (int index = 1; index < parts.Count; index++)
            Assert.Equal(parts[index - 1].Offset + parts[index - 1].Size, parts[index].Offset);
        Assert.True(parts[^1].Offset + parts[^1].Size <= bytes - (1 << 20));
    }

    [Fact]
    public void LegacyRawSealCannotAuthorizeGptAndOldJsonDefaultsToLegacy()
    {
        var seal = new SectorImageSeal(Geometry.Bytes, new string('B', 64), new string('C', 64),
            Source.Sha256, Source.Edition.Index, "raw");
        var oldFormat = JsonSerializer.SerializeToNode(seal)!.AsObject();
        oldFormat.Remove(nameof(SectorImageSeal.BootFirmware));
        oldFormat.Remove(nameof(SectorImageSeal.StockSha256));
        var restored = oldFormat.Deserialize<SectorImageSeal>()!;
        Assert.Equal(Firmware.Legacy, restored.BootFirmware);
        Assert.Null(restored.StockSha256);
        Assert.Throws<InvalidDataException>(() => restored.Validate(Source, Geometry, restored.ImageSha256, Firmware.Uefi));
        var uefi = seal with { BootFirmware = Firmware.Uefi };
        uefi.Validate(Source, Geometry, uefi.ImageSha256, Firmware.Uefi);
        Assert.Throws<InvalidDataException>(() => uefi.Validate(Source, Geometry, uefi.ImageSha256));
        string stockHash = new('E', 64);
        var stock = uefi with { StockSha256 = stockHash };
        stock.Validate(Source, Geometry, stock.ImageSha256, Firmware.Uefi, stockHash);
        Assert.Throws<InvalidDataException>(() => stock.Validate(Source, Geometry, stock.ImageSha256, Firmware.Uefi));
        Assert.Throws<InvalidDataException>(() => uefi.Validate(Source, Geometry, uefi.ImageSha256, Firmware.Uefi, stockHash));
    }

    [Fact]
    public void RequiresCapacityAndTemporarySpace()
    {
        Assert.Throws<InvalidOperationException>(() => (Geometry with { Bytes = 32L << 30 }).ValidateLegacy());
        var required = DeploymentImageSpec.RequiredTemporaryBytes(Source.Bytes, true);
        Assert.Throws<IOException>(() => ImagePreparationClient.ValidateFreeSpace(required - 1, Source.Bytes, true));
        ImagePreparationClient.ValidateFreeSpace(required, Source.Bytes, true);
    }

    [Fact]
    public void ArtifactCacheReusesRawAndOnlySelectsACompatibleMap()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root.FullName, "history", "run-legacy")).FullName;
            using (var raw = File.OpenHandle(Path.Combine(folder, "sectors.raw"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Assert.True(StorageVolumes.DeviceIoControl(raw, 0x000900c4, 0, 0, [], 0, out _, 0));
                RandomAccess.SetLength(raw, Geometry.Bytes);
            }
            string rawHash = new('B', 64);
            var seal = new SectorImageSeal(Geometry.Bytes, rawHash, new string('C', 64), Source.Sha256, Source.Edition.Index, "raw");
            File.WriteAllText(Path.Combine(folder, "sectors.json"), JsonSerializer.Serialize(seal));
            string mapPath = Path.Combine(folder, "sectors.map.json");
            Assert.False(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None)!.HasMap);
            File.WriteAllText(mapPath, "incompleto");
            Assert.False(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None)!.HasMap);
            var map = new SparseCloneSeal(1, Geometry.Bytes, rawHash, [new(0, 512, rawHash)]);
            File.WriteAllText(mapPath, JsonSerializer.Serialize(map));
            var found = ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None);
            Assert.Equal(mapPath, found!.Map);
            Assert.True(found.HasMap);
            Assert.Null(ImagePreparationClient.FindArtifacts(root.FullName, Source with { Sha256 = new string('D', 64) },
                Geometry, CancellationToken.None));
            Assert.Null(ImagePreparationClient.FindArtifacts(root.FullName, Source,
                Geometry with { Bytes = Geometry.Bytes + 512 }, CancellationToken.None));
            string package = new('E', 64);
            Assert.Null(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None, stockSha256: package));
            File.WriteAllText(Path.Combine(folder, "sectors.json"), JsonSerializer.Serialize(seal with { StockSha256 = package }));
            Assert.Null(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None));
            Assert.NotNull(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None, stockSha256: package));
            Assert.Null(ImagePreparationClient.FindArtifacts(root.FullName, Source, Geometry, CancellationToken.None, stockSha256: new string('F', 64)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void NativePhysicalEntryRejectsBeforeAnyWriteHandle() =>
        Assert.Throws<InvalidOperationException>(PhysicalSectorWriter.DemandAuthorization);

    [Fact]
    public void TransfersZeroSectorsAndVerifiesWholeDestination()
    {
        byte[] original = [.. new byte[512], .. Enumerable.Repeat((byte)18, 512)];
        var disk = new TestDisk(1024);
        bool intent = false;
        disk.BeforeWrite = () => Assert.True(intent);
        Copy(original, disk, () => intent = true);
        Assert.Equal(original, disk.Data);
        Assert.True(disk.Flushed);
        Assert.True(disk.Revalidations >= 4);
    }

    [Fact]
    public void InvalidHashAndAuditFailurePreventTheFirstWrite()
    {
        var disk = new TestDisk(512);
        Assert.Throws<InvalidDataException>(() => SectorTransfer.CopyAndVerify(new MemoryStream(new byte[512]), 512,
            512, new string('0', 64), disk, () => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Throws<IOException>(() => Copy(new byte[512], disk, () => throw new IOException("Sem trilha de auditoria")));
        Assert.Equal(0, disk.Writes);
    }

    [Theory]
    [InlineData("disconnected")]
    [InlineData("replaced")]
    [InlineData("write-error")]
    [InlineData("corrupt-readback")]
    [InlineData("short-readback")]
    public void TransferStopsWithoutReopeningOnErrors(string condition)
    {
        var disk = new TestDisk(2 << 20);
        switch (condition)
        {
            case "disconnected": disk.ChangedAfterFirst = true; break;
            case "replaced": disk.ChangedAfterFirst = true; break;
            case "write-error": disk.BeforeWrite = () => throw new IOException("Erro de E/S"); break;
            case "corrupt-readback": disk.Corrupt = true; break;
            case "short-readback": disk.ShortRead = true; break;
        }
        Assert.Throws<IOException>(() => Copy(new byte[2 << 20], disk, () => { }));
        if (condition is "disconnected" or "replaced")
        {
            Assert.Equal(1, disk.Writes);
            Assert.False(disk.Flushed);
        }
    }

    [Fact]
    public void CancellationPreservesTheAuditAndStopsBeforeTheNextBlock()
    {
        using var cancel = new CancellationTokenSource();
        var disk = new TestDisk(2 << 20) { BeforeWrite = cancel.Cancel };
        Assert.Throws<OperationCanceledException>(() => Copy(new byte[2 << 20], disk, () => { }, cancel.Token));
        Assert.Equal(1, disk.Writes);
        Assert.False(disk.Flushed);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("dism")]
    [InlineData("boot-config")]
    [InlineData("image-invalid")]
    [InlineData("transfer")]
    [InlineData("verification")]
    [InlineData("cancel")]
    public async Task FailedWorkflowDoesNotPromoteAnIncompleteImage(string condition)
    {
        var root = Directory.CreateTempSubdirectory("md-workflow-");
        try
        {
            var spec = new DeploymentImageSpec(Geometry, Source.Edition.Index, Source.Sha256);
            var commands = new List<string>();
            var output = await ImagePreparationClient.RunWorkflowAsync(Source, spec, true, "fake-runner", "fake-qemu",
                root.FullName, true, (_, _, args, _, _) =>
                {
                    commands.Add(args[0]);
                    var folder = Directory.CreateDirectory(Path.Combine(root.FullName, $"run-{commands.Count}")).FullName;
                    File.WriteAllText(Path.Combine(folder, "target.qcow2"), "fixture");
                    File.WriteAllText(Path.Combine(folder, "lab-control.iso"), "fixture");
                    if (condition == "cancel")
                        throw new OperationCanceledException();
                    if (condition == "image-invalid")
                        return Task.FromResult($"MD|result|{folder}"); // Missing verification report.
                    if (condition is "create" or "dism" or "boot-config" || commands.Count == 2)
                        throw new IOException(condition);
                    File.WriteAllText(Path.Combine(folder, "relatorio.json"), """{"Success":true}""");
                    return Task.FromResult($"MD|result|{folder}");
                }, new Progress<string>(), CancellationToken.None);

            Assert.Equal(condition == "cancel" ? "Cancelada" : "Falha", output.State);
            Assert.Null(output.VirtualClone);
            Assert.False(File.Exists(Path.Combine(root.FullName, $"run-{commands.Count}", "target.qcow2")));
            Assert.False(File.Exists(Path.Combine(root.FullName, $"run-{commands.Count}", "lab-control.iso")));
            Assert.DoesNotContain(commands, command => command.StartsWith("boot", StringComparison.Ordinal));
        }
        finally
        {
            var master = Path.Combine(root.FullName, "run-1", "target.qcow2");
            if (File.Exists(master))
                File.SetAttributes(master, FileAttributes.Normal);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StartupMarksInterruptedWorkAndDeletesOnlyUnverifiedArtifacts()
    {
        var root = Directory.CreateTempSubdirectory("md-recover-");
        try
        {
            var operation = Directory.CreateDirectory(Path.Combine(root.FullName, "operation")).FullName;
            var sandbox = Directory.CreateDirectory(Path.Combine(operation, "run-test")).FullName;
            var partial = Path.Combine(sandbox, "target.qcow2");
            var log = Path.Combine(sandbox, "retained.log");
            File.WriteAllText(partial, "fixture");
            File.WriteAllText(log, "evidence");
            var path = Path.Combine(operation, "operation.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new ImagePreparation(operation, "Em execução", null, null, null, null)));
            ImagePreparationClient.RecoverInterrupted(root.FullName);
            Assert.Equal("Interrompida", JsonSerializer.Deserialize<ImagePreparation>(File.ReadAllText(path))!.State);
            Assert.False(File.Exists(partial));
            Assert.True(File.Exists(log));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("format")]
    [InlineData("capacity")]
    [InlineData("index")]
    [InlineData("image")]
    public void SealMustMatchTheAuthorizedMediaAndCapacity(string altered)
    {
        string prepared = new string('C', 64);
        var seal = new SectorImageSeal(Geometry.Bytes, new string('B', 64), prepared, Source.Sha256, Source.Edition.Index, "raw");
        seal.Validate(Source, Geometry, prepared);
        seal = altered switch
        {
            "format" => seal with { Format = "qcow2" },
            "capacity" => seal with { Bytes = Geometry.Bytes - 512 },
            "index" => seal with { ImageIndex = 1 },
            _ => seal with { ImageSha256 = new string('E', 64) }
        };
        Assert.Throws<InvalidDataException>(() => seal.Validate(Source, Geometry, prepared));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("clone-failure")]
    [InlineData("corrupt")]
    [InlineData("wrong-iso")]
    [InlineData("wrong-capacity")]
    [InlineData("wrong-index")]
    [InlineData("backing-file")]
    public async Task ReusesOnlyAnIntactCompatibleMaster(string scenario)
    {
        var cache = Directory.CreateTempSubdirectory("md-master-");
        string? path = null;
        try
        {
            var spec = new DeploymentImageSpec(Geometry, Source.Edition.Index, Source.Sha256);
            var owner = cache.CreateSubdirectory("owner");
            var prepared = owner.CreateSubdirectory("run-image");
            var current = cache.CreateSubdirectory("current");
            path = Path.Combine(prepared.FullName, "target.qcow2");
            byte[] header = new byte[104];
            "QFI"u8.CopyTo(header);
            header[3] = 0xfb;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 3);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(24), Geometry.Bytes);
            if (scenario == "backing-file")
                header[15] = 1;
            string hash = Convert.ToHexString(SHA256.HashData(header));
            if (scenario == "corrupt")
                header[^1] ^= 1;
            File.WriteAllBytes(path, header);
            File.WriteAllText(Path.Combine(owner.FullName, "operation.json"),
                JsonSerializer.Serialize(new { Directory = owner.FullName, State = "Preparação concluída", PreparedImage = prepared.FullName }));
            File.WriteAllText(Path.Combine(prepared.FullName, "relatorio.json"), JsonSerializer.Serialize(new
            {
                Mode = "legacy", Success = true, LayoutVerified = true,
                VirtualBytes = scenario == "wrong-capacity" ? Geometry.Bytes + 512 : Geometry.Bytes,
                ImageIndex = scenario == "wrong-index" ? spec.ImageIndex + 1 : spec.ImageIndex,
                IsoSha256 = scenario == "wrong-iso" ? new string('F', 64) : spec.IsoSha256,
                Disks = new[] { new { File = "target.qcow2", AfterSha256 = hash } }
            }));

            var commands = new List<string>();
            int? copiesForBudget = null;
            bool clone = scenario == "clone-failure";
            var result = await ImagePreparationClient.RunWorkflowAsync(Source, spec, clone, "fake-runner", "fake-qemu",
                current.FullName, false, (_, _, args, _, _) =>
                {
                    commands.Add(args[0]);
                    throw new IOException("Execução interrompida pelo teste.");
                }, new Progress<string>(), CancellationToken.None, cache.FullName, copies => copiesForBudget = copies);

            Assert.Equal(scenario == "valid" || clone, result.Reused);
            bool verificationFailed = scenario is "corrupt" or "backing-file" or "wrong-capacity";
            Assert.Equal(verificationFailed ? null : (int?)(!result.Reused || clone ? 1 : 0), copiesForBudget);
            Assert.Equal(header, File.ReadAllBytes(path));
            if (result.Reused)
            {
                Assert.Equal(clone ? new[] { "clone" } : Array.Empty<string>(), commands);
                Assert.Equal(clone ? "Falha" : "Preparação concluída", result.State);
                Assert.Equal(prepared.FullName, result.PreparedImage);
                Assert.Equal(hash, result.MasterSha256);
                Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
            }
            else
            {
                Assert.Equal(verificationFailed ? Array.Empty<string>() : new[] { "legacy" }, commands);
                if (verificationFailed)
                    Assert.Contains("verificação da imagem anterior", result.Error);
                Assert.Null(result.PreparedImage);
            }
        }
        finally
        {
            if (path is not null && File.Exists(path))
                File.SetAttributes(path, FileAttributes.Normal);
            cache.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(120_000_000_000L, Firmware.Legacy, false)]
    [InlineData(240_000_000_000L, Firmware.Legacy, false)]
    [InlineData(480_000_000_000L, Firmware.Legacy, false)]
    [InlineData(500_000_000_000L, Firmware.Legacy, false)]
    [InlineData(1_000_000_000_000L, Firmware.Legacy, false)]
    [InlineData(120_000_000_000L, Firmware.Uefi, false)]
    [InlineData(480_103_981_056L, Firmware.Uefi, false)]
    [InlineData(480_103_981_056L, Firmware.Uefi, true)]
    public async Task AdaptsVirtualCapacityFromTheSameGoldenImageWithoutDism(long capacity, Firmware firmware, bool stock)
    {
        long sourceCapacity = firmware == Firmware.Uefi ? Geometry.Bytes : 480_103_981_056;
        var origin = Geometry with { Bytes = sourceCapacity };
        var destination = Geometry with { Bytes = capacity };
        var layout = new LegacyResizePlan(origin, destination);
        var parts = PhysicalPlan.PreviewLayout(capacity, firmware);
        var original = PhysicalPlan.PreviewLayout(sourceCapacity, firmware);
        Assert.Equal((parts[^2].Size - original[^2].Size) / (1L << 20), layout.WindowsDeltaMiB());
        Assert.Equal(Math.Max(sourceCapacity, capacity), layout.WorkspaceBytes);
        Assert.Equal(original[0], parts[0]);
        Assert.Equal(parts[^2].Offset + parts[^2].Size, parts[^1].Offset);
        Assert.Equal(2L << 30, parts[^1].Size);
        Assert.InRange(capacity - (parts[^1].Offset + parts[^1].Size), 1L << 20, (2L << 20) - 1);
        string mode = firmware == Firmware.Uefi ? "uefi" : "legacy";
        string command = firmware == Firmware.Uefi ? "adapt-uefi" : "adapt";
        string? stockHash = stock ? new string('E', 64) : null;

        var cache = Directory.CreateTempSubdirectory("md-adapt-");
        string? file = null, derivedFile = null;
        try
        {
            var owner = cache.CreateSubdirectory("source");
            var master = owner.CreateSubdirectory("run-master");
            file = Path.Combine(master.FullName, "target.qcow2");
            byte[] header = new byte[104];
            "QFI"u8.CopyTo(header);
            header[3] = 0xfb;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 3);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(24), sourceCapacity);
            File.WriteAllBytes(file, header);
            string hash = Convert.ToHexString(SHA256.HashData(header));
            File.WriteAllText(Path.Combine(owner.FullName, "operation.json"),
                JsonSerializer.Serialize(new { Directory = Path.Combine(cache.FullName, "previous-host", owner.Name), PreparedImage = Path.Combine(cache.FullName, "previous-host", owner.Name, master.Name) }));
            File.WriteAllText(Path.Combine(master.FullName, "relatorio.json"), JsonSerializer.Serialize(new
            {
                Mode = mode, Success = true, LayoutVerified = true, VirtualBytes = sourceCapacity,
                IsoSha256 = Source.Sha256, ImageIndex = Source.Edition.Index, StockSha256 = stockHash,
                Disks = new[] { new { File = "target.qcow2", AfterSha256 = hash } }
            }));
            var run = cache.CreateSubdirectory("destination");
            var spec = new DeploymentImageSpec(destination, Source.Edition.Index, Source.Sha256, firmware, stockHash);
            var calls = new List<string>();
            int copies = -1;
            var result = await ImagePreparationClient.RunWorkflowAsync(Source, spec, false, "runner", "qemu",
                run.FullName, false, (_, _, args, _, _) =>
                {
                    calls.Add(args[0]);
                    Assert.Equal(command, args[0]);
                    Assert.Equal(master.FullName, args[4]);
                    Assert.Equal(capacity.ToString(System.Globalization.CultureInfo.InvariantCulture), args[5]);
                    Assert.Equal(stock ? 9 : 8, args.Length);
                    if (stock)
                        Assert.Equal(stockHash, args[8]);
                    var derivative = run.CreateSubdirectory("run-derived");
                    var resizedHeader = (byte[])header.Clone();
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(resizedHeader.AsSpan(24), capacity);
                    derivedFile = Path.Combine(derivative.FullName, "target.qcow2");
                    File.WriteAllBytes(derivedFile, resizedHeader);
                    File.WriteAllText(Path.Combine(derivative.FullName, "relatorio.json"), JsonSerializer.Serialize(new
                    {
                        Mode = mode, Success = true, LayoutVerified = true, VirtualBytes = capacity,
                        IsoSha256 = Source.Sha256, ImageIndex = Source.Edition.Index, StockSha256 = stockHash, GoldenSource = new { Sha256 = hash },
                        Disks = new[] { new { File = "target.qcow2", AfterSha256 = Convert.ToHexString(SHA256.HashData(resizedHeader)) } }
                    }));
                    return Task.FromResult($"MD|result|{derivative.FullName}");
                }, new Progress<string>(), CancellationToken.None, cache.FullName, count => copies = count);
            Assert.Null(result.Error);
            Assert.Equal(new[] { command }, calls);
            Assert.True(result.Adapted);
            Assert.Equal(2, copies);
            Assert.Equal(master.FullName, result.GoldenImage);
            Assert.NotEqual(master.FullName, result.PreparedImage);
            Assert.Equal(header, File.ReadAllBytes(file));

            var subsequent = cache.CreateSubdirectory("reuse-derived");
            var reused = await ImagePreparationClient.RunWorkflowAsync(Source, spec, false, "runner", "qemu",
                subsequent.FullName, false, (_, _, args, _, _) => throw new InvalidOperationException(args[0]),
                new Progress<string>(), CancellationToken.None, cache.FullName, count => Assert.Equal(0, count));
            Assert.Null(reused.Error);
            Assert.True(reused.Reused);
            Assert.Equal(result.PreparedImage, reused.PreparedImage);
            Assert.Equal(master.FullName, reused.GoldenImage);
        }
        finally
        {
            if (file is not null && File.Exists(file))
                File.SetAttributes(file, FileAttributes.Normal);
            if (derivedFile is not null && File.Exists(derivedFile))
                File.SetAttributes(derivedFile, FileAttributes.Normal);
            cache.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FirstLargeUefiDestinationKeepsACompactMasterForOtherSizes()
    {
        var cache = Directory.CreateTempSubdirectory("md-compact-");
        try
        {
            var sourceSpec = new DeploymentImageSpec(Geometry with { Bytes = 480_103_981_056 }, Source.Edition.Index,
                Source.Sha256, Firmware.Uefi);
            var calls = new List<string>();
            Task<string> Execute(string runner, string root, string[] args, IProgress<string> progress, CancellationToken token)
            {
                calls.Add(args[0]);
                bool adapt = args[0] == "adapt-uefi";
                long bytes = long.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture);
                string? sourceHash = null;
                if (adapt)
                    sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(args[4], "target.qcow2"))));
                else
                    Assert.Equal(Geometry.Bytes, bytes);
                var folder = Directory.CreateDirectory(Path.Combine(root, "run-image")).FullName;
                var header = new byte[104];
                "QFI"u8.CopyTo(header);
                header[3] = 0xfb;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 3);
                System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(24), bytes);
                File.WriteAllBytes(Path.Combine(folder, "target.qcow2"), header);
                File.WriteAllText(Path.Combine(folder, "relatorio.json"), JsonSerializer.Serialize(new
                {
                    Mode = "uefi", Success = true, LayoutVerified = true, VirtualBytes = bytes,
                    IsoSha256 = Source.Sha256, ImageIndex = Source.Edition.Index, GoldenSource = new { Sha256 = sourceHash },
                    Disks = new[] { new { File = "target.qcow2", AfterSha256 = Convert.ToHexString(SHA256.HashData(header)) } }
                }));
                return Task.FromResult($"MD|result|{folder}");
            }

            var initial = await ImagePreparationClient.RunWorkflowAsync(Source, sourceSpec, false, "runner", "qemu",
                cache.CreateSubdirectory("first").FullName, false, Execute, new Progress<string>(), CancellationToken.None, cache.FullName);
            Assert.Null(initial.Error);
            Assert.Equal(new[] { "uefi", "adapt-uefi" }, calls);
            Assert.True(initial.Adapted);
            var smaller = await ImagePreparationClient.RunWorkflowAsync(Source, sourceSpec with { Geometry = Geometry with { Bytes = 120_000_000_000L } }, false,
                "runner", "qemu", cache.CreateSubdirectory("second").FullName, false, Execute,
                new Progress<string>(), CancellationToken.None, cache.FullName);
            Assert.Null(smaller.Error);
            Assert.Equal(initial.GoldenImage, smaller.GoldenImage);
            Assert.Equal(new[] { "uefi", "adapt-uefi", "adapt-uefi" }, calls);
        }
        finally
        {
            foreach (var file in cache.EnumerateFiles("*.qcow2", SearchOption.AllDirectories))
                file.Attributes = FileAttributes.Normal;
            cache.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StockSeedsTheCompatibleBasicImageAndReusesOnlyTheSameBundle(bool expand)
    {
        var cache = Directory.CreateTempSubdirectory("md-stock-");
        try
        {
            string stockHash = new('E', 64);
            byte[] header = new byte[104];
            "QFI"u8.CopyTo(header);
            header[3] = 0xfb;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 3);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(24), Geometry.Bytes);
            string imageHash = Convert.ToHexString(SHA256.HashData(header));
            var target = expand ? Geometry with { Bytes = 120_000_000_000L } : Geometry;
            string Seed(DirectoryInfo session, string? bundle, long bytes, string name = "run-seed")
            {
                var folder = session.CreateSubdirectory(name).FullName;
                var image = (byte[])header.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(image.AsSpan(24), bytes);
                File.WriteAllBytes(Path.Combine(folder, "target.qcow2"), image);
                File.WriteAllText(Path.Combine(folder, "relatorio.json"), JsonSerializer.Serialize(new
                {
                    Mode = "uefi", Success = true, LayoutVerified = true, VirtualBytes = bytes,
                    IsoSha256 = Source.Sha256, ImageIndex = Source.Edition.Index, StockSha256 = bundle,
                    Disks = new[] { new { File = "target.qcow2", AfterSha256 = Convert.ToHexString(SHA256.HashData(image)) } }
                }));
                return folder;
            }
            var basicSession = cache.CreateSubdirectory("basic");
            var basic = Seed(basicSession, null, Geometry.Bytes);
            File.WriteAllText(Path.Combine(basicSession.FullName, "operation.json"),
                JsonSerializer.Serialize(new { Directory = basicSession.FullName, PreparedImage = basic }));
            var session = cache.CreateSubdirectory("corporate");
            var spec = new DeploymentImageSpec(target, Source.Edition.Index, Source.Sha256, Firmware.Uefi, stockHash);
            string? preparedStock = null;
            var calls = new List<string>();
            var result = await ImagePreparationClient.RunWorkflowAsync(Source, spec, false, "runner", "qemu",
                session.FullName, true, (_, work, args, _, _) =>
                {
                    calls.Add(args[0]);
                    if (args[0] == "adapt-uefi-whpx")
                    {
                        Assert.True(expand);
                        Assert.Equal(preparedStock, args[4]);
                        Assert.Equal(stockHash, args[8]);
                        var derived = Seed(new DirectoryInfo(work), stockHash, long.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture), "run-expanded");
                        // Real adaptation reports preserve the original master SHA-256.
                        var report = Path.Combine(derived, "relatorio.json");
                        var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(report))!.AsObject();
                        data["GoldenSource"] = JsonSerializer.SerializeToNode(new { Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(preparedStock!, "target.qcow2")))) });
                        File.WriteAllText(report, data.ToJsonString());
                        return Task.FromResult($"MD|result|{derived}");
                    }
                    Assert.Equal("uefi-whpx", args[0]);
                    Assert.Equal(new[] { "stock.zip", stockHash, Path.Combine(basic, "target.qcow2"), imageHash }, args[7..]);
                    Assert.Equal(Geometry.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture), args[5]);
                    preparedStock = Seed(new DirectoryInfo(work), stockHash, Geometry.Bytes);
                    return Task.FromResult($"MD|result|{preparedStock}");
                }, new Progress<string>(), CancellationToken.None, cache.FullName, stockPath: "stock.zip");
            Assert.Null(result.Error);
            Assert.Equal(expand ? new[] { "uefi-whpx", "adapt-uefi-whpx" } : new[] { "uefi-whpx" }, calls);
            Assert.Equal(preparedStock, result.GoldenImage);
            Assert.NotEqual(basic, result.PreparedImage);
            Assert.Equal(header, File.ReadAllBytes(Path.Combine(basic, "target.qcow2")));
            var reuse = await ImagePreparationClient.RunWorkflowAsync(Source, spec, false, "runner", "qemu",
                cache.CreateSubdirectory("reuse").FullName, true, (_, _, args, _, _) => throw new InvalidOperationException(args[0]),
                new Progress<string>(), CancellationToken.None, cache.FullName, stockPath: "stock.zip");
            Assert.Null(reuse.Error);
            Assert.True(reuse.Reused);
            Assert.Equal(result.PreparedImage, reuse.PreparedImage);
            if (expand)
            {
                var compactReuse = await ImagePreparationClient.RunWorkflowAsync(Source, spec with { Geometry = Geometry }, false, "runner", "qemu",
                    cache.CreateSubdirectory("reuse-compact").FullName, true, (_, _, args, _, _) => throw new InvalidOperationException(args[0]),
                    new Progress<string>(), CancellationToken.None, cache.FullName, stockPath: "stock.zip");
                Assert.Null(compactReuse.Error);
                Assert.Equal(preparedStock, compactReuse.PreparedImage);
            }
        }
        finally
        {
            foreach (var file in cache.EnumerateFiles("*.qcow2", SearchOption.AllDirectories))
                file.Attributes = FileAttributes.Normal;
            cache.Delete(recursive: true);
        }
    }

    private static void Copy(byte[] data, ISectorDestination disk, Action intent, CancellationToken cancellationToken = default) =>
        SectorTransfer.CopyAndVerify(new MemoryStream(data), data.Length, 512,
            Convert.ToHexString(SHA256.HashData(data)), disk, intent, cancellationToken);

    private sealed class TestDisk(int length) : ISectorDestination
    {
        internal byte[] Data { get; } = Enumerable.Repeat((byte)55, length).ToArray();
        internal bool Flushed { get; private set; }
        internal int Writes { get; private set; }
        internal int Revalidations { get; private set; }
        internal bool ChangedAfterFirst, Corrupt, ShortRead;
        internal Action? BeforeWrite;

        public void Revalidate()
        {
            Revalidations++;
            if (ChangedAfterFirst && Writes != 0) throw new IOException("Identidade do destino perdida.");
        }

        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            BeforeWrite?.Invoke();
            data.CopyTo(Data.AsSpan((int)offset));
            Writes++;
        }

        public int Read(long offset, Span<byte> data)
        {
            Data.AsSpan((int)offset, data.Length).CopyTo(data);
            if (Corrupt) data[0] ^= 16;
            return ShortRead ? data.Length - 512 : data.Length;
        }

        public void Flush() => Flushed = true;
    }
}
