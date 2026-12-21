using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using System.Security.Principal;
using MasterDeploy.Application;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;

namespace MasterDeploy.Executor;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
#if BENCH_QUALIFICATION
        if (args is ["bench-prepare", var serialHash, var suffix, var firmware, var capacity] &&
            long.TryParse(capacity, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes))
            return await BenchPreparation.RunAsync(serialHash, suffix, firmware, bytes);
        if (args is ["bench-trial", var trialHash, var trialSuffix, var trialFirmware, var trialCapacity,
                var startLba, var expectedMbr] &&
            long.TryParse(trialCapacity, NumberStyles.None, CultureInfo.InvariantCulture, out long trialBytes) &&
            long.TryParse(startLba, NumberStyles.None, CultureInfo.InvariantCulture, out long lba))
            return await BenchPreparation.RunAsync(trialHash, trialSuffix, trialFirmware, trialBytes, lba, expectedMbr);
#endif
        if (args.Length is < 2 or > 3 || !Guid.TryParseExact(args[0], "N", out var id) || id == Guid.Empty ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) ||
            (args.Length == 3 && args[2] is not ("transferir" or "verificar")))
            return 1;
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                return 2;
            PhysicalProtocol.RequireInstalledDirectory(Environment.ProcessPath!);
            using var desktop = Process.GetProcessById(parentId);

            var peerPath = desktop.MainModule?.FileName;
            var expected = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "MasterDeploy.Desktop.exe"));
            if (!string.Equals(peerPath, expected, StringComparison.OrdinalIgnoreCase))
                return 2;
            PhysicalProtocol.RequireInstalledDirectory(expected);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var pipe = new NamedPipeClientStream(".", PhysicalProtocol.PipeName(id), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(timeout.Token);
            if (PhysicalProtocol.PeerProcessId(pipe, server: true) != parentId || desktop.HasExited)
                return 2;

            if (args.Length == 3)
            {
                await RunArtifactAsync(pipe, id, args[2] == "verificar", timeout.Token);
                return 0;
            }
            var session = new PhysicalSession(id);
            PhysicalCheckResult result;
            try
            {
                var plan = await PhysicalProtocol.ReadAsync<PhysicalPlan>(pipe, timeout.Token);
                session.Consume(plan, DateTimeOffset.UtcNow);
                var media = await DeploymentMedia.InspectAsync(plan.Source.Path, timeout.Token, firmware: plan.BootFirmware);
                if (media != plan.Source)
                    throw new InvalidDataException("A mídia ou a edição mudou após a confirmação.");
                var preflight = await PhysicalPreflightReader.ReadAsync(plan.Target, media.Path, timeout.Token, checkRecovery: true);
                if (preflight.IdentificationIssues.Count != 0)
                    result = new(preflight, "IdentificacaoInconclusiva", string.Join(" ", preflight.IdentificationIssues));
                else
                {
                    try
                    {
                        var geometry = StorageVolumes.ObserveGeometry(plan.Target);
                        geometry.Validate(plan.BootFirmware);
                        using var device = PhysicalSectorWriter.Bind(plan, geometry);
                        result = new(preflight, "IdentidadeNativaConfirmada",
                            $"{device.Identity.Source} ({device.NativeIdentityMethod}) · série final {device.Identity.SerialSuffix}. A gravação exige uma nova sessão e autorização explícita.");
                    }
                    catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidDataException)
                    {
                        result = new(preflight, "GravacaoIndisponivel", error.Message);
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                result = new(null, "FalhaAntesDaGravacao", error.Message);
            }
            await PhysicalProtocol.WriteAsync(pipe, result, timeout.Token);
            return 0;
        }
        catch (Exception)
        {
            return 3;
        }
    }

    private static async Task RunArtifactAsync(NamedPipeClientStream pipe, Guid id, bool verify, CancellationToken handshake)
    {
        using var lifetime = new CancellationTokenSource();
        Task? peer = null;
        try
        {
            var request = await PhysicalProtocol.ReadAsync<PhysicalArtifactRequest>(pipe, handshake);
            var plan = request.Plan;
            new PhysicalSession(id).Consume(plan, DateTimeOffset.UtcNow);
            if (verify != (request.Receipt is not null) || (verify && request.SparseManifestPath is not null))
                throw new InvalidDataException("Pedido de implantação incompatível com a operação.");
            if (!Path.IsPathFullyQualified(request.RawPath) || request.RawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(request.RawPath), ".raw", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selecione um RAW local já preparado.");

            var media = await DeploymentMedia.InspectAsync(plan.Source.Path, handshake, firmware: plan.BootFirmware);
            if (media != plan.Source)
                throw new InvalidDataException("A ISO ou a edição mudou desde a seleção.");
            var preflight = await PhysicalPreflightReader.ReadAsync(plan.Target, media.Path, handshake, checkRecovery: true);
            if (preflight.IdentificationIssues.Count != 0)
                throw new IOException(string.Join(" ", preflight.IdentificationIssues));
            var geometry = StorageVolumes.ObserveGeometry(plan.Target);
            var seal = ReadSeal(request.RawPath);
            seal.Validate(media, geometry, seal.ImageSha256, plan.BootFirmware, plan.StockSha256);

            using var operation = PhysicalSectorWriter.OpenOperationLock();
            if (request.Receipt is { } receipt)
            {
                if (receipt.Geometry != geometry || receipt.Seal != seal)
                    throw new IOException("O SSD ou o RAW mudou desde a gravação.");
                await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("VerificacaoIniciada", "Conferindo os setores do SSD reconectado."), handshake);
                peer = CancelWhenPeerLeavesAsync(pipe, lifetime);
                var digest = await PhysicalSectorWriter.VerifyAfterReconnectAsync(receipt.Identity, plan.Target, geometry,
                    media.Path, seal.Sha256, lifetime.Token, plan.BootFirmware);
                await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("Verificado", $"SHA-256 integral confirmado: {digest}."), lifetime.Token);
                return;
            }

            using var manifest = request.SparseManifestPath is { } manifestPath
                ? PhysicalSparseManifest.Open(manifestPath, seal, geometry)
                : null;
            using var device = PhysicalSectorWriter.Bind(plan, geometry);
            plan = plan with { RequestedAt = DateTimeOffset.UtcNow };
            var challenge = new PhysicalWriteChallenge(id, Guid.NewGuid(), plan.RequestedAt.AddMinutes(3),
                device.Identity, geometry, seal, manifest?.Sha256);
            await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("AguardandoAutorizacao",
                "Confira o SSD e o SHA-256 do RAW antes de autorizar.", challenge), handshake);
            using var consent = CancellationTokenSource.CreateLinkedTokenSource(handshake, lifetime.Token, device.Disconnected);
            consent.CancelAfter(TimeSpan.FromMinutes(3));
            Guid approval;
            try { approval = await PhysicalProtocol.ReadAsync<Guid>(pipe, consent.Token); }
            catch (OperationCanceledException) when (device.Disconnected.IsCancellationRequested)
            {
                throw new IOException("O SSD foi desconectado antes da autorização. Inicie uma nova sessão.");
            }
            if (approval == Guid.Empty)
            {
                await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("NaoAutorizado", "Gravação recusada."), lifetime.Token);
                return;
            }

            peer = CancelWhenPeerLeavesAsync(pipe, lifetime);
            await PhysicalSectorWriter.TransferAsync(plan, geometry, request.RawPath, seal, device,
                challenge, approval, lifetime.Token, manifest, message =>
                    PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("Progresso", message), lifetime.Token)
                        .GetAwaiter().GetResult());
            await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("Gravado",
                "Gravação, flush e releitura pelo mesmo handle concluídos.", challenge), lifetime.Token);
        }
        catch (Exception error) when (!lifetime.IsCancellationRequested)
        {
            await PhysicalProtocol.WriteAsync(pipe, new PhysicalOperationFrame("Interrompido", error.Message), lifetime.Token);
        }
        finally
        {
            await lifetime.CancelAsync();
            if (peer is not null)
                await peer;
        }
    }

    private static SectorImageSeal ReadSeal(string rawPath)
    {
        using var seal = File.OpenRead(Path.ChangeExtension(rawPath, ".json"));
        if (seal.Length is <= 0 or > 16384)
            throw new InvalidDataException("O selo do RAW é inválido.");
        return JsonSerializer.Deserialize<SectorImageSeal>(seal, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("O selo do RAW está vazio.");
    }

    private static async Task CancelWhenPeerLeavesAsync(Stream pipe, CancellationTokenSource lifetime)
    {
        try
        {
            await pipe.ReadExactlyAsync(new byte[1], lifetime.Token);
            await lifetime.CancelAsync();
        }
        catch (IOException) { await lifetime.CancelAsync(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
}
