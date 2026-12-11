using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.StorageLab;

internal static partial class LabGuest
{
    internal const int ImageBlockBytes = 1024 * 1024;

    internal static int RunImageCopy()
    {
        StartGuest();
        var root = Environment.GetEnvironmentVariable("MDLAB_SOURCE") + @"\";
        if (!Path.IsPathFullyQualified(root) || !File.Exists(Path.Combine(root, "MDLAB.TAG")))
            throw new IOException("Mídia de imagens descartáveis do laboratório indisponível.");

        var system = Find(ProtectedSerial, TimeSpan.FromSeconds(30));
        var target = Find(TargetSerial, TimeSpan.FromSeconds(30));
        CheckBlocked("system", () =>
        {
            using var writer = OpenForWrite(system, system.Number);
        });

        using var original = OpenForWrite(target, target.Number);
        using var first = File.OpenRead(Path.Combine(root, "FIRST.RAW"));
        CopyImage(original, target, first);
        first.Position = 0;
        VerifyImage(original, target, SHA256.HashData(first));
        WriteLog("LAB:image-verified");

        using var second = File.OpenRead(Path.Combine(root, "SECOND.RAW"));
        DiskIdentity? spare = null;
        CheckBlocked("image-interrupted", () => CopyImage(original, target, second, () =>
        {
            FlushImage(original);
            WriteLog("LAB:swap-requested");
            spare = Find(SpareSerial, TimeSpan.FromSeconds(50));
        }));
        if (spare is null)
            throw new InvalidOperationException("A segunda gravação encerrou antes da troca controlada.");
        CheckBlocked("replacement", () =>
        {
            using var writer = OpenForWrite(target, spare.Number);
        });
        WriteLog($"LAB:replacement-seen disk={spare.Number}");
        WriteLog("LAB:pass");
        return 0;
    }

    private static void CopyImage(SafeFileHandle device, DiskIdentity identity, Stream source, Action? firstBlockWritten = null)
    {
        if (source.Length != identity.Bytes || source.Length % ImageBlockBytes != 0)
            throw new IOException("O tamanho da imagem não corresponde ao disco descartável.");

        byte[] buffer = new byte[ImageBlockBytes];
        for (long offset = 0; offset < source.Length; offset += buffer.Length)
        {
            source.ReadExactly(buffer);
            PositionImage(device, identity, offset);
            WriteImageBlock(device, buffer, buffer.Length);
            if (offset == 0)
                firstBlockWritten?.Invoke();
        }
        FlushImage(device);
    }

    private static void VerifyImage(SafeFileHandle device, DiskIdentity identity, byte[] expected)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[ImageBlockBytes];
        for (long offset = 0; offset < identity.Bytes; offset += buffer.Length)
        {
            PositionImage(device, identity, offset);
            if (!ReadFile(device, buffer, buffer.Length, out int read, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao reler o bloco.");
            if (read != buffer.Length)
                throw new IOException("A releitura retornou um bloco incompleto.");
            hash.AppendData(buffer);
        }
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(expected))
            throw new IOException("O SHA-256 da imagem gravada diverge da origem.");
    }

    private static void WriteImageBlock(SafeFileHandle device, byte[] buffer, int count)
    {
        if (!WriteFile(device, buffer, count, out int written, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao gravar o bloco.");
        if (written != count)
            throw new IOException("A gravação retornou um bloco incompleto.");
    }

    private static void PositionImage(SafeFileHandle device, DiskIdentity identity, long offset, long bytes = DiskBytes)
    {
        RequireTarget(identity, bytes);
        RequireIdentity(device, identity, identity.Number);
        if (!SetFilePointerEx(device, offset, out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao posicionar o bloco.");
    }

    private static void FlushImage(SafeFileHandle device)
    {
        if (!FlushFileBuffers(device))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao confirmar a gravação da imagem.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle device, [Out] byte[] buffer, int count, out int read, nint overlapped);
}
