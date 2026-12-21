using System.Buffers.Binary;
using System.Text;
using System.IO;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using MasterDeploy.Windows;

namespace MasterDeploy.Tests;

public sealed class NativeMediaIdentityTests
{
    [Fact]
    public void SameScsiIdentityModelAndCapacityCannotAuthorizeAnotherAtaDevice()
    {
        var bridge = new DiskSnapshot(4, "Modelo igual", 64L << 30, "USB", "bridge-id", "bridge-serial", "usb-interface",
            false, false, false, false, false, "Healthy", "Online", "MBR", [], LogicalSector: 512, PhysicalSector: 512);
        Assert.True(StoragePolicy.SameDisk(bridge, bridge with { }));
        var first = NativeMediaIdentity.Parse(Ata("UNIT-104015", "MODELO IGUAL"), false)!;
        var replacement = NativeMediaIdentity.Parse(Ata("UNIT-104016", "MODELO IGUAL"), false)!;
        Assert.NotNull(first);
        Assert.NotNull(replacement);
        Assert.NotEqual(first.Key, replacement.Key);

        var now = DateTimeOffset.UtcNow;
        var source = new DeploymentSource("windows.iso", new string('A', 64), 10, @"sources\install.wim",
            new WindowsEdition(4, "Windows 10 Pro", "Professional", 9, 10, 0, 19045));
        var plan = new PhysicalPlan(Guid.NewGuid(), bridge, source, now);
        var geometry = new DiskGeometry(bridge.Size, 512, 512, 0);
        var seal = new SectorImageSeal(bridge.Size, new string('B', 64), new string('C', 64), source.Sha256, 4, "raw");
        var challenge = new PhysicalWriteChallenge(plan.Id, Guid.NewGuid(), now.AddMinutes(1), first, geometry, seal);
        Assert.True(challenge.Matches(plan, geometry, seal, first, challenge.Nonce, now));
        Assert.False(challenge.Matches(plan, geometry, seal, replacement, challenge.Nonce, now));
        Assert.False(challenge.Matches(plan, geometry, seal with { Sha256 = new string('D', 64) }, first, challenge.Nonce, now));
        Assert.False(challenge.Matches(plan, geometry, seal, first, Guid.Empty, now));
        Assert.False(challenge.Matches(plan, geometry, seal, first, challenge.Nonce, challenge.Expires));
    }

    [Fact]
    public void MismatchLatchesEvenWhenTheOriginalIdentityReturns()
    {
        using var continuity = new PhysicalIdentityContinuity();
        var first = NativeMediaIdentity.Parse(Ata("FIXTURE-A", "MODEL"), false)!;
        var other = NativeMediaIdentity.Parse(Ata("FIXTURE-B", "MODEL"), false)!;
        continuity.Match(first, first);
        Assert.Throws<IOException>(() => continuity.Match(first, other));
        Assert.True(continuity.Token.IsCancellationRequested);
        Assert.Throws<IOException>(() => continuity.Match(first, first));
    }

    [Fact]
    public void RemovalCancelsSessionWithoutAcceptingAnEqualIdentity()
    {
        using var continuity = new PhysicalIdentityContinuity();
        var first = NativeMediaIdentity.Parse(Ata("FIXTURE-A", "MODEL"), false)!;
        continuity.Invalidate();
        Assert.True(continuity.Token.IsCancellationRequested);
        Assert.Throws<IOException>(() => continuity.Match(first, first));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000")]
    [InlineData("AAAAAAAA")]
    [InlineData("UNKNOWN")]
    [InlineData("1234567890")]
    public void PlaceholderAtaSerialCannotAuthorize(string serial) =>
        Assert.Null(NativeMediaIdentity.Parse(Ata(serial, "MODEL"), false));

    [Fact]
    public void CorruptedAtaIdentifyWithIntegritySignatureIsRejected()
    {
        var identify = Ata("FIXTURE-A", "MODEL");
        identify[510] = 0xa5;
        identify[511] = unchecked((byte)-identify.Take(511).Sum(value => value));
        Assert.NotNull(NativeMediaIdentity.Parse(identify, false));
        identify[0] = 1;
        Assert.Null(NativeMediaIdentity.Parse(identify, false));
    }

    [Fact]
    public void AtaWwnWithValidSupportCanDistinguishMediaWithoutUsableSerial()
    {
        var data = Ata("00000000", "MODEL");
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(168), 0x4100);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(216), 0x5123);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(222), 0x0041);
        var first = NativeMediaIdentity.Parse(data, false);
        Assert.NotNull(first);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(222), 0x0042);
        Assert.NotEqual(first.Key, NativeMediaIdentity.Parse(data, false)?.Key);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(168), 0);
        Assert.Null(NativeMediaIdentity.Parse(data, false));
    }

    [Fact]
    public void NvmeControllerSerialIsInsufficientWhenItCanRepresentMultipleNamespaces()
    {
        var data = new byte[4096];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 0x1234);
        Encoding.ASCII.GetBytes("NVME-123456", data.AsSpan(4, 20));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(516), 1);
        Assert.Equal("NVMe Identify", NativeMediaIdentity.Parse(data, true)?.Source);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(516), 2);
        Assert.Null(NativeMediaIdentity.Parse(data, true));
    }

    [Fact]
    public void DirectAtaResponseUsesTheSameMediaIdentityAndRejectsMalformedDescriptors()
    {
        var data = Ata("DYNAMIC-DEVICE-01", "GENERIC MODEL");
        var response = new byte[560];
        BinaryPrimitives.WriteUInt16LittleEndian(response, 48);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(8), 512);
        BinaryPrimitives.WriteUInt64LittleEndian(response.AsSpan(24), 48);
        response[46] = 0x50;
        data.CopyTo(response, 48);
        var parsed = NativeMediaIdentity.ParseAtaPassThrough(response, response.Length);
        Assert.NotNull(parsed);
        Assert.Equal(NativeMediaIdentity.Parse(data, false), NativeMediaIdentity.Parse(parsed, false));
        Assert.Null(NativeMediaIdentity.ParseAtaPassThrough(response, response.Length - 1));
        response[46] = 0x51;
        Assert.Null(NativeMediaIdentity.ParseAtaPassThrough(response, response.Length));
        response[46] = 0x50;
        BinaryPrimitives.WriteUInt64LittleEndian(response.AsSpan(24), 32);
        Assert.Null(NativeMediaIdentity.ParseAtaPassThrough(response, response.Length));
    }

    private static byte[] Ata(string serial, string model)
    {
        var data = new byte[512];
        WriteAtaText(data.AsSpan(20, 20), serial);
        WriteAtaText(data.AsSpan(54, 40), model);
        return data;
    }

    private static void WriteAtaText(Span<byte> field, string value)
    {
        field.Fill(32);
        Encoding.ASCII.GetBytes(value, field);
        for (var index = 0; index < field.Length; index += 2)
            (field[index], field[index + 1]) = (field[index + 1], field[index]);
    }
}
