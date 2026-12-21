using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Application;
using Microsoft.Win32.SafeHandles;
using static MasterDeploy.StorageLab.LabSparseFiles;

namespace MasterDeploy.StorageLab;

internal static class LabSparseClone
{
    private const int BlockSize = SectorTransfer.SparseBlockBytes;
    private const int MaxManifest = 32 << 20;

    internal static void Seal(string raw, string expectedHash, string output)
    {
        if (!IsHash(expectedHash))
            throw new InvalidDataException("SHA-256 esperado do RAW inválido.");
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

    internal static void MeasureSealedSource(string raw, string manifest, string expectedManifestHash)
    {
        var seal = ReadSeal(manifest, expectedManifestHash);
        using var source = new FileStream(OpenRaw(raw), FileAccess.Read, bufferSize: 1);
        var timer = Stopwatch.StartNew();
        var proof = MasterDeploy.Windows.AllocatedFileRanges.TryProveUnallocated(source.SafeFileHandle, source.Length);
        var validation = SectorTransfer.ValidatePreviouslyVerifiedSparseSource(source, seal, 512, CancellationToken.None, proveUnallocated: proof);
        Console.WriteLine(JsonSerializer.Serialize(new { Scope = "Leitura de arquivo RAW com hash de mapa fornecido pelo ensaio", ManifestSha256 = expectedManifestHash,
            seal.RawSha256, Validation = validation, Seconds = timer.Elapsed.TotalSeconds, ReadBytesPerSecond = validation.BytesRead / timer.Elapsed.TotalSeconds }));
    }

    internal static void Clone(string raw, string manifest, string manifestHash, string artifacts)
    {
        var seal = ReadSeal(manifest, manifestHash);
        using var source = new FileStream(OpenRaw(raw), FileAccess.Read, bufferSize: 1);
        var directory = CreateRun(artifacts);
        var staging = Path.Combine(directory, "pending.raw");
        var result = Path.Combine(directory, "target.raw");
        var timer = Stopwatch.StartNew();
        try
        {
            SparseReadback readback;
            double copySeconds = 0;
            using (var destination = File.OpenHandle(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                MarkSparse(destination);
                RandomAccess.SetLength(destination, seal.Bytes);
                var adapter = new SparseFileDestination(destination, seal.Bytes,
                    () => copySeconds = timer.Elapsed.TotalSeconds);
                readback = SectorTransfer.CopySparseAndVerify(source, seal, seal.Bytes, 512, adapter,
                    () => { }, CancellationToken.None);
            }
            File.Move(staging, result);
            File.WriteAllText(Path.Combine(directory, "smart-clone.json"), JsonSerializer.Serialize(new
            {
                Seal = seal.RawSha256, seal.Bytes, DataBytes = seal.Blocks.Sum(x => (long)x.Bytes),
                ManifestSha256 = manifestHash, CopyAndFlushSeconds = copySeconds,
                VerifySeconds = timer.Elapsed.TotalSeconds - copySeconds,
                Proof = new { readback.DataBlocks, readback.AllocatedZeroBytesRead, SparseProof = true }, Result = result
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
        var destination = new SparseFileDestination(image, seal.Bytes);
        SectorTransfer.VerifySparse(destination, seal, 512, CancellationToken.None);
    }

    internal static SparseCloneSeal Generate(SafeFileHandle source, string? expectedHash)
    {
        long bytes = RandomAccess.GetLength(source);
        if (bytes <= 0 || bytes % 512 != 0 || expectedHash is not null && !IsHash(expectedHash))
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
        if (expectedHash is not null && !digest.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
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
        SectorTransfer.ValidateSparseSeal(seal, 512);
        return seal;
    }

    private sealed class SparseFileDestination(SafeFileHandle file, long capacity, Action? flushed = null,
        Action? written = null) : ISparseSectorDestination
    {
        private readonly byte[] buffer = new byte[BlockSize];
        private ImageRange[]? allocation;

        public void Revalidate()
        {
            if (file.IsClosed || RandomAccess.GetLength(file) != capacity)
                throw new IOException("O arquivo virtual mudou durante a sessão.");
        }

        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            allocation = null;
            RandomAccess.Write(file, data, offset);
            written?.Invoke();
        }

        public int Read(long offset, Span<byte> data) => RandomAccess.Read(file, data, offset);

        public void Flush()
        {
            RandomAccess.FlushToDisk(file);
            allocation = null;
            flushed?.Invoke();
        }

        public void ClearZeroRange(ZeroSectorRange range, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            allocation = null;
            ZeroRange(file, new(range.Offset, range.Bytes));
        }

        public long VerifyZeroRange(ZeroSectorRange range, CancellationToken token)
        {
            allocation ??= ReadAllocated(file, capacity);
            long end = range.Offset + range.Bytes;
            long read = 0;
            int first = 0, limit = allocation.Length;
            while (first < limit)
            {
                int middle = first + (limit - first) / 2;
                if (allocation[middle].Start + allocation[middle].Length <= range.Offset)
                    first = middle + 1;
                else
                    limit = middle;
            }
            for (int index = first; index < allocation.Length && allocation[index].Start < end; index++)
            {
                var extent = allocation[index];
                long stop = Math.Min(end, extent.Start + extent.Length);
                for (long offset = Math.Max(range.Offset, extent.Start); offset < stop;)
                {
                    token.ThrowIfCancellationRequested();
                    var data = buffer.AsSpan(0, (int)Math.Min(buffer.Length, stop - offset));
                    ReadExact(file, data, offset);
                    if (data.ContainsAnyExcept((byte)0))
                        throw new InvalidDataException($"Dados antigos na região de zero em {offset}.");
                    offset += data.Length;
                    read += data.Length;
                }
            }
            return read;
        }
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
            using var image = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1);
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
            _ = SectorTransfer.CopySparseAndVerify(image, seal, size, 512, new SparseFileDestination(target, size),
                () => { }, CancellationToken.None);
            using var verified = File.Open(dst, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (expected != Convert.ToHexString(SHA256.HashData(verified)))
                throw new IOException("O controle integral do destino reutilizado falhou.");

            RandomAccess.Write(target, dirty, oldData);
            RandomAccess.FlushToDisk(target);
            Expect<InvalidDataException>(() => SectorTransfer.VerifySparse(new SparseFileDestination(target, size), seal, 512, CancellationToken.None), "resíduo no alvo");
            RandomAccess.Write(source, dirty, size - 1);
            RandomAccess.FlushToDisk(source);
            Expect<InvalidDataException>(() => SectorTransfer.CopySparseAndVerify(image, seal, size, 512,
                new SparseFileDestination(target, size), () => { }, CancellationToken.None), "corrupção na origem");
            RandomAccess.Write(source, tail, size - 1);
            using var cancel = new CancellationTokenSource();
            RandomAccess.Write(target, dirty, size - 1);
            Expect<OperationCanceledException>(() => SectorTransfer.CopySparseAndVerify(image, seal, size, 512,
                new SparseFileDestination(target, size, written: cancel.Cancel), () => { }, cancel.Token), "cancelamento entre blocos");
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
