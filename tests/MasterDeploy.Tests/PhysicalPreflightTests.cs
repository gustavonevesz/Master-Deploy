using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;
using Xunit;

namespace MasterDeploy.Tests;

public sealed class PhysicalPreflightTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DiskSnapshot External = new(1, "SSD", 480_000_000_000, "USB", "id-a", "serial-a",
        @"\\?\usb#disk-a", false, false, false, false, false, "Healthy", "Online", "MBR", []);
    private static readonly WindowsEdition Pro = new(4, "Windows 10 Pro", "Professional", 9, 10, 0, 19045);

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    public void ChoosesIndexFromImageMetadata(int index)
    {
        using var image = Wim($"""
            <WIM>
              <IMAGE INDEX="1"><NAME>Windows Home</NAME><WINDOWS><EDITIONID>Core</EDITIONID></WINDOWS></IMAGE>
              <IMAGE INDEX="{index}"><NAME>Windows 10 Pro</NAME><WINDOWS><ARCH>9</ARCH><EDITIONID>Professional</EDITIONID>
              <VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>19045</BUILD></VERSION></WINDOWS></IMAGE>
            </WIM>
            """, count: 2);
        var editions = DeploymentMedia.ReadEditions(image);
        Assert.Equal(index, PhysicalPlan.SelectEdition(editions).Index);
    }

    [Theory]
    [InlineData("ProfessionalN", 9, 19045)]
    [InlineData("Professional", 0, 19045)]
    [InlineData("Professional", 9, 22631)]
    [InlineData("Professional", 9, 9600)]
    public void RefusesIncompatibleEdition(string edition, int architecture, int build)
    {
        Assert.Throws<InvalidDataException>(() => PhysicalPlan.SelectEdition(
            [Pro with { EditionId = edition, Architecture = architecture, Build = build }]));
    }

    [Fact]
    public void RefusesAmbiguousEditionAndDuplicateIndices()
    {
        Assert.Throws<InvalidDataException>(() => PhysicalPlan.SelectEdition([Pro, Pro with { Index = 8 }]));
        Assert.Throws<InvalidDataException>(() => PhysicalPlan.SelectEdition([Pro, Pro with { EditionId = "Core" }]));
    }

    [Fact]
    public void RefusesOutOfBoundsXmlAndDtd()
    {
        using var truncated = Wim("<WIM />", 0);
        truncated.SetLength(97);
        Assert.Throws<InvalidDataException>(() => DeploymentMedia.ReadEditions(truncated));
        using var xml = Wim("""<!DOCTYPE WIM [<!ENTITY external SYSTEM "file:///local">]><WIM>&external;</WIM>""", 0);
        Assert.Throws<System.Xml.XmlException>(() => DeploymentMedia.ReadEditions(xml));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(-300)]
    [InlineData(1)]
    public void RefusesExpiredOrFutureRequests(int seconds)
    {
        var plan = Plan(Now.AddSeconds(seconds));
        Assert.Throws<InvalidOperationException>(() => plan.Validate(plan.Id, Now));
    }

    [Fact]
    public void RequestFromAnotherSessionCannotBeReused()
    {
        var plan = Plan(Now);
        Assert.Throws<InvalidOperationException>(() => plan.Validate(Guid.NewGuid(), Now));
        var session = new PhysicalSession(plan.Id);
        session.Consume(plan, Now);
        Assert.Throws<InvalidOperationException>(() => session.Consume(plan, Now));
    }

    [Fact]
    public void DuplicateModelAndCapacityNeverReplaceIdentity()
    {
        var replacement = External with { UniqueId = "id-b", Serial = "serial-b", DevicePath = @"\\?\usb#disk-b" };
        var system = External with
        {
            Number = 4, IsSystem = true, IsBoot = true, Bus = "NVMe",
            UniqueId = "system", Serial = "system", DevicePath = "system"
        };
        var inventory = new StorageObservation([system, replacement], [], [], new(4, [], []));
        Assert.Equal(DiskSafety.Protected, StoragePreflight.Recheck(system, inventory).Safety);
        Assert.Equal(DiskSafety.Unidentified, StoragePreflight.Recheck(External, inventory).Safety);
    }

    [Fact]
    public async Task AuthorizationMessageRoundTripsAcrossLocalPipeWithConnectionIdentity()
    {
        var plan = Plan(Now);
        var name = PhysicalProtocol.PipeName(plan.Id);
        using var server = PhysicalProtocol.OpenPipe(plan.Id);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(timeout.Token);
        await server.WaitForConnectionAsync(timeout.Token);
        Assert.Equal(Environment.ProcessId, PhysicalProtocol.PeerProcessId(server, server: false));
        Assert.Equal(Environment.ProcessId, PhysicalProtocol.PeerProcessId(client, server: true));
        var received = PhysicalProtocol.ReadAsync<PhysicalPlan>(client, timeout.Token);
        await PhysicalProtocol.WriteAsync(server, plan, timeout.Token);
        var copy = await received;
        Assert.Equal(plan.Source, copy.Source);
        Assert.Equal(plan.Id, copy.Id);
        Assert.True(StoragePolicy.SameDisk(plan.Target, copy.Target));
    }

    [Fact]
    public void LegacyLayoutReservesSystemAndRecoveryAtAlignedOffsets()
    {
        var layout = PhysicalPlan.PreviewLayout(External.Size);
        Assert.Equal(500L << 20, layout[0].Size);
        Assert.Equal(2L << 30, layout[2].Size);
        Assert.Equal(layout[0].Offset + layout[0].Size, layout[1].Offset);
        Assert.Equal(layout[1].Offset + layout[1].Size, layout[2].Offset);
        Assert.True(layout[2].Offset + layout[2].Size < External.Size);
        Assert.Throws<InvalidOperationException>(() => PhysicalPlan.PreviewLayout(32L << 30));
    }

    private static PhysicalPlan Plan(DateTimeOffset at) =>
        new(Guid.NewGuid(), External, new(@"C:\sample.iso", new string('a', 64), 1400, @"sources\install.wim", Pro), at);

    private static MemoryStream Wim(string xml, int count)
    {
        var metadata = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
        var bytes = new byte[208 + metadata.Length];
        "MSWIM\0\0\0"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(42), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(44), count);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(72), metadata.Length);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(80), 208);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(88), metadata.Length);
        metadata.CopyTo(bytes.AsSpan(208));
        return new MemoryStream(bytes);
    }
}
