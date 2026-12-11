using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

// Kept private to the privileged storage adapter. The current build admits no physical write request.
internal static class PhysicalSectorWriter
{
    internal static void DemandAuthorization() =>
        throw new InvalidOperationException("A primeira gravação física requer autorização e homologação em estação isolada.");

    internal static async Task TransferAsync(PhysicalPlan plan, DiskGeometry geometry, string rawPath,
        SectorImageSeal seal, string authorizedImageSha256, CancellationToken token, IProgress<long>? progress = null)
    {
        DemandAuthorization(); // This gate precedes opening any write handle, locking, dismounting or journaling a write.
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("O executor exige a elevação administrativa.");
        plan.Validate(plan.Id, DateTimeOffset.UtcNow);
        seal.Validate(plan.Source, geometry, authorizedImageSha256);
        if (!Path.IsPathFullyQualified(rawPath) || rawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(rawPath), ".raw", StringComparison.OrdinalIgnoreCase) ||
            geometry.Bytes != plan.Target.Size)
            throw new InvalidDataException("É necessário um arquivo RAW local com a geometria autorizada.");

        var storage = new WindowsStorage();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var journalFolder = Path.Combine(profile, "MasterDeploy", "PhysicalTransfers");
        Directory.CreateDirectory(journalFolder);
        using var source = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var journal = new FileStream(Path.Combine(journalFolder, $"{plan.Id:N}.jsonl"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        var evidence = await PhysicalPreflightReader.ReadAsync(plan.Target, plan.Source.Path, token, checkRecovery: true);
        if (evidence.IdentificationIssues.Count != 0)
            throw new InvalidOperationException(string.Join(" ", evidence.IdentificationIssues));
        var state = await storage.ReadAsync(token);
        var protectedPaths = evidence.ProtectedPaths.Append(StorageVolumes.Observe("Origem RAW", rawPath))
            .Append(StorageVolumes.Observe("Diário da gravação", journalFolder)).ToArray();
        var volumes = StorageVolumes.ObserveTargetVolumes(plan.Target, state);
        var issues = TargetProtection.FindIssues(plan.Target, state, StorageVolumes.ObserveInterface(plan.Target), protectedPaths, volumes);
        if (issues.Count != 0)
            throw new InvalidOperationException(string.Join(" ", issues));

        void Record(string stage, string? detail = null)
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new { plan.Id, At = DateTimeOffset.UtcNow, Stage = stage, Detail = detail });
            journal.Write(data);
            journal.WriteByte((byte)'\n');
            journal.Flush(flushToDisk: true);
        }

        using var destination = PhysicalDisk.Open(plan.Target, geometry, volumes);
        bool started = false;
        try
        {
            SectorTransfer.CopyAndVerify(source, geometry.Bytes, geometry.LogicalSector, seal.Sha256, destination, () =>
            {
                Record("Intenção de gravação", JsonSerializer.Serialize(new { plan.Target, Geometry = geometry, RawSha256 = seal.Sha256, seal.ImageSha256 }));
                started = true;
            }, token, progress);
            Record("Gravação persistida e verificada");
        }
        catch (Exception error)
        {
            try { Record(started ? "Inspeção necessária. Escrita interrompida." : "Falha antes da escrita", error.Message); }
            catch (Exception journalError) { throw new AggregateException(error, journalError); }
            throw;
        }
    }

    private sealed class PhysicalDisk(SafeFileHandle disk, DiskSnapshot target, DiskGeometry geometry,
        IReadOnlyList<SafeFileHandle> lockedVolumes) : ISectorDestination, IDisposable
    {
        private const uint ReadWrite = 0xc0000000, ShareReadWrite = 3, WriteThrough = 0x80000000;
        private const uint GetDeviceNumber = 0x002d1080, QueryProperty = 0x002d1400;
        private const uint LockVolume = 0x00090018, DismountVolume = 0x00090020;

        public static PhysicalDisk Open(DiskSnapshot target, DiskGeometry expected, TargetVolumeObservation volumes)
        {
            var path = target.DevicePath ?? throw new IOException("O SSD não tem interface física verificável.");
            var acquired = new List<SafeFileHandle>();
            SafeFileHandle? writer = null;
            try
            {
                writer = StorageVolumes.OpenDevice(path, ReadWrite, ShareReadWrite, WriteThrough);
                var destination = new PhysicalDisk(writer, target, expected, acquired);
                destination.Revalidate();
                foreach (var volume in volumes.Volumes)
                {
                    var volumePath = volume.GuidPath ?? throw new IOException("O volume não tem GUID verificável.");
                    var handle = StorageVolumes.OpenDevice(volumePath, ReadWrite, ShareReadWrite, 0);
                    acquired.Add(handle);
                    var partition = target.Partitions.Single(part => part.Number == volume.PartitionNumber);
                    CheckExtent(handle, target.Number, partition);
                    Control(handle, LockVolume);
                    CheckExtent(handle, target.Number, partition);
                    Control(handle, DismountVolume);
                }
                destination.Revalidate();
                return destination;
            }
            catch
            {
                foreach (var volume in acquired) volume.Dispose();
                writer?.Dispose();
                throw;
            }
        }

        public void Revalidate()
        {
            var identity = new byte[12];
            if (!StorageVolumes.DeviceIoControl(disk, GetDeviceNumber, 0, 0, identity, identity.Length, out int size, 0) ||
                size != 12 || BinaryPrimitives.ReadInt32LittleEndian(identity) != 7 ||
                BinaryPrimitives.ReadInt32LittleEndian(identity.AsSpan(4)) != target.Number ||
                StorageVolumes.ReadGeometry(disk) != geometry)
                throw new IOException("O handle já não corresponde ao SSD autorizado.");
            var response = new byte[4096];
            if (!StorageVolumes.DeviceIoControl(disk, QueryProperty, new byte[12], 12, response, response.Length, out size, 0) ||
                size < 36 || size > response.Length || BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(28)) != 7)
                throw new IOException("A identidade USB não foi confirmada pelo handle.");
            int start = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(24));
            if (start < 36 || start >= size)
                throw new IOException("O handle não forneceu a série do SSD.");
            var serial = response.AsSpan(start, size - start);
            int end = serial.IndexOf((byte)0);
            if (end <= 0 || !string.Equals(Encoding.ASCII.GetString(serial[..end]).Trim(), target.Serial?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("A série da unidade ligada ao handle diverge da seleção.");
        }

        private static void CheckExtent(SafeFileHandle volume, int number, PartitionSnapshot partition)
        {
            var extents = StorageVolumes.ReadExtents(volume);
            if (extents.Length != 1 || extents[0].Disk != number ||
                extents[0].Offset != partition.Offset || extents[0].Length != partition.Size)
                throw new IOException("O volume aberto diverge da partição selecionada.");
        }

        private static void Control(SafeFileHandle volume, uint operation)
        {
            if (!StorageVolumes.DeviceIoControl(volume, operation, 0, 0, [], 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível obter controle exclusivo sobre o volume.");
        }

        public void Write(long offset, ReadOnlySpan<byte> data) => RandomAccess.Write(disk, data, offset);
        public int Read(long offset, Span<byte> data) => RandomAccess.Read(disk, data, offset);
        public void Flush() => RandomAccess.FlushToDisk(disk);
        public void Dispose()
        {
            disk.Dispose();
            foreach (var volume in lockedVolumes) volume.Dispose();
        }
    }
}
