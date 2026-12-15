using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using static MasterDeploy.StorageLab.LabSparseFiles;

namespace MasterDeploy.StorageLab;

internal sealed record SealedCloneBlock(long Offset, int Bytes, string Sha256);
internal sealed record SparseCloneSeal(int Version, long Bytes, string RawSha256, SealedCloneBlock[] Blocks);
internal static class LabSparseClone
{
    private const int BlockSize = 4 << 20;
    private const int MaxManifest = 32 << 20;

    internal static void Seal(string raw, string expectedHash, string output)
    {
        using var source = OpenRaw(raw);
        var timer = Stopwatch.StartNew();
        var seal = Generate(source, expectedHash);
        using (var file = new FileStream(Local(output), FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, seal);
            file.Flush(true);
        }
        using var manifest = File.OpenRead(Local(output));
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ManifestSha256 = Convert.ToHexString(SHA256.HashData(manifest)), seal.Bytes, seal.RawSha256,
            DataBytes = seal.Blocks.Sum(x => (long)x.Bytes), Seconds = timer.Elapsed.TotalSeconds
        }));
    }

    internal static void Clone(string raw, string manifest, string manifestHash, string artifacts)
    {
        var seal = ReadSeal(manifest, manifestHash);
        using var source = OpenRaw(raw);
        var directory = CreateRun(artifacts);
        var staging = Path.Combine(directory, "pending.raw");
        var result = Path.Combine(directory, "target.raw");
        var timer = Stopwatch.StartNew();
        try
        {
            object readback;
            double copySeconds;
            using (var destination = File.OpenHandle(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                MarkSparse(destination);
                RandomAccess.SetLength(destination, seal.Bytes);
                Transfer(source, destination, seal, CancellationToken.None);
                copySeconds = timer.Elapsed.TotalSeconds;
                readback = Verify(destination, seal);
            }
            File.Move(staging, result);
            File.WriteAllText(Path.Combine(directory, "smart-clone.json"), JsonSerializer.Serialize(new
            {
                Seal = seal.RawSha256, seal.Bytes, DataBytes = seal.Blocks.Sum(x => (long)x.Bytes),
                ManifestSha256 = manifestHash, CopyAndFlushSeconds = copySeconds,
                VerifySeconds = timer.Elapsed.TotalSeconds - copySeconds, Proof = readback, Result = result
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(directory);
        }
        finally { File.Delete(staging); }
    }

    internal static void VerifyBootClone(SafeFileHandle image, string manifest, string manifestHash)
    {
        var seal = ReadSeal(manifest, manifestHash);
        _ = MasterDeploy.Application.PhysicalPlan.PreviewLayout(seal.Bytes);
        if (RandomAccess.GetLength(image) != seal.Bytes)
            throw new InvalidDataException("A capacidade da cópia virtual diverge.");
        Verify(image, seal);
    }

    private static SparseCloneSeal Generate(SafeFileHandle source, string expectedHash)
    {
        long bytes = RandomAccess.GetLength(source);
        if (bytes <= 0 || bytes % 512 != 0 || !IsHash(expectedHash))
            throw new InvalidDataException("Capacidade ou hash da origem inválido.");
        var ranges = ReadAllocated(source, bytes);
        _ = Complement(ranges, bytes);
        using var logical = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BlockSize];
        var zero = new byte[BlockSize];
        var blocks = new List<SealedCloneBlock>();
        long last = 0;
        foreach (var range in ranges)
        {
            AppendZeros(logical, zero, range.Start - last);
            for (long offset = range.Start; offset < range.Start + range.Length;)
            {
                int count = (int)Math.Min(BlockSize, range.Start + range.Length - offset);
                var block = buffer.AsSpan(0, count);
                ReadExact(source, block, offset);
                logical.AppendData(block);
                blocks.Add(new(offset, count, Convert.ToHexString(SHA256.HashData(block))));
                offset += count;
            }
            last = range.Start + range.Length;
        }
        AppendZeros(logical, zero, bytes - last);
        var digest = Convert.ToHexString(logical.GetHashAndReset());
        if (!digest.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O mapa e os blocos não reproduzem o SHA-256 selado do RAW.");
        return new(1, bytes, digest, blocks.ToArray());
    }

    private static SparseCloneSeal ReadSeal(string path, string expectedHash)
    {
        using var file = File.OpenRead(Local(path));
        if (!IsHash(expectedHash) || file.Length <= 0 || file.Length > MaxManifest ||
            !Convert.ToHexString(SHA256.HashData(file)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O SHA-256 do manifesto diverge do valor aprovado.");
        file.Position = 0;
        var seal = JsonSerializer.Deserialize<SparseCloneSeal>(file) ?? throw new InvalidDataException("Manifesto vazio.");
        if (seal.Version != 1 || seal.Bytes <= 0 || seal.Bytes % 512 != 0 ||
            !IsHash(seal.RawSha256) || seal.Blocks is null ||
            seal.Blocks.Any(x => x is null || x.Bytes > BlockSize || !IsHash(x.Sha256)))
            throw new InvalidDataException("Formato do manifesto inválido.");
        _ = Holes(seal);
        return seal;
    }

    private static ImageRange[] Holes(SparseCloneSeal seal) =>
        Complement(seal.Blocks.Select(x => new ImageRange(x.Offset, x.Bytes)).ToArray(), seal.Bytes);

    private static void Transfer(SafeFileHandle source, SafeFileHandle target, SparseCloneSeal seal,
        CancellationToken token, Action? afterWrite = null)
    {
        if (RandomAccess.GetLength(source) != seal.Bytes || RandomAccess.GetLength(target) != seal.Bytes)
            throw new InvalidDataException("A imagem precisa ter sido adaptada para a capacidade do alvo.");
        var data = new byte[BlockSize];
        var holes = Holes(seal);
        foreach (var block in seal.Blocks)
        {
            token.ThrowIfCancellationRequested();
            var buffer = data.AsSpan(0, block.Bytes);
            ReadExact(source, buffer, block.Offset);
            CheckBlock(block, buffer);
            RandomAccess.Write(target, buffer, block.Offset);
            afterWrite?.Invoke();
        }
        foreach (var hole in holes)
        {
            token.ThrowIfCancellationRequested();
            ZeroRange(target, hole);
        }
        token.ThrowIfCancellationRequested();
        RandomAccess.FlushToDisk(target);
    }

    private static object Verify(SafeFileHandle target, SparseCloneSeal seal)
    {
        var actual = ReadAllocated(target, seal.Bytes);
        _ = Complement(actual, seal.Bytes);
        var data = new byte[BlockSize];
        foreach (var block in seal.Blocks)
        {
            var buffer = data.AsSpan(0, block.Bytes);
            ReadExact(target, buffer, block.Offset);
            CheckBlock(block, buffer);
        }
        long readZero = 0;
        int index = 0;
        foreach (var hole in Holes(seal))
        {
            long end = hole.Start + hole.Length;
            while (index < actual.Length && actual[index].Start + actual[index].Length <= hole.Start)
                index++;
            for (int i = index; i < actual.Length && actual[i].Start < end; i++)
            {
                long stop = Math.Min(end, actual[i].Start + actual[i].Length);
                for (long offset = Math.Max(hole.Start, actual[i].Start); offset < stop;)
                {
                    var block = data.AsSpan(0, (int)Math.Min(BlockSize, stop - offset));
                    ReadExact(target, block, offset);
                    if (block.ContainsAnyExcept((byte)0))
                        throw new InvalidDataException($"Dados antigos na região de zero em {offset}.");
                    offset += block.Length;
                    readZero += block.Length;
                }
            }
        }
        return new { DataBlocks = seal.Blocks.Length, AllocatedZeroBytesRead = readZero, SparseProof = true };
    }

    internal static void CheckFixtures(string artifacts)
    {
        var run = CreateRun(artifacts);
        var src = Path.Combine(run, "source.raw");
        var dst = Path.Combine(run, "destination.raw");
        try
        {
            using var source = File.OpenHandle(src, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
            using var target = File.OpenHandle(dst, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
            MarkSparse(source);
            MarkSparse(target);
            const long size = 32L << 20, oldData = 8L << 20;
            RandomAccess.SetLength(source, size);
            RandomAccess.SetLength(target, size);
            byte[] first = [42], tail = [71], dirty = [0xdb];
            RandomAccess.Write(source, first, 0);
            RandomAccess.Write(source, tail, size - 1);
            RandomAccess.FlushToDisk(source);
            using var image = File.Open(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var expected = Convert.ToHexString(SHA256.HashData(image));
            var seal = Generate(source, expected);
            var manifest = Path.Combine(run, "fixture-seal.json");
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(seal);
            File.WriteAllBytes(manifest, manifestBytes);
            string manifestHash = Convert.ToHexString(SHA256.HashData(manifestBytes));
            _ = ReadSeal(manifest, manifestHash);
            File.AppendAllText(manifest, " ");
            Expect<InvalidDataException>(() => ReadSeal(manifest, manifestHash), "manifesto alterado");

            RandomAccess.Write(target, dirty, oldData);
            Transfer(source, target, seal, CancellationToken.None);
            Verify(target, seal);
            using var verified = File.Open(dst, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (expected != Convert.ToHexString(SHA256.HashData(verified)))
                throw new IOException("O controle integral do destino reutilizado falhou.");

            RandomAccess.Write(target, dirty, oldData);
            RandomAccess.FlushToDisk(target);
            Expect<InvalidDataException>(() => Verify(target, seal), "resíduo no alvo");
            RandomAccess.Write(source, dirty, size - 1);
            RandomAccess.FlushToDisk(source);
            Expect<InvalidDataException>(() => Transfer(source, target, seal, CancellationToken.None), "corrupção na origem");
            RandomAccess.Write(source, tail, size - 1);
            using var cancel = new CancellationTokenSource();
            RandomAccess.Write(target, dirty, size - 1);
            Expect<OperationCanceledException>(() => Transfer(source, target, seal, cancel.Token, cancel.Cancel), "cancelamento entre blocos");
            Span<byte> observed = stackalloc byte[1];
            ReadExact(target, observed, size - 1);
            if (observed[0] != dirty[0])
                throw new IOException("A transferência avançou após o cancelamento.");
            File.WriteAllText(Path.Combine(run, "controls.json"), """{"ManifestCorruptionRejected":true,"DirtyTarget":true,"WholeHash":true,"StaleDataRejected":true,"SourceCorruptionRejected":true,"CancellationStoppedNextBlock":true}""");
            Console.WriteLine(run);
        }
        finally
        {
            File.Delete(src);
            File.Delete(dst);
        }
    }

    private static void Expect<T>(Action action, string scenario) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"O ensaio {scenario} esperava {typeof(T).Name}.");
    }

    private static void CheckBlock(SealedCloneBlock block, ReadOnlySpan<byte> data)
    {
        if (Convert.ToHexString(SHA256.HashData(data)) != block.Sha256)
            throw new InvalidDataException($"Bloco divergente no offset {block.Offset}.");
    }

    private static void AppendZeros(IncrementalHash hash, byte[] zeros, long length)
    {
        while (length > 0)
        {
            int count = (int)Math.Min(zeros.Length, length);
            hash.AppendData(zeros, 0, count);
            length -= count;
        }
    }

    private static void ReadExact(SafeFileHandle file, Span<byte> data, long offset)
    {
        if (RandomAccess.Read(file, data, offset) != data.Length)
            throw new IOException($"Leitura incompleta no offset {offset}.");
    }

    private static SafeFileHandle OpenRaw(string path)
    {
        path = Local(path);
        var flags = File.GetAttributes(path);
        if (!path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || !flags.HasFlag(FileAttributes.SparseFile) ||
            (flags & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Selecione um arquivo RAW esparso local.");
        return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static string CreateRun(string artifacts)
    {
        var path = Path.Combine(Local(artifacts), $"smart-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Local(string path)
    {
        var result = Path.GetFullPath(path);
        if (result.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("O ensaio exige arquivos locais.");
        return result;
    }

    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
}
