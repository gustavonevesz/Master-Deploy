using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Principal;
using MasterDeploy.Application;
using MasterDeploy.Infrastructure;
using MasterDeploy.Windows;

namespace MasterDeploy.Executor;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is not [var operation, var parent] || !Guid.TryParseExact(operation, "N", out var id) ||
            id == Guid.Empty || !int.TryParse(parent, NumberStyles.None, CultureInfo.InvariantCulture, out int parentId))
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

            var session = new PhysicalSession(id);
            PhysicalCheckResult result;
            try
            {
                var plan = await PhysicalProtocol.ReadAsync<PhysicalPlan>(pipe, timeout.Token);
                session.Consume(plan, DateTimeOffset.UtcNow);
                var media = await DeploymentMedia.InspectAsync(plan.Source.Path, timeout.Token);
                if (media != plan.Source)
                    throw new InvalidDataException("A mídia ou a edição mudou após a confirmação.");
                var preflight = await PhysicalPreflightReader.ReadAsync(plan.Target, media.Path, timeout.Token, checkRecovery: true);
                result = preflight.IdentificationIssues.Count == 0
                    ? new(preflight, "GravacaoBloqueada", PhysicalPreflight.WriteBlock)
                    : new(preflight, "IdentificacaoInconclusiva", string.Join(" ", preflight.IdentificationIssues));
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
}
