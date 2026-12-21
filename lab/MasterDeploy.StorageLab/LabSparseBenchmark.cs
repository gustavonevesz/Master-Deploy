using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using static MasterDeploy.StorageLab.LabSparseFiles;

namespace MasterDeploy.StorageLab;

internal static class LabSparseBenchmark
{
    private const int MiB = 1 << 20;

    internal static async Task<string> RunAsync(string artifacts)
    {
        var folder = Path.Combine(Path.GetFullPath(artifacts), $"sparse-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var results = new List<TrialResult>();
        Trial[] trials =
        [
            new("Integral", MiB, 0, true),
            new("OmissaoInsegura", MiB, 0, true),
            new("NovoEsparso", MiB, 0, false),
            new("LimpezaEsparsa", MiB, 0, true),
            new("LerEEscreverZeros", MiB, 0, true),
            new("LimpezaEsparsa", 256 << 10, 1, true),
            new("LimpezaEsparsa", 4 * MiB, 1, true),
            new("LimpezaEsparsa", MiB, 1, true),
            new("LimpezaEsparsa", MiB, 4, true)
        ];
        foreach (var capacity in new[] { 2L << 30, 8L << 30 })
        {
            var input = Path.Combine(folder, "source.raw");
            var output = Path.Combine(folder, "destination.raw");
            try
            {
                using var source = File.OpenHandle(input, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
                MarkSparse(source);
                RandomAccess.SetLength(source, capacity);
                SeedSource(source, capacity);
                RandomAccess.FlushToDisk(source);
                var ranges = ReadAllocated(source, capacity);
                var holes = Complement(ranges, capacity);
                var fullHash = HashFile(input);
                var mappedHash = HashMapped(source, ranges);
                foreach (var trial in trials)
                {
                    try
                    {
                        var result = await RunTrialAsync(trial, source, input, output, capacity, ranges, holes, fullHash, mappedHash);
                        results.Add(result);
                        Console.WriteLine(JsonSerializer.Serialize(result));
                    }
                    finally { File.Delete(output); }
                }
                if (HashFile(input) != fullHash)
                    throw new IOException("A imagem sintética de origem mudou.");
            }
            finally { File.Delete(input); }
        }

        var report = Path.Combine(folder, "benchmarks.json");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            Scope = "Somente arquivos RAW sintéticos em NTFS, sem montar volumes",
            BufferUnit = "bytes",
            Trials = results
        }, new JsonSerializerOptions { WriteIndented = true }));
        return report;
    }

    internal static string RunSourceValidation(string artifacts)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(artifacts), $"source-bench-{Guid.NewGuid():N}"));
        var path = Path.Combine(folder.FullName, "source.raw");
        const long capacity = 2L << 30;
        try
        {
            using (var source = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                MarkSparse(source);
                RandomAccess.SetLength(source, capacity);
                SeedSource(source, capacity);
                RandomAccess.FlushToDisk(source);
            }
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
            var seal = LabSparseClone.Generate(input.SafeFileHandle, null);
            var proof = MasterDeploy.Windows.AllocatedFileRanges.TryProveUnallocated(input.SafeFileHandle, capacity);
            var results = new List<object>();
            foreach (bool full in new[] { true, false, false, true })
            {
                var timer = Stopwatch.StartNew();
                var validation = full
                    ? MasterDeploy.Application.SectorTransfer.ValidateSparseSource(input, seal, 512, CancellationToken.None, proveUnallocated: proof)
                    : MasterDeploy.Application.SectorTransfer.ValidatePreviouslyVerifiedSparseSource(input, seal, 512, CancellationToken.None, proveUnallocated: proof);
                results.Add(new { FullHash = full, Validation = validation, Seconds = timer.Elapsed.TotalSeconds,
                    ReadBytesPerSecond = validation.BytesRead / timer.Elapsed.TotalSeconds });
            }
            var report = Path.Combine(folder.FullName, "source-validation.json");
            File.WriteAllText(report, JsonSerializer.Serialize(new { Scope = "Arquivo virtual NTFS descartável, mesma origem e mapa", seal.RawSha256,
                CacheOrder = "integral, mapa, mapa, integral", Results = results }, new JsonSerializerOptions { WriteIndented = true }));
            return report;
        }
        finally { File.Delete(path); }
    }

    private static async Task<TrialResult> RunTrialAsync(Trial trial, SafeFileHandle source, string input, string path,
        long capacity, ImageRange[] ranges, ImageRange[] holes, string fullHash, string mappedHash)
    {
        using var destination = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
        MarkSparse(destination);
        RandomAccess.SetLength(destination, capacity);
        var seed = trial.Dirty ? SeedDestination(destination, holes) : 0;
        RandomAccess.FlushToDisk(destination);

        var timer = Stopwatch.StartNew();
        long rewrite = 0;
        if (trial.Name == "LimpezaEsparsa")
            foreach (var hole in holes)
                ZeroRange(destination, hole);
        if (trial.Name == "LerEEscreverZeros")
            rewrite = RewriteDirtyZeros(destination, holes, trial.BufferBytes);
        var clearElapsed = timer.Elapsed.TotalSeconds;
        var copyRanges = trial.Name == "Integral" ? [new ImageRange(0, capacity)] : ranges;
        if (trial.Workers == 0)
            CopySync(source, destination, copyRanges, trial.BufferBytes);
        else
        {
            using var reader = File.OpenHandle(input, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.Asynchronous);
            using var writer = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, FileOptions.Asynchronous);
            await CopyAsync(reader, writer, copyRanges, trial.BufferBytes, trial.Workers);
        }
        var copyElapsed = timer.Elapsed.TotalSeconds - clearElapsed;
        var flushStart = timer.Elapsed.TotalSeconds;
        RandomAccess.FlushToDisk(destination);
        var total = timer.Elapsed.TotalSeconds;
        var mappedVerified = HashMapped(destination, ranges) == mappedHash;
        var verified = HashFile(path) == fullHash;
        var verifyTime = timer.Elapsed.TotalSeconds - total;
        if (!mappedVerified || verified == (trial.Name == "OmissaoInsegura"))
            throw new IOException($"Resultado inesperado do controle de integridade {trial.Name}.");
        return new(trial.Name, capacity, trial.BufferBytes, trial.Workers, ranges.Sum(e => e.Length), seed,
            copyRanges.Sum(e => e.Length) + rewrite, trial.Name == "LerEEscreverZeros" ? holes.Sum(e => e.Length) : 0,
            rewrite, clearElapsed, copyElapsed, total - flushStart, total, verifyTime, mappedVerified, verified);
    }

    private static void SeedSource(SafeFileHandle file, long capacity)
    {
        var buffer = new byte[MiB];
        var random = new Random(516);
        foreach (long position in new[] { 0, capacity / 4, capacity / 2, capacity - 64L * MiB })
        {
            for (long offset = 0; offset < 64L * MiB; offset += buffer.Length)
            {
                random.NextBytes(buffer);
                RandomAccess.Write(file, buffer, position + offset);
            }
        }
        // An allocated range that reads as zeros is retained as data by the allocation map.
        RandomAccess.Write(file, new byte[MiB], 128L * MiB);
    }

    private static long SeedDestination(SafeFileHandle file, ImageRange[] holes)
    {
        var marker = new byte[MiB];
        Array.Fill(marker, (byte)0x6d);
        long bytes = 0;
        foreach (var hole in holes.Where(hole => hole.Length >= 4 * MiB))
        {
            for (var section = 0; section < 8; section++)
            {
                long units = hole.Length / MiB;
                long offset = hole.Start + (units - 1) * section / 8 * MiB;
                RandomAccess.Write(file, marker, offset);
                bytes += marker.Length;
            }
        }
        if (bytes == 0)
            throw new IOException("O controle precisa conter dados anteriores.");
        return bytes;
    }

    private static long RewriteDirtyZeros(SafeFileHandle target, ImageRange[] holes, int blockBytes)
    {
        var read = new byte[blockBytes];
        var zeros = new byte[blockBytes];
        long rewritten = 0;
        foreach (var hole in holes)
        {
            for (long offset = hole.Start; offset < hole.Start + hole.Length;)
            {
                int count = (int)Math.Min(blockBytes, hole.Start + hole.Length - offset);
                var block = read.AsSpan(0, count);
                RequireSize(RandomAccess.Read(target, block, offset), count);
                if (block.ContainsAnyExcept((byte)0))
                {
                    RandomAccess.Write(target, zeros.AsSpan(0, count), offset);
                    rewritten += count;
                }
                offset += count;
            }
        }
        return rewritten;
    }

    private static void CopySync(SafeFileHandle source, SafeFileHandle target, ImageRange[] ranges, int blockBytes)
    {
        var buffer = new byte[blockBytes];
        foreach (var range in ranges)
            for (long offset = range.Start; offset < range.Start + range.Length;)
            {
                var block = buffer.AsSpan(0, (int)Math.Min(blockBytes, range.Start + range.Length - offset));
                RequireSize(RandomAccess.Read(source, block, offset), block.Length);
                RandomAccess.Write(target, block, offset);
                offset += block.Length;
            }
    }

    private static async Task CopyAsync(SafeFileHandle source, SafeFileHandle target, ImageRange[] ranges, int bytes, int workers)
    {
        var buffers = Enumerable.Range(0, workers).Select(_ => new byte[bytes]).ToArray();
        var pending = new Task[workers];
        foreach (var range in ranges)
        {
            for (long offset = range.Start; offset < range.Start + range.Length;)
            {
                int slots = 0;
                while (slots < workers && offset < range.Start + range.Length)
                {
                    var block = buffers[slots].AsMemory(0, (int)Math.Min(bytes, range.Start + range.Length - offset));
                    pending[slots++] = CopyBlockAsync(source, target, block, offset);
                    offset += block.Length;
                }
                await Task.WhenAll(pending.AsSpan(0, slots).ToArray());
            }
        }
    }

    private static async Task CopyBlockAsync(SafeFileHandle source, SafeFileHandle target, Memory<byte> block, long offset)
    {
        RequireSize(await RandomAccess.ReadAsync(source, block, offset), block.Length);
        await RandomAccess.WriteAsync(target, block, offset);
    }

    private static void RequireSize(int actual, int expected)
    {
        if (actual != expected)
            throw new IOException("Leitura incompleta no arquivo virtual.");
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, MiB, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string HashMapped(SafeFileHandle file, ImageRange[] ranges)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[MiB];
        Span<byte> header = stackalloc byte[16];
        foreach (var range in ranges)
        {
            BinaryPrimitives.WriteInt64LittleEndian(header, range.Start);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], range.Length);
            hash.AppendData(header);
            for (long offset = range.Start; offset < range.Start + range.Length;)
            {
                var block = buffer.AsSpan(0, (int)Math.Min(buffer.Length, range.Start + range.Length - offset));
                RequireSize(RandomAccess.Read(file, block, offset), block.Length);
                hash.AppendData(block);
                offset += block.Length;
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed record Trial(string Name, int BufferBytes, int Workers, bool Dirty);
    private sealed record TrialResult(string Name, long Capacity, int BufferBytes, int AsyncWorkers, long MappedBytes,
        long StaleSeedBytes, long DataWrittenBytes, long ZeroScanBytes, long ZeroRewriteBytes, double ZeroSeconds,
        double CopySeconds, double FlushSeconds, double TotalSeconds, double VerifySeconds, bool MappedHashEqual, bool WholeHashEqual);
}
