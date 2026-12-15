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

    internal static PhysicalWritePermit BindReadOnlyWitness(PhysicalPlan plan, DiskGeometry geometry,
        SectorImageSeal seal, string approvedImageSha256, DateTimeOffset now)
    {
        plan.Validate(plan.Id, now);
        seal.Validate(plan.Source, geometry, approvedImageSha256);
        if (StorageVolumes.ObserveGeometry(plan.Target) != geometry)
            throw new IOException("A geometria do SSD mudou antes da autorização.");

        var handle = StorageVolumes.OpenDevice(plan.Target.DevicePath!, 0, 7, 0);
        try
        {
            var witness = new PhysicalDisk(handle, plan.Target, geometry, []);
            witness.Revalidate();
            return new PhysicalWritePermit(plan, geometry, seal, witness.Revalidate, witness);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static async Task TransferAsync(PhysicalPlan plan, DiskGeometry geometry, string rawPath,
        SectorImageSeal seal, PhysicalWritePermit permit, CancellationToken token, IProgress<long>? progress = null)
    {
        DemandAuthorization(); // This gate precedes opening any write handle, locking, dismounting or journaling a write.
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("O executor exige a elevação administrativa.");
        permit.Consume(plan, geometry, seal, DateTimeOffset.UtcNow);
        if (!Path.IsPathFullyQualified(rawPath) || rawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(rawPath), ".raw", StringComparison.OrdinalIgnoreCase) ||
            geometry.Bytes != plan.Target.Size)
            throw new InvalidDataException("É necessário um arquivo RAW local com a geometria autorizada.");

        var storage = new WindowsStorage();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var stateBeforeJournal = await storage.ReadAsync(token);
        var applicationData = Path.Combine(profile, "MasterDeploy");
        var journalFolder = Path.Combine(applicationData, "PhysicalTransfers");
        var directory = Directory.Exists(journalFolder) ? journalFolder : applicationData;
        var journalVolume = StorageVolumes.Observe("Diário da gravação", directory);
        if ((File.GetAttributes(applicationData) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            StoragePreflight.Recheck(plan.Target, stateBeforeJournal).Safety != DiskSafety.ReadOnlyInventory ||
            journalVolume.Issue is not null || journalVolume.Disks.Length == 0 ||
            journalVolume.Disks.Contains(plan.Target.Number) ||
            journalVolume.Disks.Any(number => stateBeforeJournal.Disks.Count(disk => disk.Number == number) != 1))
            throw new IOException("Não foi possível garantir o armazenamento protegido do diário.");
        Directory.CreateDirectory(journalFolder);
        using var journal = new PhysicalTransferJournal(Path.Combine(journalFolder, $"{plan.Id:N}.jsonl"), plan.Id);
        JournaledSectorTransfer? transfer = null;
        try
        {
            journal.Record("Validando destino e origem", detail: JsonSerializer.Serialize(
                new { plan.Target, Geometry = geometry, RawSha256 = seal.Sha256, seal.ImageSha256 }));
            using var source = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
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

            token.ThrowIfCancellationRequested();
            permit.DemandLiveIdentity();
            journal.Record("Abrindo destino e bloqueando volumes");
            using var destination = PhysicalDisk.Open(plan.Target, geometry, volumes, permit.DemandLiveIdentity);
            transfer = new JournaledSectorTransfer(destination, journal, permit, geometry.Bytes);
            SectorTransfer.CopyAndVerify(source, geometry.Bytes, geometry.LogicalSector, seal.Sha256, transfer,
                () => transfer.Record("Intenção de gravação"), token, progress, transfer.ConfirmRead);
            transfer.Record("Gravação e releitura pelo handle concluídas");
        }
        catch (Exception error)
        {
            try
            {
                if (transfer is null)
                    journal.Record("Falha antes da transferência", detail: error.Message);
                else
                    transfer.Record("Sessão interrompida", error.Message);
            }
            catch (Exception journalError) { throw new AggregateException(error, journalError); }
            throw;
        }
    }

    internal static async Task<string> VerifyAfterReconnectAsync(DiskSnapshot previouslyAuthorized, DiskSnapshot selectedNow,
        DiskGeometry geometry, string isoPath, string expectedRawSha256, CancellationToken token)
    {
        geometry.ValidateLegacy();
        if (!StoragePolicy.SameDisk(previouslyAuthorized, selectedNow) || selectedNow.Size != geometry.Bytes)
            throw new InvalidDataException("O dispositivo reconectado diverge do SSD autorizado.");
        var check = await PhysicalPreflightReader.ReadAsync(selectedNow, isoPath, token, checkRecovery: true);
        if (check.IdentificationIssues.Count != 0)
            throw new IOException(string.Join(" ", check.IdentificationIssues));
        token.ThrowIfCancellationRequested();
        using var handle = StorageVolumes.OpenDevice(selectedNow.DevicePath!, 0x80000000, 3, 0);
        using var disk = new PhysicalDisk(handle, selectedNow, geometry, []);
        return SectorTransfer.VerifyReadback(disk, geometry.Bytes, geometry.LogicalSector, expectedRawSha256, token);
    }

    private sealed class PhysicalDisk(SafeFileHandle disk, DiskSnapshot target, DiskGeometry geometry,
        IReadOnlyList<SafeFileHandle> lockedVolumes) : ISectorDestination, IDisposable
    {
        private const uint ReadWrite = 0xc0000000, ShareReadWrite = 3, WriteThrough = 0x80000000;
        private const uint GetDeviceNumber = 0x002d1080, QueryProperty = 0x002d1400;
        private const uint LockVolume = 0x00090018, DismountVolume = 0x00090020;

        public static PhysicalDisk Open(DiskSnapshot target, DiskGeometry expected, TargetVolumeObservation volumes, Action verifyHeldIdentity)
        {
            var path = target.DevicePath ?? throw new IOException("O SSD não tem interface física verificável.");
            var acquired = new List<SafeFileHandle>();
            SafeFileHandle? writer = null;
            try
            {
                verifyHeldIdentity();
                writer = StorageVolumes.OpenDevice(path, ReadWrite, ShareReadWrite, WriteThrough);
                var destination = new PhysicalDisk(writer, target, expected, acquired);
                destination.Revalidate();
                foreach (var volume in volumes.Volumes)
                {
                    verifyHeldIdentity();
                    destination.Revalidate();
                    var volumePath = volume.GuidPath ?? throw new IOException("O volume não tem GUID verificável.");
                    var handle = StorageVolumes.OpenDevice(volumePath, ReadWrite, ShareReadWrite, 0);
                    acquired.Add(handle);
                    var partition = target.Partitions.Single(part => part.Number == volume.PartitionNumber);
                    CheckExtent(handle, target.Number, partition);
                    Control(handle, LockVolume);
                    CheckExtent(handle, target.Number, partition);
                    verifyHeldIdentity();
                    destination.Revalidate();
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
