using System.IO;
using DiscUtils.Iso9660;
using MasterDeploy.Infrastructure;

namespace MasterDeploy.Tests;

public sealed class IsoLibraryTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("masterdeploy-library-").FullName;

    [Fact]
    public async Task DiscoversKnownImagesAndKeepsLaterImportsAndChecks()
    {
        var known = Path.Combine(directory, "Windows 10.iso");
        var second = Path.Combine(directory, "Windows 11.iso");
        var custom = Path.Combine(directory, "Outra ISO.iso");
        CreateWindowsFixture(known, "install.esd");
        CreateWindowsFixture(second, "install.wim");
        CreateWindowsFixture(custom, "install.wim");

        var libraryFile = Path.Combine(directory, "iso-library.sqlite");
        var library = new IsoLibrary(libraryFile);
        library.DiscoverDocuments(directory);
        Assert.Equal(new[] { known, second }, library.ReadAll().Select(entry => entry.Path));
        Assert.Equal(custom, library.Import(Path.Combine(directory, ".", "Outra ISO.iso")));
        Assert.Equal(custom, library.Import(custom));
        var result = await IsoInspector.VerifyAsync(known, null, CancellationToken.None);
        library.SaveInspection(known, result.Inspection);

        var reopened = new IsoLibrary(libraryFile);
        reopened.DiscoverDocuments(directory);
        var entries = reopened.ReadAll();
        Assert.Equal(3, entries.Count);
        Assert.Equal(result.Inspection, Assert.Single(entries, entry => entry.Path == known).LastInspection);
        Assert.Null(Assert.Single(entries, entry => entry.Path == custom).LastInspection);
    }

    [Theory]
    [InlineData("install.wim")]
    [InlineData("install.esd")]
    [InlineData("install.swm")]
    public async Task InspectionRecognizesWindowsMediaAndComparesTheHash(string installImage)
    {
        var iso = Path.Combine(directory, "sample.iso");
        CreateWindowsFixture(iso, installImage);
        var hash = await IsoHash.ReadAsync(iso, null, CancellationToken.None);
        var result = await IsoInspector.VerifyAsync(iso, hash.Sha256.ToLowerInvariant(), CancellationToken.None);
        Assert.True(result.MatchesReference);
        Assert.Equal(hash.Bytes, result.Inspection.Bytes);
        Assert.Equal(hash.Sha256, result.Inspection.Sha256);
        Assert.Equal("ISO 9660", result.Inspection.FileSystem);
        Assert.Equal($@"sources\{installImage}", result.Inspection.InstallImage);
        Assert.Null(result.Inspection.StructureIssue);
    }

    [Fact]
    public async Task AHashOrExpectedNamesAloneDoNotValidateStructure()
    {
        var iso = Path.Combine(directory, "sample.iso");
        var builder = new CDBuilder { UseJoliet = true };
        builder.AddFile("setup.exe", new byte[] { 1, 2, 3 });
        builder.AddFile(@"sources\boot.wim", "MSWIM\0\0\0"u8.ToArray());
        builder.AddFile(@"sources\install.wim", "MSWIM\0\0\0"u8.ToArray());
        builder.Build(iso);

        var result = await IsoInspector.VerifyAsync(iso, new string('0', 64), CancellationToken.None);
        Assert.False(result.MatchesReference);
        Assert.NotNull(result.Inspection.StructureIssue);
        Assert.Null(result.Inspection.InstallImage);
        Assert.Equal(64, result.Inspection.Sha256.Length);
    }

    [Fact]
    public async Task ImportRejectsAbsentFilesAndReportsUnknownStructure()
    {
        var library = new IsoLibrary(Path.Combine(directory, "iso-library.sqlite"));
        var path = Path.Combine(directory, "ausente.iso");
        Assert.Throws<FileNotFoundException>(() => library.Import(path));
        Assert.Throws<ArgumentException>(() => library.Import(Path.Combine(directory, "arquivo.txt")));
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 });
        library.Import(path);

        var result = await IsoInspector.VerifyAsync(path, null, CancellationToken.None);
        Assert.Null(result.Inspection.FileSystem);
        Assert.NotNull(result.Inspection.StructureIssue);
        Assert.Equal(64, result.Inspection.Sha256.Length);
    }

    private static void CreateWindowsFixture(string path, string installImage)
    {
        var builder = new CDBuilder { UseJoliet = true };
        builder.AddFile("setup.exe", "MZ"u8.ToArray());
        builder.AddFile(@"sources\boot.wim", "MSWIM\0\0\0"u8.ToArray());
        builder.AddFile($@"sources\{installImage}", "MSWIM\0\0\0"u8.ToArray());
        builder.Build(path);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
