#if BENCH_QUALIFICATION
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using MasterDeploy.Windows;

namespace MasterDeploy.Executor;

internal static class BenchPreparation
{
    internal static async Task<int> RunAsync(string serialHash, string suffix, string firmware, long bytes,
        long? trialLba = null, string? expectedMbr = null)
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator) ||
                serialHash is not { Length: 64 } || !serialHash.All(Uri.IsHexDigit) || suffix.Length != 4 ||
                firmware.Length is < 1 or > 8 || bytes <= 0)
                throw new UnauthorizedAccessException("A bancada exige elevação e identidade ATA completa.");
            PhysicalProtocol.RequireInstalledDirectory(Environment.ProcessPath!);
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            using var operationLock = PhysicalSectorWriter.OpenOperationLock();
            using var setup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var state = await new WindowsStorage().ReadAsync(setup.Token);
            var candidates = state.Disks.Where(disk => disk.Bus == "USB").ToArray();
            if (state.Disks.Length != 2 || candidates.Length != 1 ||
                state.Disks.Count(disk => disk.IsBoot == true && disk.IsSystem == true && disk.Bus != "USB") != 1)
                throw new IOException("A bancada exige apenas o disco interno protegido e um destino USB.");
            var target = candidates[0];
            if (target.Size != bytes || target.LogicalSector != 512 || target.PhysicalSector != 512)
                throw new IOException("O destino diverge da geometria autorizada.");
            var check = await PhysicalPreflightReader.ReadAsync(target, root, setup.Token, checkRecovery: true);
            if (check.IdentificationIssues.Count > 0)
                throw new IOException(string.Join(" ", check.IdentificationIssues));
            var geometry = StorageVolumes.ObserveGeometry(target);
            geometry.ValidateLegacy();
            if (geometry.Bytes != bytes)
                throw new IOException("A capacidade nativa diverge da autorização.");

            using var disk = PhysicalSectorWriter.PhysicalDisk.Open(target, geometry);
            using var alive = CancellationTokenSource.CreateLinkedTokenSource(setup.Token, disk.Disconnected);
            var token = alive.Token;
            disk.DemandBenchAta(serialHash, suffix, firmware);
            var id = Guid.NewGuid();
            using var journal = new PhysicalTransferJournal(Path.Combine(root, $"bench-{id:N}.jsonl"), id);
            Console.WriteLine($"Diário: bench-{id:N}.jsonl");
            try
            {
                byte[] mbr = new byte[BenchExtent.Sector];
                if (disk.Read(0, mbr) != mbr.Length)
                    throw new IOException("MBR incompleto.");
                if (trialLba is { } lba)
                {
                    var trial = new BenchExtent(checked(lba * BenchExtent.Sector));
                    trial.DemandFree(target, mbr, expectedMbr);
                    disk.LockVolumes(check.Volumes);
                    if (disk.Read(0, mbr) != mbr.Length)
                        throw new IOException("MBR incompleto após bloquear os volumes.");
                    trial.DemandFree(target, mbr, expectedMbr);
                    disk.Consume();
                    disk.DemandBenchAta(serialHash, suffix, firmware);
                    using (var proof = new FileStream(Path.Combine(root, "trial-consumed"), FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        proof.Write(id.ToByteArray());
                        proof.Flush(flushToDisk: true);
                    }
                    trial.RunIntelligentTrial(disk, journal, () => disk.DemandBenchAta(serialHash, suffix, firmware), token);
                    Console.WriteLine("Limpeza seletiva e releitura das quatro janelas concluídas.");
                    return 0;
                }
                var (area, nextMbr) = BenchExtent.Plan(mbr, target);
                journal.Record("Identidade e layout confirmados", detail: JsonSerializer.Serialize(new
                {
                    disk.Identity, Firmware = firmware, Geometry = geometry,
                    StartLba = area.Offset / BenchExtent.Sector,
                    EndLbaExclusive = (area.Offset + BenchExtent.Length) / BenchExtent.Sector,
                    OriginalMbrSha256 = Convert.ToHexString(SHA256.HashData(mbr)),
                    OriginalMbr = Convert.ToBase64String(mbr)
                }));
                disk.LockVolumes(check.Volumes);
                byte[] lockedMbr = new byte[BenchExtent.Sector];
                if (disk.Read(0, lockedMbr) != lockedMbr.Length || !lockedMbr.AsSpan().SequenceEqual(mbr))
                    throw new IOException("O MBR mudou durante o bloqueio.");
                var baseline = area.HashWindows(disk, token);
                journal.Record("Hashes anteriores à alteração", detail: JsonSerializer.Serialize(baseline));
                disk.Consume();
                disk.DemandBenchAta(serialHash, suffix, firmware);
                var hash = BenchExtent.WriteMbr(disk, nextMbr, stage => journal.Record(stage), token);
                var after = area.HashWindows(disk, token);
                if (!after.SequenceEqual(baseline))
                    throw new IOException("A área mudou durante a preparação.");
                disk.DemandBenchAta(serialHash, suffix, firmware);
                journal.Record("Preparação confirmada pelo mesmo handle", 512, 512, 512, true,
                    JsonSerializer.Serialize(new { NewMbrSha256 = hash, WindowSha256 = after }), 0);
                Console.WriteLine("MBR e área verificados pelo mesmo handle.");
                return 0;
            }
            catch (Exception error)
            {
                journal.Record("Interrompido", detail: error.Message);
                throw;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 5;
        }
    }
}
#endif
