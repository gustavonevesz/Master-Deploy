using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Desktop;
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

    [Fact]
    public void RequiresCapacityAndTemporarySpace()
    {
        Assert.Throws<InvalidOperationException>(() => (Geometry with { Bytes = 32L << 30 }).ValidateLegacy());
        var required = LegacyImageSpec.RequiredTemporaryBytes(Source.Bytes, true);
        Assert.Throws<IOException>(() => ImagePreparationClient.ValidateFreeSpace(required - 1, Source.Bytes, true));
        ImagePreparationClient.ValidateFreeSpace(required, Source.Bytes, true);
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
            var spec = new LegacyImageSpec(Geometry, Source.Edition.Index, Source.Sha256);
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
        finally { root.Delete(recursive: true); }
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
