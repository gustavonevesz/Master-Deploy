using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

internal static class PhysicalSectorWriter
{
    internal static void DemandAuthorization() =>
        throw new InvalidOperationException("A primeira gravação física requer autorização e homologação em estação isolada.");

    private static string OperationalRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Master Deploy");

    internal static FileStream OpenOperationLock()
    {
        var path = Path.Combine(OperationalRoot, "physical-transfer.lock");
        try
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("O arquivo de exclusão da operação foi redirecionado.");
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new IOException("Já existe uma operação física em andamento ou o bloqueio exclusivo está indisponível.", error);
        }
    }

    internal static PhysicalDisk Bind(PhysicalPlan plan, DiskGeometry geometry)
    {
        if (StorageVolumes.ObserveGeometry(plan.Target) != geometry)
            throw new IOException("A geometria do SSD mudou antes da autorização.");
        return PhysicalDisk.Open(plan.Target, geometry);
    }

    internal static async Task TransferAsync(PhysicalPlan plan, DiskGeometry geometry, string rawPath,
        SectorImageSeal seal, PhysicalDisk destination, PhysicalWriteChallenge challenge, Guid approval, CancellationToken token,
        PhysicalSparseManifest? manifest = null, Action<string>? progress = null)
    {
        if (!challenge.Matches(plan, geometry, seal, destination.Identity, approval, DateTimeOffset.UtcNow, manifest?.Sha256))
            DemandAuthorization();
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("O executor exige a elevação administrativa.");
        destination.Consume();
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(token, destination.Disconnected);
        token = alive.Token;
        using var permit = new PhysicalWritePermit(plan, geometry, seal, destination.DemandConnection,
            sparseManifestSha256: challenge.SparseManifestSha256);
        permit.Consume(plan, geometry, seal, DateTimeOffset.UtcNow, manifest?.Sha256);
        if (!Path.IsPathFullyQualified(rawPath) || rawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(rawPath), ".raw", StringComparison.OrdinalIgnoreCase) ||
            geometry.Bytes != plan.Target.Size)
            throw new InvalidDataException("É necessário um arquivo RAW local com a geometria autorizada.");

        var storage = new WindowsStorage();
        var stateBeforeJournal = await storage.ReadAsync(token);
        var applicationData = OperationalRoot;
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
        PhysicalProtocol.RequireOperationalDirectory(journalFolder);
        using var journal = new PhysicalTransferJournal(Path.Combine(journalFolder, $"{plan.Id:N}.jsonl"), plan.Id);
        JournaledSectorTransfer? transfer = null;
        try
        {
            journal.Record("Validando destino e origem", detail: JsonSerializer.Serialize(
                new { plan.Target, destination.Identity, Geometry = geometry, RawSha256 = seal.Sha256, seal.ImageSha256,
                    Mode = manifest is null ? "Integral" : "Inteligente", SparseManifestSha256 = manifest?.Sha256 }));
            using var source = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20,
                manifest is null ? FileOptions.SequentialScan : FileOptions.RandomAccess);
            if (plan.BootFirmware == Firmware.Uefi)
                DeploymentImageSpec.ValidateGptSignatures(source, geometry.Bytes);
            if (manifest is not null)
            {
                var previous = PhysicalTransferJournal.FindFullSourceValidation(journalFolder, plan.Id, geometry, seal.Sha256, manifest.Sha256, token);
                progress?.Invoke(previous.HasValue ? "Conferindo os blocos e lacunas com validação integral anterior…" : "Conferindo a integridade do RAW e do mapa…");
                journal.Record(previous.HasValue ? "Conferindo o RAW com prova integral anterior" : "Conferindo o RAW e todas as faixas do mapa selado",
                    detail: previous?.ToString("N"));
                var sourceClock = System.Diagnostics.Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;
                var proveUnallocated = AllocatedFileRanges.TryProveUnallocated(source.SafeFileHandle, source.Length);
                void ReportSource(long bytes)
                {
                    var elapsed = sourceClock.Elapsed;
                    if (progress is null || elapsed - lastReport < TimeSpan.FromSeconds(4))
                        return;
                    lastReport = elapsed;
                    progress(JournaledSectorTransfer.DescribeProgress("Conferindo RAW e mapa", bytes, geometry.Bytes, elapsed));
                }
                var validation = previous.HasValue
                    ? SectorTransfer.ValidatePreviouslyVerifiedSparseSource(source, manifest.Seal, geometry.LogicalSector, token, ReportSource, proveUnallocated)
                    : SectorTransfer.ValidateSparseSource(source, manifest.Seal, geometry.LogicalSector, token, ReportSource, proveUnallocated);
                journal.Record(previous.HasValue ? "Validação do mapa e dos setores concluída" : "Validação integral do RAW concluída",
                    detail: JsonSerializer.Serialize(new { Validation = validation, Seconds = sourceClock.Elapsed.TotalSeconds, PreviousOperation = previous,
                        ReadBytesPerSecond = validation.BytesRead / Math.Max(sourceClock.Elapsed.TotalSeconds, 0.001) }));
            }
            var evidence = await PhysicalPreflightReader.ReadAsync(plan.Target, plan.Source.Path, token, checkRecovery: true);
            if (evidence.IdentificationIssues.Count != 0)
                throw new InvalidOperationException(string.Join(" ", evidence.IdentificationIssues));
            var state = await storage.ReadAsync(token);
            var protectedPaths = evidence.ProtectedPaths.Append(StorageVolumes.ObserveOpened("Origem RAW", source.SafeFileHandle))
                .Append(StorageVolumes.Observe("Diário da gravação", journalFolder)).ToArray();
            if (manifest is not null)
                protectedPaths = [.. protectedPaths, StorageVolumes.ObserveOpened("Mapa selado", manifest.Handle)];
            var volumes = StorageVolumes.ObserveTargetVolumes(plan.Target, state);
            var issues = TargetProtection.FindIssues(plan.Target, state, StorageVolumes.ObserveInterface(plan.Target), protectedPaths, volumes);
            if (issues.Count != 0)
                throw new InvalidOperationException(string.Join(" ", issues));

            token.ThrowIfCancellationRequested();
            permit.DemandLiveIdentity();
            progress?.Invoke("Bloqueando os volumes do SSD autorizado…");
            journal.Record("Bloqueando volumes do SSD autorizado");
            destination.LockVolumes(volumes);
            transfer = new JournaledSectorTransfer(destination, journal, permit, geometry.Bytes, token)
                { Progress = progress, ReuseUnchangedZeros = manifest is not null };
            progress?.Invoke("Gravando o Windows e verificando as regiões zeradas…");
            transfer.CopyAndVerify(source, geometry.LogicalSector, seal.Sha256, manifest?.Seal, token);
            transfer.Record("Gravação e releitura pelo handle concluídas");
        }
        catch (Exception error)
        {
            var detail = destination.ConnectionLossReason is { } reason
                ? $"{error.Message} | Continuidade: {reason}"
                : error.Message;
            try
            {
                if (transfer is null)
                    journal.Record("Falha antes da transferência", detail: detail);
                else
                    transfer.Record("Sessão interrompida", detail);
            }
            catch (Exception journalError) { throw new AggregateException(error, journalError); }
            throw;
        }
    }

    internal static async Task<string> VerifyAfterReconnectAsync(PhysicalMediaIdentity expected, DiskSnapshot selectedNow,
        DiskGeometry geometry, string isoPath, string expectedRawSha256, CancellationToken token,
        Firmware firmware = Firmware.Legacy)
    {
        geometry.Validate(firmware);
        var check = await PhysicalPreflightReader.ReadAsync(selectedNow, isoPath, token, checkRecovery: true);
        if (check.IdentificationIssues.Count != 0)
            throw new IOException(string.Join(" ", check.IdentificationIssues));
        token.ThrowIfCancellationRequested();
        // SAT requires read/write access rights. This path issues IDENTIFY and reads only.
        using var disk = PhysicalDisk.Open(selectedNow, geometry);
        if (disk.Identity != expected)
            throw new InvalidDataException("A identidade nativa do dispositivo reconectado diverge da autorização.");
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(token, disk.Disconnected);
        return SectorTransfer.VerifyReadback(disk, geometry.Bytes, geometry.LogicalSector, expectedRawSha256, alive.Token);
    }

    internal sealed class PhysicalDisk : ISectorDestination, IDisposable
    {
        private const uint GetDeviceNumber = 0x002d1080, QueryProperty = 0x002d1400;
        private const uint LockVolume = 0x00090018, DismountVolume = 0x00090020;
        private readonly SafeFileHandle disk;
        private readonly DiskSnapshot target;
        private readonly DiskGeometry geometry;
        private readonly PhysicalIdentityContinuity continuity = new();
        private readonly DiskRemovalMonitor monitor;
        private readonly List<SafeFileHandle> lockedVolumes = [];
        private readonly IdentityRoute route;
        private int consumed;

        internal PhysicalMediaIdentity Identity { get; }
        internal string NativeIdentityMethod => route.ToString();
        internal CancellationToken Disconnected => continuity.Token;
        internal string? ConnectionLossReason => continuity.LossReason;

        internal void DemandConnection() => continuity.Demand();

        private PhysicalDisk(SafeFileHandle disk, DiskSnapshot target, DiskGeometry geometry)
        {
            this.disk = disk;
            this.target = target;
            this.geometry = geometry;
            monitor = new(disk, continuity);
            try
            {
                RecheckInterface();
                (route, Identity) = NativeMediaIdentity.Identify(disk);
                Revalidate();
            }
            catch
            {
                monitor.Dispose();
                continuity.Dispose();
                throw;
            }
        }

        internal static PhysicalDisk Open(DiskSnapshot target, DiskGeometry geometry)
        {
            var device = StorageVolumes.ObserveInterface(target);
            if (device.Issue is not null || device.ObservedDisk != target.Number)
                throw new IOException(device.Issue ?? "A interface física do SSD mudou.");
            var handle = StorageVolumes.OpenDevice(target.DevicePath!, 0xc0000000, 3, 0x80000000);
            try { return new PhysicalDisk(handle, target, geometry); }
            catch { handle.Dispose(); throw; }
        }

        internal void DemandBenchAta(string serialSha256, string suffix, string firmware)
        {
            Revalidate();
            if (!NativeMediaIdentity.MatchesBenchAta(disk, serialSha256, suffix, firmware))
            {
                continuity.Invalidate("Série ATA ou firmware diverge da bancada autorizada");
                continuity.Demand();
            }
            continuity.Demand();
        }

        internal void Consume()
        {
            if (Interlocked.Exchange(ref consumed, 1) != 0)
                throw new InvalidOperationException("A autorização desta sessão já foi utilizada.");
        }

        internal void LockVolumes(TargetVolumeObservation volumes)
        {
            foreach (var volume in volumes.Volumes)
            {
                Revalidate();
                if (volume.MicrosoftReserved)
                    continue;
                var volumePath = volume.GuidPath ?? throw new IOException("O volume não tem GUID verificável.");
                var handle = StorageVolumes.OpenDevice(volumePath, 0xc0000000, 3, 0);
                lockedVolumes.Add(handle);
                var partition = target.Partitions.Single(part => part.Number == volume.PartitionNumber);
                CheckExtent(handle, target.Number, partition);
                Revalidate();
                Control(handle, LockVolume);
                CheckExtent(handle, target.Number, partition);
                Revalidate();
                Control(handle, DismountVolume);
            }
            Revalidate();
        }

        public void Revalidate()
        {
            try
            {
                RecheckInterface();
                continuity.Match(Identity, NativeMediaIdentity.Read(disk, route));
            }
            catch (Exception error)
            {
                continuity.Invalidate($"Falha na revalidação: {error.Message}");
                throw;
            }
        }

        private void RecheckInterface()
        {
            continuity.Demand();
            var number = new byte[12];
            if (!StorageVolumes.DeviceIoControl(disk, GetDeviceNumber, 0, 0, number, number.Length, out int size, 0) ||
                size != 12 || BinaryPrimitives.ReadInt32LittleEndian(number) != 7 ||
                BinaryPrimitives.ReadInt32LittleEndian(number.AsSpan(4)) != target.Number ||
                StorageVolumes.ReadGeometry(disk) != geometry)
                throw new IOException("A interface ou geometria do SSD deixou de corresponder à sessão.");
            var response = new byte[4096];
            if (!StorageVolumes.DeviceIoControl(disk, QueryProperty, new byte[12], 12, response, response.Length, out size, 0) ||
                size < 36 || size > response.Length || BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(28)) != 7)
                throw new IOException("A interface deixou de ser confirmada como USB.");
            continuity.Demand();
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

        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            continuity.Demand();
            try { RandomAccess.Write(disk, data, offset); }
            catch (Exception error)
            {
                continuity.Invalidate($"Falha de escrita no offset {offset}: {error.Message}");
                throw;
            }
        }
        public int Read(long offset, Span<byte> data)
        {
            continuity.Demand();
            try
            {
                int bytes = RandomAccess.Read(disk, data, offset);
                if (bytes != data.Length)
                    throw new IOException($"Leitura incompleta no offset {offset}.");
                continuity.Demand();
                return bytes;
            }
            catch (Exception error)
            {
                continuity.Invalidate($"Falha de leitura no offset {offset}: {error.Message}");
                throw;
            }
        }
        public void Flush()
        {
            Revalidate();
            try { RandomAccess.FlushToDisk(disk); }
            catch (Exception error)
            {
                continuity.Invalidate($"Falha no flush: {error.Message}");
                throw;
            }
            continuity.Demand();
        }
        public void Dispose()
        {
            continuity.Invalidate();
            monitor.Dispose();
            disk.Dispose();
            foreach (var volume in lockedVolumes) volume.Dispose();
            continuity.Dispose();
        }
    }
}
