using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using MasterDeploy.Application;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

public sealed record PhysicalCheckResult(PhysicalPreflight? Preflight, string Status, string? Issue);

public sealed record PhysicalArtifactRequest(PhysicalPlan Plan, string RawPath, PhysicalWriteChallenge? Receipt = null,
    string? SparseManifestPath = null);

public sealed record PhysicalWriteChallenge(Guid Operation, Guid Nonce, DateTimeOffset Expires,
    PhysicalMediaIdentity Identity, DiskGeometry Geometry, SectorImageSeal Seal, string? SparseManifestSha256 = null)
{
    internal bool Matches(PhysicalPlan plan, DiskGeometry geometry, SectorImageSeal seal,
        PhysicalMediaIdentity observed, Guid approval, DateTimeOffset now, string? sparseManifestSha256 = null) =>
        Operation == plan.Id && Nonce != Guid.Empty && approval == Nonce && now < Expires &&
        Geometry == geometry && Seal == seal && Identity == observed && SparseManifestSha256 == sparseManifestSha256;
}

public sealed record PhysicalOperationFrame(string Status, string Message, PhysicalWriteChallenge? Challenge = null);

public static class PhysicalProtocol
{
    private const int MaximumMessageBytes = 256 * 1024;
    private const int UacCancelled = 1223;
    public const string HelperName = "MasterDeploy.Executor.exe";
    public const string HelperDirectory = "Executor";

    public static string PipeName(Guid session) => $"MasterDeploy.Physical.{session:N}";

    public static string TrustedHelperPath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, HelperDirectory, HelperName);
        RequireInstalledDirectory(path);
        return path;
    }

    // The local publish directory is a distribution source, not a directory from which to elevate code.
    public static void RequireInstalledDirectory(string executable)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Master Deploy");
        var binaryDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        var auxiliary = string.Equals(Path.GetFileName(executable), HelperName, StringComparison.OrdinalIgnoreCase);
        var directory = auxiliary ? Path.GetDirectoryName(binaryDirectory)! : binaryDirectory;
        if (auxiliary && !string.Equals(Path.GetFileName(binaryDirectory), HelperDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O auxiliar está fora do diretório reservado da instalação.");
        if (!string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(Path.GetFileName(directory), out _) || !File.Exists(executable))
            throw new InvalidOperationException("O auxiliar administrativo exige a instalação em Arquivos de Programas.");

        foreach (var item in new[] { root, directory, executable })
            if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("O caminho do auxiliar administrativo contém um redirecionamento.");

        // Require the protected default ACL, including inheritance for each release directory and executable.
        foreach (var item in new[] { new DirectoryInfo(root), new DirectoryInfo(directory) })
            RequireProtectedAcl(item.GetAccessControl());
        if (!auxiliary)
        {
            RequireProtectedAcl(new FileInfo(executable).GetAccessControl());
            return;
        }
        // The publication keeps the complete self-contained runtime in this protected directory.
        var helper = new DirectoryInfo(binaryDirectory);
        RequireSafeEntry(helper, helper.GetAccessControl());
        foreach (var entry in helper.EnumerateFileSystemInfos())
        {
            if (entry is not FileInfo file)
                throw new InvalidOperationException("A publicação do auxiliar contém um subdiretório inesperado.");
            RequireSafeEntry(file, file.GetAccessControl());
        }
        var manifest = new FileInfo(Path.Combine(directory, "build-manifest.json"));
        RequireSafeEntry(manifest, manifest.GetAccessControl());
        VerifyHelperComponents(directory, manifest.FullName);
    }

    internal static void VerifyHelperComponents(string release, string manifestPath)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var data = manifest.RootElement;
        var version = data.GetProperty("Version").GetString();
        var commit = data.GetProperty("SourceCommit").GetString();
        if (version != Path.GetFileName(release) || commit is not { Length: 40 } ||
            !commit.All(Uri.IsHexDigit) || data.GetProperty("Runtime").GetString() != "win-x64")
            throw new InvalidDataException("O manifesto não corresponde à instalação.");
        var helper = Path.Combine(release, HelperDirectory);
        string prefix = HelperDirectory + "/";
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in data.GetProperty("Components").EnumerateArray())
        {
            var path = entry.GetProperty("Path").GetString();
            if (path?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) != true)
                continue;
            var name = path[prefix.Length..];
            if (name.Length == 0 || name.EndsWith('.') ||
                name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')) ||
                !expected.Add(name))
                throw new InvalidDataException("O manifesto contém um nome inválido de componente privilegiado.");
            using var file = File.OpenRead(Path.Combine(helper, name));
            var hash = Convert.ToHexString(SHA256.HashData(file));
            if (file.Length != entry.GetProperty("Bytes").GetInt64() ||
                !string.Equals(hash, entry.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"O componente privilegiado {name} diverge do manifesto.");
        }
        if (!expected.Contains(HelperName) || !expected.SetEquals(Directory.EnumerateFiles(helper).Select(Path.GetFileName)!))
            throw new InvalidDataException("A lista de componentes privilegiados diverge da publicação.");
        var program = FileVersionInfo.GetVersionInfo(Path.Combine(helper, HelperName));
        if (program.ProductVersion != $"{version}+{commit}")
            throw new InvalidDataException("A versão do executável auxiliar diverge do manifesto.");
    }

    internal static void RequireOperationalDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        RequireSafeEntry(directory, directory.GetAccessControl());
    }

    internal static void RequireOperationalFile(string path)
    {
        var file = new FileInfo(path);
        RequireSafeEntry(file, file.GetAccessControl());
    }

    private static void RequireSafeEntry(FileSystemInfo entry, System.Security.AccessControl.FileSystemSecurity security)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("A publicação do auxiliar contém um redirecionamento.");
        RequireProtectedAcl(security);
    }

    private static void RequireProtectedAcl(System.Security.AccessControl.FileSystemSecurity acl)
    {
        var owner = (SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))!;
        if (!IsTrusted(owner))
            throw new InvalidOperationException("O proprietário da instalação não é administrativo.");
        const int writeAccess = 0x500d0156; // Generic write/all, ACL/owner, delete, write/delete children, attributes.
        foreach (System.Security.AccessControl.FileSystemAccessRule rule in
                 acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == System.Security.AccessControl.AccessControlType.Allow &&
                ((int)rule.FileSystemRights & writeAccess) != 0 && !IsTrusted((SecurityIdentifier)rule.IdentityReference))
                throw new InvalidOperationException("A instalação permite alterações por usuários sem elevação.");
    }

    private static bool IsTrusted(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    internal static NamedPipeServerStream OpenPipe(Guid id)
    {
        using var user = WindowsIdentity.GetCurrent();
        var acl = new PipeSecurity();
        acl.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.ReadWrite,
            System.Security.AccessControl.AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName(id), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, acl);
    }

    public static async Task<PhysicalCheckResult> RequestAsync(PhysicalPlan plan, CancellationToken token)
    {
        var helper = await Task.Run(TrustedHelperPath, token).ConfigureAwait(false);
        using var pipe = OpenPipe(plan.Id);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var start = new ProcessStartInfo(helper)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(helper)!
        };
        start.ArgumentList.Add(plan.Id.ToString("N"));
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        using var process = await Task.Run(() => StartElevated(start), token).ConfigureAwait(false);
        if (process is null)
            return new(null, "UacRecusado", "A elevação administrativa foi recusada.");
        await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
        if (PeerProcessId(pipe, server: false) != process.Id)
            throw new InvalidDataException("O processo conectado não é o auxiliar iniciado pelo aplicativo.");
        await WriteAsync(pipe, plan, timeout.Token).ConfigureAwait(false);
        return await ReadAsync<PhysicalCheckResult>(pipe, timeout.Token).ConfigureAwait(false);
    }

    public static async Task<PhysicalOperationFrame> RequestArtifactAsync(PhysicalArtifactRequest request,
        Func<PhysicalWriteChallenge, Task<bool>>? confirm, CancellationToken token,
        IProgress<PhysicalOperationFrame>? progress = null)
    {
        var helper = await Task.Run(TrustedHelperPath, token).ConfigureAwait(false);
        using var pipe = OpenPipe(request.Plan.Id);
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromMinutes(10));
        var start = new ProcessStartInfo(helper)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(helper)!
        };
        start.ArgumentList.Add(request.Plan.Id.ToString("N"));
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(request.Receipt is null ? "transferir" : "verificar");
        using var process = await Task.Run(() => StartElevated(start), token).ConfigureAwait(false);
        if (process is null)
            return new("UacRecusado", "A elevação administrativa foi recusada.");
        await pipe.WaitForConnectionAsync(handshake.Token).ConfigureAwait(false);
        if (PeerProcessId(pipe, server: false) != process.Id)
            throw new InvalidDataException("O processo conectado não é o auxiliar iniciado pelo aplicativo.");
        await WriteAsync(pipe, request, handshake.Token).ConfigureAwait(false);
        var frame = await ReadAsync<PhysicalOperationFrame>(pipe, handshake.Token).ConfigureAwait(false);
        if (frame.Status == "VerificacaoIniciada")
        {
            progress?.Report(frame);
            return await ReceiveResultAsync().ConfigureAwait(false);
        }
        if (frame.Status != "AguardandoAutorizacao" || frame.Challenge is not { } challenge)
            return frame;

        bool accepted = confirm is not null && await confirm(challenge).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await WriteAsync(pipe, accepted ? challenge.Nonce : Guid.Empty, handshake.Token).ConfigureAwait(false);
        return await ReceiveResultAsync().ConfigureAwait(false);

        async Task<PhysicalOperationFrame> ReceiveResultAsync()
        {
            while (true)
            {
                var update = await ReadAsync<PhysicalOperationFrame>(pipe, token).ConfigureAwait(false);
                if (update.Status == "Progresso")
                {
                    progress?.Report(update);
                    continue;
                }
                if (update.Status is "Gravado" or "Verificado")
                    await process.WaitForExitAsync(token).ConfigureAwait(false);
                return update;
            }
        }
    }

    private static Process? StartElevated(ProcessStartInfo start)
    {
        try { return Process.Start(start) ?? throw new IOException("Não foi possível iniciar o auxiliar."); }
        catch (Win32Exception error) when (error.NativeErrorCode == UacCancelled) { return null; }
    }

    public static int PeerProcessId(PipeStream pipe, bool server)
    {
        bool ok = server ? GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)
            : GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid);
        if (!ok)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return checked((int)pid);
    }

    public static async Task WriteAsync<T>(PipeStream pipe, T message, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message);
        if (payload.Length > MaximumMessageBytes)
            throw new InvalidDataException("O relatório excede o tamanho aceito pelo canal de implantação.");
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, payload.Length);
        await pipe.WriteAsync(prefix, token).ConfigureAwait(false);
        await pipe.WriteAsync(payload, token).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(PipeStream pipe, CancellationToken token)
    {
        var prefix = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is <= 0 or > MaximumMessageBytes)
            throw new InvalidDataException("Mensagem de implantação inválida.");
        var data = new byte[length];
        await pipe.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("Mensagem de implantação ausente.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
