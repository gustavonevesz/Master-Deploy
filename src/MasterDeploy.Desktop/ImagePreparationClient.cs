using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using MasterDeploy.Domain;

namespace MasterDeploy.Desktop;

internal sealed record ImagePreparation(string Directory, string State, string? PreparedImage, string? VirtualClone,
    string? BootCaptures, string? Error, bool Reused = false, string? MasterSha256 = null, string? GoldenImage = null, bool Adapted = false,
    string? BasicImage = null);

internal sealed record ArtifactPreparationMetrics(string CacheMode, double LookupSeconds, double PreparationSeconds, double ExportSeconds, double MapSeconds, double TotalSeconds);
internal sealed record DeploymentArtifacts(string Raw, string Map, SectorImageSeal Seal, bool HasMap, ArtifactPreparationMetrics? Metrics = null);

internal static class ImagePreparationClient
{
    private static string RunRoot => HostEnvironment.ImageRoot;
    private static string StockPath => Path.Combine(AppContext.BaseDirectory, "Engine", "stock.zip");

    internal static string? StockPackageHash(bool stock)
    {
        if (!stock)
            return null;
        if (!File.Exists(StockPath))
            throw new IOException("Esta distribuição precisa do pacote Estoque aprovado pela TI.");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "build-manifest.json")));
        return manifest.RootElement.GetProperty("Components").EnumerateArray()
            .Where(item => item.GetProperty("Path").GetString() == "Engine/stock.zip")
            .Select(item => item.GetProperty("Sha256").GetString()).SingleOrDefault()
            ?? throw new IOException("O manifesto da instalação precisa identificar o pacote Estoque.");
    }

    internal static async Task<DeploymentArtifacts> ResolveArtifactsAsync(DeploymentSource source, DiskGeometry geometry,
        IProgress<string> progress, CancellationToken token, Firmware firmware = Firmware.Legacy, string? stockSha256 = null)
    {
        var clock = Stopwatch.StartNew();
        await HostEnvironment.ValidateImageVolumeAsync(token).ConfigureAwait(false);
        var cached = FindArtifacts(RunRoot, source, geometry, token, firmware, stockSha256);
        double lookup = clock.Elapsed.TotalSeconds, preparation = 0, export = 0, map = 0;
        string mode = "Mapa regenerado de RAW existente";
        if (cached is { HasMap: true } found)
        {
            progress.Report("RAW e mapa encontrados no cache. Conferindo no auxiliar.");
            return found with { Metrics = new("RAW e mapa reutilizados", lookup, 0, 0, 0, clock.Elapsed.TotalSeconds) };
        }

        var engine = Path.Combine(AppContext.BaseDirectory, "Engine");
        VerifyEngine(engine);
        var runner = Path.Combine(engine, "Runner", "MasterDeploy.StorageLab.exe");
        var qemu = Path.Combine(engine, "Qemu", "qemu-system-x86_64.exe");
        if (cached is null)
        {
            var phase = Stopwatch.StartNew();
            var prepared = await RunCoreAsync(source, geometry, false, progress, token, engine, firmware, stockSha256).ConfigureAwait(false);
            preparation = phase.Elapsed.TotalSeconds;
            mode = prepared.Reused ? (prepared.Adapted ? "Mestre ou derivada compatível reutilizada" : "Imagem preparada reutilizada") : "Preparação inicial";
            if (prepared is not { State: "Preparação concluída", PreparedImage: { } image })
            {
                token.ThrowIfCancellationRequested();
                throw new IOException(prepared.Error ?? "Não foi possível preparar a imagem.");
            }
            // Keep incomplete exports out of prepared-image directories and publish the seal last.
            var output = Directory.CreateDirectory(Path.Combine(RunRoot, Guid.NewGuid().ToString("N"))).FullName;
            phase.Restart();
            await ExecuteAsync(runner, output, ["materialize-sparse", qemu, image, output], progress, token).ConfigureAwait(false);
            export = phase.Elapsed.TotalSeconds;
            cached = ReadArtifacts(output, source, geometry, firmware, stockSha256) ?? throw new IOException("O motor não entregou o RAW selado.");
        }
        if (cached.HasMap)
            return cached with { Metrics = new(mode, lookup, preparation, export, map, clock.Elapsed.TotalSeconds) };

        progress.Report("Gerando o mapa de blocos do RAW…");
        var directory = Path.GetDirectoryName(cached.Raw)!;
        string temporary = Path.Combine(directory, $".map-{Guid.NewGuid():N}.json");
        var mapClock = Stopwatch.StartNew();
        try
        {
            await ExecuteAsync(runner, directory, ["sparse-seal", cached.Raw, cached.Seal.Sha256, temporary],
                progress, token).ConfigureAwait(false);
            if (File.Exists(cached.Map))
                RequireLocalEntry(cached.Map);
            File.Move(temporary, cached.Map, overwrite: true);
        }
        finally { File.Delete(temporary); }
        map = mapClock.Elapsed.TotalSeconds;
        return ReadArtifacts(directory, source, geometry, firmware, stockSha256) is { HasMap: true } complete
            ? complete with { Metrics = new(mode, lookup, preparation, export, map, clock.Elapsed.TotalSeconds) }
            : throw new IOException("O motor não entregou o mapa compatível.");
    }

    internal static DeploymentArtifacts? FindArtifacts(string root, DeploymentSource source, DiskGeometry geometry,
        CancellationToken token, Firmware firmware = Firmware.Legacy, string? stockSha256 = null)
    {
        if (!Directory.Exists(root))
            return null;
        RequireLocalEntry(root);
        DeploymentArtifacts? withoutMap = null;
        foreach (var session in Directory.EnumerateDirectories(root).OrderByDescending(Directory.GetLastWriteTimeUtc))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(session).HasFlag(FileAttributes.ReparsePoint))
                continue;
            foreach (var folder in Directory.EnumerateDirectories(session, "run-*").Prepend(session))
            {
                if (ReadArtifacts(folder, source, geometry, firmware, stockSha256) is not { } artifacts)
                    continue;
                if (artifacts.HasMap)
                    return artifacts;
                withoutMap ??= artifacts;
            }
        }
        return withoutMap;
    }

    private static DeploymentArtifacts? ReadArtifacts(string folder, DeploymentSource source, DiskGeometry geometry, Firmware firmware,
        string? stockSha256)
    {
        string raw = Path.Combine(folder, "sectors.raw");
        string metadata = Path.ChangeExtension(raw, ".json");
        string map = Path.Combine(folder, "sectors.map.json");
        if (!File.Exists(raw) || !File.Exists(metadata))
            return null;
        try
        {
            RequireLocalEntry(folder);
            RequireLocalEntry(raw);
            RequireLocalEntry(metadata);
            using var sealFile = File.OpenRead(metadata);
            if (sealFile.Length is <= 0 or > 16384)
                return null;
            var seal = JsonSerializer.Deserialize<SectorImageSeal>(sealFile, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (seal is null || new FileInfo(raw).Length != geometry.Bytes)
                return null;
            seal.Validate(source, geometry, seal.ImageSha256, firmware, stockSha256);
            return new(raw, map, seal, IsCompatibleMap(map, seal, geometry));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static bool IsCompatibleMap(string path, SectorImageSeal seal, DiskGeometry geometry)
    {
        if (!File.Exists(path))
            return false;
        RequireLocalEntry(path);
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length is <= 0 or > (32 << 20))
                return false;
            var manifest = JsonSerializer.Deserialize<SparseCloneSeal>(file);
            if (manifest is null || manifest.Bytes != geometry.Bytes ||
                !seal.Sha256.Equals(manifest.RawSha256, StringComparison.OrdinalIgnoreCase))
                return false;
            SectorTransfer.ValidateSparseSeal(manifest, geometry.LogicalSector);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return false; }
    }

    internal static void RecoverInterrupted(string? runRoot = null)
    {
        runRoot ??= RunRoot;
        if (!Directory.Exists(runRoot) || File.GetAttributes(runRoot).HasFlag(FileAttributes.ReparsePoint))
            return;
        foreach (var directory in Directory.EnumerateDirectories(runRoot))
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                continue;
            var file = Path.Combine(directory, "operation.json");
            ImagePreparation? run;
            try { run = File.Exists(file) ? JsonSerializer.Deserialize<ImagePreparation>(File.ReadAllText(file)) : null; }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { continue; }
            if (run is not { State: "Em execução" } ||
                !string.Equals(run.Directory, directory, StringComparison.OrdinalIgnoreCase))
                continue;
            run = run with { State = "Interrompida", Error = "A aplicação encerrou antes de concluir a operação. Reinicie pelo botão Preparar imagem." };
            try { Clean(run); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                run = run with { Error = $"{run.Error} {error.Message}" };
            }
            Save(run);
        }
    }

    internal static async Task<ImagePreparation> RunAsync(DeploymentSource source, DiskGeometry geometry, bool validateClone,
        IProgress<string> progress, CancellationToken token, Firmware firmware = Firmware.Legacy, string? stockSha256 = null)
    {
        var engine = Path.Combine(AppContext.BaseDirectory, "Engine");
        VerifyEngine(engine);
        await HostEnvironment.ValidateImageVolumeAsync(token).ConfigureAwait(false);
        return await RunCoreAsync(source, geometry, validateClone, progress, token, engine, firmware, stockSha256).ConfigureAwait(false);
    }

    private static async Task<ImagePreparation> RunCoreAsync(DeploymentSource source, DiskGeometry geometry, bool validateClone,
        IProgress<string> progress, CancellationToken token, string engine, Firmware firmware, string? stockSha256)
    {
        var spec = new DeploymentImageSpec(geometry, source.Edition.Index, source.Sha256, firmware, stockSha256);
        spec.Validate();
        var runner = Path.Combine(engine, "Runner", "MasterDeploy.StorageLab.exe");
        var qemu = Path.Combine(engine, "Qemu", "qemu-system-x86_64.exe");
        Directory.CreateDirectory(RunRoot);
        RequireLocalEntry(RunRoot);
        var root = Directory.CreateDirectory(Path.Combine(RunRoot, Guid.NewGuid().ToString("N"))).FullName;
        bool whpx = await HostEnvironment.SelectWhpxAsync(qemu, progress, token).ConfigureAwait(false);
        return await RunWorkflowAsync(source, spec, validateClone, runner, qemu, root, whpx,
            ExecuteAsync, progress, token, RunRoot, copies =>
            {
                if (copies == 0)
                    return;
                long free = new DriveInfo(Path.GetPathRoot(RunRoot)!).AvailableFreeSpace;
                ValidateFreeSpace(free, source.Bytes, copies);
            }, stockSha256 is null ? null : StockPath).ConfigureAwait(false);
    }

    internal static async Task<ImagePreparation> RunWorkflowAsync(DeploymentSource source, DeploymentImageSpec spec,
        bool validateClone, string runner, string qemu, string root, bool whpx,
        Func<string, string, string[], IProgress<string>, CancellationToken, Task<string>> execute,
        IProgress<string> progress, CancellationToken token, string? cacheRoot = null, Action<int>? checkSpace = null,
        string? stockPath = null, MasterImage? verifiedBasic = null)
    {
        var run = new ImagePreparation(root, "Em execução", null, null, null, null);
        Save(run);
        try
        {
            using var master = await FindPreferredMasterAsync(cacheRoot, root, spec, progress, token).ConfigureAwait(false);
            // Prefer a compact corporate master, including when a verified Windows basic seed already exists.
            const long compactUefiBytes = 48L << 30;
            var basicSpec = spec with { StockSha256 = null };
            using var discoveredStockBase = verifiedBasic is null && spec.StockSha256 is not null && master is null && cacheRoot is not null
                ? (spec.BootFirmware == Firmware.Uefi && spec.Geometry.Bytes > compactUefiBytes
                    ? await FindPreferredMasterAsync(cacheRoot, root, basicSpec with { Geometry = spec.Geometry with { Bytes = compactUefiBytes } }, progress, token).ConfigureAwait(false)
                    : null)
                  ?? await FindPreferredMasterAsync(cacheRoot, root, basicSpec, progress, token, exactLegacy: true).ConfigureAwait(false)
                : null;
            var stockBase = verifiedBasic ?? discoveredStockBase;
            bool adapt = master is not null && master.Bytes != spec.Geometry.Bytes;
            using var cachedDerivative = adapt && cacheRoot is not null
                ? await FindMasterAsync(cacheRoot, root, spec, progress, token, master).ConfigureAwait(false) : null;
            bool resize = adapt && cachedDerivative is null;
            bool resizeBasic = stockBase is not null && stockBase.Bytes != spec.Geometry.Bytes;
            bool buildCompact = spec.BootFirmware == Firmware.Uefi && master is null &&
                (stockBase is null || stockBase.Bytes <= compactUefiBytes) && cacheRoot is not null && spec.Geometry.Bytes > compactUefiBytes;
            checkSpace?.Invoke((master is null ? stockBase is null ? 1 : 2 : 0) + (resize || resizeBasic || buildCompact ? 2 : 0) + (validateClone ? 1 : 0));
            string prepared;
            if (master is not null)
            {
                prepared = master.Directory;
                run = run with { GoldenImage = prepared, Reused = true, MasterSha256 = master.Sha256 };
                if (cachedDerivative is not null)
                    prepared = cachedDerivative.Directory;
                else if (resize)
                {
                    Save(run);
                    progress.Report("Adaptando as partições em uma cópia virtual do mestre…");
                    prepared = await AdaptAsync(prepared, spec.StockSha256).ConfigureAwait(false);
                }
                run = run with { PreparedImage = prepared, Adapted = adapt };
                progress.Report("Imagem mestre verificada e reutilizada.");
            }
            else if (buildCompact)
            {
                string compactRoot = Directory.CreateDirectory(Path.Combine(cacheRoot!, Guid.NewGuid().ToString("N"))).FullName;
                var compactSpec = spec with { Geometry = spec.Geometry with { Bytes = compactUefiBytes } };
                var compact = await RunWorkflowAsync(source, compactSpec, false, runner, qemu, compactRoot, whpx,
                    execute, progress, token, cacheRoot, stockPath: stockPath, verifiedBasic: stockBase).ConfigureAwait(false);
                if (compact is not { State: "Preparação concluída", PreparedImage: { } compactFolder })
                {
                    token.ThrowIfCancellationRequested();
                    throw new IOException(compact.Error ?? "Não foi possível preparar a imagem mestre compacta.");
                }
                using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(compactFolder, "relatorio.json")));
                string? compactHash = report.RootElement.GetProperty("Disks").EnumerateArray()
                    .Single(disk => disk.GetProperty("File").GetString() == "target.qcow2").GetProperty("AfterSha256").GetString();
                run = run with { GoldenImage = compactFolder, MasterSha256 = compactHash };
                Save(run);
                prepared = await AdaptAsync(compactFolder, spec.StockSha256).ConfigureAwait(false);
                run = run with { PreparedImage = prepared, Adapted = true };
            }
            else
            {
                var command = spec.BootFirmware == Firmware.Uefi ? "uefi" : "legacy";
                if (whpx)
                    command += "-whpx";
                string[] arguments = [command, qemu, source.Path, root, Number(spec.ImageIndex), Number(spec.Geometry.Bytes), source.Sha256];
                if (spec.StockSha256 is { } stockHash)
                {
                    string? baseFolder = stockBase?.Directory;
                    string? baseHash = stockBase?.Sha256;
                    if (resizeBasic)
                    {
                        baseFolder = await AdaptAsync(stockBase!.Directory, null).ConfigureAwait(false);
                        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(baseFolder, "relatorio.json")));
                        baseHash = report.RootElement.GetProperty("Disks").EnumerateArray()
                            .Single(disk => disk.GetProperty("File").GetString() == "target.qcow2").GetProperty("AfterSha256").GetString();
                        string file = Path.Combine(baseFolder, "target.qcow2");
                        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
                        run = run with { BasicImage = baseFolder };
                        Save(run);
                    }
                    arguments = [.. arguments, stockPath ?? throw new IOException("O pacote Estoque é obrigatório."), stockHash,
                        baseFolder is null ? "" : Path.Combine(baseFolder, "target.qcow2"), baseHash ?? ""];
                }
                var output = await execute(runner, root, arguments, progress, token).ConfigureAwait(false);
                prepared = ReadResult(output, root);
                run = run with { PreparedImage = prepared, GoldenImage = prepared };
            }
            Save(run);
            if (master is null || resize)
            {
                string file = Path.Combine(prepared, "target.qcow2");
                File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
            }
            if (validateClone && spec.BootFirmware == Firmware.Uefi)
            {
                progress.Report("Iniciando a imagem preparada em UEFI, sem ISO…");
                await execute(runner, root, [whpx ? "boot-whpx" : "boot", qemu, prepared], progress, token).ConfigureAwait(false);
                run = run with { BootCaptures = Directory.GetDirectories(prepared, "boot-*").MaxBy(Directory.GetLastWriteTimeUtc) };
            }
            else if (validateClone)
            {
                progress.Report("Transferindo para outro disco virtual…");
                var output = await execute(runner, root,
                    [whpx ? "clone-whpx" : "clone", qemu, source.Path, root, prepared], progress, token).ConfigureAwait(false);
                var clone = ReadResult(output, root);
                run = run with { VirtualClone = clone };
                Save(run);
                progress.Report("Iniciando a VM somente pelo clone para conferir a configuração inicial…");
                await execute(runner, root,
                    [whpx ? "boot-whpx" : "boot", qemu, clone], progress, token).ConfigureAwait(false);
                var captures = Directory.GetDirectories(clone, "boot-*").Single();
                run = run with { BootCaptures = captures };
            }
            run = run with { State = "Preparação concluída" };
        }
        catch (OperationCanceledException)
        {
            run = run with { State = "Cancelada", Error = "Operação cancelada. A imagem incompleta será removida." };
        }
        catch (Exception error)
        {
            run = run with { State = "Falha", Error = error.Message };
        }
        finally
        {
            try { Clean(run); }
            catch (Exception error)
            {
                run = run with { State = "Falha na limpeza", Error = $"{run.Error} {error.Message}".Trim() };
            }
            Save(run);
        }
        return run;

        async Task<string> AdaptAsync(string folder, string? stockHash)
        {
            string command = spec.BootFirmware == Firmware.Uefi ? "adapt-uefi" : "adapt";
            if (whpx)
                command += "-whpx";
            string[] arguments = [command, qemu, source.Path, root, folder, Number(spec.Geometry.Bytes), source.Sha256, Number(spec.ImageIndex)];
            if (stockHash is not null)
                arguments = [.. arguments, stockHash];
            return ReadResult(await execute(runner, root, arguments, progress, token).ConfigureAwait(false), root);
        }
    }

    private static async Task<MasterImage?> FindPreferredMasterAsync(string? cacheRoot, string current, DeploymentImageSpec spec,
        IProgress<string> progress, CancellationToken token, bool exactLegacy = false)
    {
        if (cacheRoot is null)
            return null;
        if (spec.BootFirmware == Firmware.Uefi)
            return await FindMasterAsync(cacheRoot, current, spec, progress, token, exactCapacity: true).ConfigureAwait(false)
                ?? await FindMasterAsync(cacheRoot, current, spec, progress, token).ConfigureAwait(false);
        return await FindMasterAsync(cacheRoot, current, spec, progress, token, exactCapacity: exactLegacy).ConfigureAwait(false);
    }

    internal sealed record MasterImage(string Directory, string Sha256, long Bytes, FileStream Image, FileStream Report) : IDisposable
    {
        public void Dispose()
        {
            Image.Dispose();
            Report.Dispose();
        }
    }

    private static async Task<MasterImage?> FindMasterAsync(string cacheRoot, string current, DeploymentImageSpec spec,
        IProgress<string> progress, CancellationToken token, MasterImage? golden = null, bool exactCapacity = false)
    {
        spec.Validate();
        RequireLocalEntry(cacheRoot);
        Exception? verificationFailure = null;
        foreach (var session in Directory.EnumerateDirectories(cacheRoot).OrderByDescending(Directory.GetLastWriteTimeUtc))
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(session, current, StringComparison.OrdinalIgnoreCase))
                continue;
            FileStream? image = null, report = null;
            bool ownedPreparation = false;
            try
            {
                RequireLocalEntry(session);
                var operationFile = Path.Combine(session, "operation.json");
                RequireLocalEntry(operationFile);
                var operation = JsonSerializer.Deserialize<ImagePreparation>(await File.ReadAllTextAsync(operationFile, token).ConfigureAwait(false));
                if (operation is null)
                    continue;
                var recorded = golden is null ? (spec.StockSha256 is null ? operation.BasicImage : null) ?? operation.GoldenImage ?? operation.PreparedImage :
                    operation.Adapted && SameCacheImage(operation.GoldenImage, golden.Directory)
                        ? operation.PreparedImage : null;
                if (ResolveOwnedPreparation(session, operation.Directory, recorded) is not { } folder)
                    continue;
                ownedPreparation = true;
                RequireLocalEntry(folder);
                var reportFile = Path.Combine(folder, "relatorio.json");
                RequireLocalEntry(reportFile);
                report = File.OpenRead(reportFile);
                using var json = await JsonDocument.ParseAsync(report, cancellationToken: token).ConfigureAwait(false);
                var data = json.RootElement;
                if (data.GetProperty("Mode").GetString() != (spec.BootFirmware == Firmware.Uefi ? "uefi" : "legacy") ||
                    !data.GetProperty("Success").GetBoolean() || !data.GetProperty("LayoutVerified").GetBoolean() ||
                    data.GetProperty("ImageIndex").GetInt32() != spec.ImageIndex ||
                    !string.Equals(data.GetProperty("IsoSha256").GetString(), spec.IsoSha256, StringComparison.OrdinalIgnoreCase) ||
                    (data.TryGetProperty("StockSha256", out var stock) ? stock.GetString() : null) != spec.StockSha256)
                    continue;
                long bytes = data.GetProperty("VirtualBytes").GetInt64();
                if (golden is not null &&
                    (bytes != spec.Geometry.Bytes || !data.TryGetProperty("GoldenSource", out var lineage) ||
                     lineage.ValueKind != JsonValueKind.Object ||
                     !string.Equals(lineage.GetProperty("Sha256").GetString(), golden.Sha256, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if ((exactCapacity || spec.BootFirmware == Firmware.Legacy && spec.StockSha256 is not null) && bytes != spec.Geometry.Bytes ||
                    spec.BootFirmware == Firmware.Uefi && bytes > spec.Geometry.Bytes)
                    continue;
                (spec.Geometry with { Bytes = bytes }).Validate(spec.BootFirmware);
                var expected = data.GetProperty("Disks").EnumerateArray()
                    .Single(disk => disk.GetProperty("File").GetString() == "target.qcow2").GetProperty("AfterSha256").GetString();
                var file = Path.Combine(folder, "target.qcow2");
                RequireLocalEntry(file);
                image = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                DeploymentImageSpec.ValidateStandaloneImage(image, bytes);
                progress.Report(golden is null ? "Conferindo o SHA-256 da imagem mestre…" : "Conferindo o SHA-256 da imagem já adaptada…");
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(image, token).ConfigureAwait(false));
                if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A imagem mestre diverge do SHA-256 registrado.");
                File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
                var master = new MasterImage(folder, hash, bytes, image, report);
                image = report = null;
                return master;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
            {
                if (ownedPreparation)
                    verificationFailure ??= error;
            }
            finally
            {
                image?.Dispose();
                report?.Dispose();
            }
        }
        if (golden is null && verificationFailure is not null)
            throw new IOException($"A verificação da imagem anterior foi interrompida. {verificationFailure.Message}", verificationFailure);
        return null;
    }

    // A closed cache can be copied to another root without changing its sealed image or reports.
    internal static string? ResolveOwnedPreparation(string session, string originalSession, string? recorded)
    {
        if (recorded is null || !Path.IsPathFullyQualified(recorded) || !Path.IsPathFullyQualified(originalSession))
            return null;
        string original = Path.TrimEndingDirectorySeparator(Path.GetFullPath(originalSession));
        string folder = Path.GetFullPath(recorded);
        string name = Path.GetFileName(folder);
        if (!string.Equals(Path.GetDirectoryName(folder), original, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(original), Path.GetFileName(session), StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith("run-", StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.Combine(session, name);
    }

    private static bool SameCacheImage(string? recorded, string current)
    {
        if (recorded is null || !Path.IsPathFullyQualified(recorded))
            return false;
        var original = Path.GetFullPath(recorded);
        var parent = Path.GetDirectoryName(original);
        var currentParent = Path.GetDirectoryName(current);
        return parent is not null && currentParent is not null &&
            string.Equals(ResolveOwnedPreparation(currentParent, parent, original), current, StringComparison.OrdinalIgnoreCase);
    }

    private static void RequireLocalEntry(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("O armazenamento de imagens redirecionado foi recusado.");
    }

    internal static void ValidateFreeSpace(long free, long isoBytes, bool clone) =>
        ValidateFreeSpace(free, isoBytes, clone ? 2 : 1);

    private static void ValidateFreeSpace(long free, long isoBytes, int copies)
    {
        const long reserve = 4L << 30;
        var required = checked((DeploymentImageSpec.RequiredTemporaryBytes(isoBytes, false) - reserve) * copies + reserve);
        if (free < required)
            throw new IOException($"Espaço temporário insuficiente. Reserve {required / 1073741824d:N1} GiB no volume de trabalho.");
    }

    private static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static string ReadResult(string output, string root)
    {
        const string prefix = "MD|result|";
        var reported = output.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].Trim();
        if (reported is null || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(reported)), root, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(reported, "relatorio.json")) || !File.Exists(Path.Combine(reported, "target.qcow2")))
            throw new InvalidDataException("O laboratório não entregou uma imagem verificada nesta sessão.");
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(reported, "relatorio.json")));
        if (!report.RootElement.TryGetProperty("Success", out var success) || success.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("O relatório do motor não aprovou a imagem produzida.");
        return reported;
    }

    private static async Task<string> ExecuteAsync(string executable, string root, string[] arguments, IProgress<string> progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var job = new ImageWorkerJob();
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o motor virtual.");
        try { job.Attach(process); }
        catch
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
        var output = ReadOutputAsync(process.StandardOutput, progress);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            File.WriteAllText(Path.Combine(root, "cancel"), "");
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            await Task.WhenAll(output, errors).ConfigureAwait(false);
            throw;
        }
        var recorded = await output.ConfigureAwait(false);
        var diagnostic = (await errors.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
            throw new IOException($"O ambiente virtual encerrou com código {process.ExitCode}. {diagnostic}");
        return recorded;
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, IProgress<string> progress)
    {
        var output = new System.Text.StringBuilder();
        var transfer = new Stopwatch();
        long expectedBytes = 0;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            output.AppendLine(line);
            if (line.StartsWith("MD|stage|", StringComparison.Ordinal))
                progress.Report(line[9..]);
            else if (line.StartsWith("MD|planned-bytes|", StringComparison.Ordinal))
                long.TryParse(line["MD|planned-bytes|".Length..], CultureInfo.InvariantCulture, out expectedBytes);
            else if (line.StartsWith("MD|guest|", StringComparison.Ordinal))
            {
                var guest = line[9..];
                if (guest == "DEPLOY:partitions-start")
                    progress.Report("Criando e formatando partições no disco virtual…");
                else if (guest == "DEPLOY:adapt-layout-start")
                    progress.Report("Redimensionando o NTFS e recriando a recuperação na cópia virtual…");
                else if (guest == "DEPLOY:apply-start")
                    progress.Report("Aplicando Windows pelo DISM…");
                else if (guest.StartsWith("DEPLOY:apply-percent ", StringComparison.Ordinal))
                    progress.Report($"Aplicando Windows pelo DISM · {guest["DEPLOY:apply-percent ".Length..]}%");
                else if (guest.StartsWith("DEPLOY:bcdboot", StringComparison.Ordinal) || guest.StartsWith("DEPLOY:bootsect", StringComparison.Ordinal))
                    progress.Report("Configurando a inicialização do Windows…");
                else if (guest.StartsWith("DEPLOY:recovery", StringComparison.Ordinal))
                    progress.Report("Verificando configuração da recuperação…");
                else if (guest.StartsWith("CLONE:progress bytes=", StringComparison.Ordinal) &&
                    long.TryParse(guest["CLONE:progress bytes=".Length..], CultureInfo.InvariantCulture, out long bytes))
                {
                    double seconds = transfer.Elapsed.TotalSeconds;
                    var speed = seconds > 0 ? bytes / seconds : 0;
                    var remaining = speed > 0 && expectedBytes > bytes
                        ? $" · cerca de {(expectedBytes - bytes) / speed / 60:N0} min restantes" : "";
                    progress.Report($"Transferência virtual · {bytes / 1073741824d:N1} GiB · {speed / 1048576:N1} MiB/s{remaining}");
                }
                else if (guest == "CLONE:started")
                    transfer.Restart();
                else if (guest.StartsWith("CLONE:copied ", StringComparison.Ordinal))
                    progress.Report("Transferência virtual concluída. Conferindo a imagem gravada…");
            }
        }
        return output.ToString();
    }

    private static void VerifyEngine(string engine)
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "build-manifest.json");
        if (!File.Exists(manifestPath))
            throw new IOException("A publicação instalada precisa incluir o motor de preparação e o manifesto.");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.RootElement.GetProperty("Components").EnumerateArray())
        {
            string? relative = item.GetProperty("Path").GetString();
            if (relative?.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase) != true)
                continue;
            string child = relative[7..];
            if (child.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') ||
                part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_' or '+' or ','))) || !paths.Add(child))
                throw new InvalidDataException("O manifesto do motor virtual contém caminhos inválidos.");
            var path = Path.Combine(engine, child);
            using var file = File.OpenRead(path);
            if (file.Length != item.GetProperty("Bytes").GetInt64() ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(file)), item.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"O componente virtual {child} diverge da publicação.");
        }
        if (!paths.Contains("Runner/MasterDeploy.StorageLab.exe") || !paths.Contains("Qemu/qemu-system-x86_64.exe") ||
            !paths.Contains("Qemu/qemu-img.exe") || !paths.SetEquals(Directory.EnumerateFiles(engine, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(engine, file).Replace('\\', '/'))))
            throw new InvalidDataException("A instalação do motor virtual está incompleta ou contém arquivos extras.");
    }

    private static void Clean(ImagePreparation run)
    {
        foreach (var directory in Directory.EnumerateDirectories(run.Directory, "run-*", SearchOption.TopDirectoryOnly))
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A pasta de uma execução foi redirecionada.");
            foreach (var name in new[] { "lab-control.iso", "trace.raw", "expected-prefix.raw", "expected-partial.qcow2", "flattened.qcow2" })
                File.Delete(Path.Combine(directory, name));
            if (!string.Equals(directory, run.PreparedImage, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(directory, run.VirtualClone, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(directory, run.BasicImage, StringComparison.OrdinalIgnoreCase))
                File.Delete(Path.Combine(directory, "target.qcow2"));
        }
        File.Delete(Path.Combine(run.Directory, "cancel"));
    }

    private static void Save(ImagePreparation run)
    {
        var path = Path.Combine(run.Directory, "operation.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(run, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, overwrite: true);
    }

}
