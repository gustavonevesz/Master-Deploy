using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

public sealed record PhysicalMediaIdentity(string Source, string Key, string SerialSuffix);

internal enum IdentityRoute { Sat16, Sat12, AtaProperty, AtaPassThrough, NvmeProperty }

internal static class NativeMediaIdentity
{
    internal static (IdentityRoute Route, PhysicalMediaIdentity Identity) Identify(SafeFileHandle disk)
    {
        foreach (var route in new[] { IdentityRoute.Sat16, IdentityRoute.Sat12, IdentityRoute.AtaProperty, IdentityRoute.AtaPassThrough, IdentityRoute.NvmeProperty })
            if (Read(disk, route) is { } identity)
                return (route, identity);
        throw new IOException("SSD reconhecido, mas nenhuma consulta ATA/SAT ou NVMe forneceu identidade nativa suficiente da mídia. Gravação indisponível neste adaptador.");
    }

    internal static PhysicalMediaIdentity? Read(SafeFileHandle disk, IdentityRoute route)
    {
        var data = route switch
        {
            IdentityRoute.Sat16 => IdentifySat(disk, true),
            IdentityRoute.Sat12 => IdentifySat(disk, false),
            IdentityRoute.AtaProperty => IdentifyProtocol(disk, false),
            IdentityRoute.AtaPassThrough => IdentifyAtaDirect(disk),
            IdentityRoute.NvmeProperty => IdentifyProtocol(disk, true),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        return data is null ? null : Parse(data, route == IdentityRoute.NvmeProperty);
    }

    internal static PhysicalMediaIdentity? Parse(ReadOnlySpan<byte> identify, bool nvme)
    {
        if (identify.Length != (nvme ? 4096 : 512))
            return null;
        // ATA word 255 includes an optional integrity signature and checksum.
        if (!nvme && identify[510] == 0xa5)
        {
            byte checksum = 0;
            foreach (var value in identify)
                checksum = unchecked((byte)(checksum + value));
            if (checksum != 0)
                return null;
        }
        var data = IdentifyText(identify.Slice(nvme ? 4 : 20, 20), swapWords: !nvme);
        if (data.Any(value => value != 0 && (value < 32 || value > 126)))
            return null;
        var serial = Encoding.ASCII.GetString(data).Trim('\0', ' ').ToUpperInvariant();
        bool validSerial = serial.Length >= 4 && !serial.Any(char.IsControl) && !serial.All(character => character == serial[0]) &&
            serial.Any(character => char.IsAsciiLetterOrDigit(character) && character != '0') &&
            serial is not ("UNKNOWN" or "NONE" or "DEFAULT" or "N/A" or "123456789" or "1234567890");
        string? wwn = nvme ? null : AtaWorldWideName(identify);
        if (!validSerial && wwn is null)
            return null;
        // Controller serials alone cannot distinguish NVMe namespaces.
        if (nvme && U32(identify, 516) != 1)
            return null;
        var source = nvme ? "NVMe Identify" : "ATA IDENTIFY";
        var scope = nvme ? BinaryPrimitives.ReadUInt16LittleEndian(identify).ToString("X4") :
            Encoding.ASCII.GetString(IdentifyText(identify.Slice(54, 40), swapWords: true)).Trim('\0', ' ').ToUpperInvariant();
        if (scope.Length == 0 || scope.Any(char.IsControl) || (nvme && scope is "0000" or "FFFF"))
            return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"{source}\0{scope}\0{(validSerial ? serial : "")}\0{wwn}")));
        return new(source, key, (validSerial ? serial : wwn!)[^4..]);
    }

    internal static bool MatchesBenchAta(SafeFileHandle disk, string serialSha256, string suffix, string firmware)
    {
        var data = IdentifySat(disk, true);
        if (data is null || Parse(data, false) is not { } identity || identity.SerialSuffix != suffix)
            return false;
        var serial = Encoding.ASCII.GetString(IdentifyText(data.AsSpan(20, 20), swapWords: true)).Trim(' ', '\0');
        var revision = Encoding.ASCII.GetString(IdentifyText(data.AsSpan(46, 8), swapWords: true)).Trim(' ', '\0');
        return revision == firmware && Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(serial))) == serialSha256;
    }

    private static string? AtaWorldWideName(ReadOnlySpan<byte> data)
    {
        ushort support = BinaryPrimitives.ReadUInt16LittleEndian(data[168..]);
        ushort first = BinaryPrimitives.ReadUInt16LittleEndian(data[216..]);
        if ((support & 0xc100) != 0x4100 || (first & 0xf000) != 0x5000)
            return null;
        return string.Concat(first.ToString("X4"), BinaryPrimitives.ReadUInt16LittleEndian(data[218..]).ToString("X4"),
            BinaryPrimitives.ReadUInt16LittleEndian(data[220..]).ToString("X4"),
            BinaryPrimitives.ReadUInt16LittleEndian(data[222..]).ToString("X4"));
    }

    private static byte[] IdentifyText(ReadOnlySpan<byte> text, bool swapWords)
    {
        var data = text.ToArray();
        if (swapWords)
            for (var index = 0; index < data.Length; index += 2)
                (data[index], data[index + 1]) = (data[index + 1], data[index]);
        return data;
    }

    private static byte[]? IdentifySat(SafeFileHandle disk, bool longCdb)
    {
        // SCSI_PASS_THROUGH on Windows x64. Both CDBs send only ATA IDENTIFY (PIO data-in).
        if (!Environment.Is64BitProcess)
            return null;
        const int payload = 120, bytes = 512;
        byte[] cdb = longCdb
            ? [0x85, 8, 0x0e, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0xec, 0]
            : [0xa1, 8, 0x0e, 0, 1, 0, 0, 0, 0, 0xec, 0, 0];
        var input = new byte[payload + bytes];
        input[0] = 56;
        input[6] = (byte)cdb.Length;
        input[7] = 64;
        input[8] = 1;
        Put(input, 12, bytes);
        Put(input, 16, 4);
        Put(input, 24, payload);
        Put(input, 32, 56);
        cdb.CopyTo(input, 36);
        return Query(disk, 0x0004d004, input, out var result, out int used) &&
            used >= payload + bytes && result[2] == 0 && U32(result, 12) == bytes
            ? result.AsSpan(payload, bytes).ToArray() : null;
    }

    private static byte[]? IdentifyProtocol(SafeFileHandle disk, bool nvme)
    {
        const int header = 8, protocolHeader = 40;
        int length = nvme ? 4096 : 512;
        uint protocol = nvme ? 3u : 2u;
        var input = new byte[header + protocolHeader + length];
        Put(input, 0, nvme ? 49u : 50u); // StorageAdapterProtocolSpecificProperty / StorageDeviceProtocolSpecificProperty
        Put(input, 8, protocol);
        Put(input, 12, 1); // Identify
        Put(input, 16, nvme ? 1u : 0u); // NVMe Identify Controller
        Put(input, 24, protocolHeader);
        Put(input, 28, (uint)length);
        if (!Query(disk, 0x002d1400, input, out var result, out int used) ||
            used < header + protocolHeader || U32(result, 8) != protocol || U32(result, 12) != 1)
            return null;
        uint offset = U32(result, 24);
        return offset >= protocolHeader && offset <= used - header - length && U32(result, 28) >= length
            ? result.AsSpan(header + (int)offset, length).ToArray() : null;
    }

    private static byte[]? IdentifyAtaDirect(SafeFileHandle disk)
    {
        if (!Environment.Is64BitProcess)
            return null;
        const int header = 48, bytes = 512;
        var request = new byte[header + bytes];
        request[0] = header;
        request[2] = 2; // ATA_FLAGS_DATA_IN
        Put(request, 8, bytes);
        Put(request, 12, 4);
        Put(request, 24, header);
        request[46] = 0xec; // IDENTIFY DEVICE only
        return Query(disk, 0x0004d02c, request, out var response, out int used)
            ? ParseAtaPassThrough(response, used) : null;
    }

    internal static byte[]? ParseAtaPassThrough(ReadOnlySpan<byte> response, int used)
    {
        const int header = 48, bytes = 512;
        if (used < header + bytes || used > response.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(response) != header || U32(response, 8) != bytes ||
            BinaryPrimitives.ReadUInt64LittleEndian(response[24..]) != header || (response[46] & 0xa1) != 0)
            return null;
        return response.Slice(header, bytes).ToArray();
    }

    private static bool Query(SafeFileHandle disk, uint code, byte[] input, out byte[] result, out int used)
    {
        result = new byte[input.Length];
        return StorageVolumes.DeviceIoControl(disk, code, input, input.Length, result, result.Length, out used, 0);
    }

    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static void Put(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
}
