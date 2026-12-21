using System.IO;
using MasterDeploy.Desktop;

namespace MasterDeploy.Tests;

public sealed class HostEnvironmentTests
{
    [Theory]
    [InlineData(true, true, true, "whpx")]
    [InlineData(true, false, false, "whpx;tcg,thread=multi")]
    [InlineData(false, false, false, "tcg,thread=multi")]
    public async Task AccelerationUsesActualProbeAndFallsBack(bool available, bool whpxWorks, bool expected, string calls)
    {
        var attempted = new List<string>();
        var result = await HostEnvironment.SelectAcceleratorAsync(available, (name, _) =>
        {
            attempted.Add(name);
            return Task.FromResult(name != "whpx" || whpxWorks);
        }, new Progress<string>(), CancellationToken.None);
        Assert.Equal(expected, result);
        Assert.Equal(calls.Split(';'), attempted);
    }

    [Fact]
    public async Task RejectsWhenNeitherAcceleratorStarts()
    {
        await Assert.ThrowsAsync<IOException>(() => HostEnvironment.SelectAcceleratorAsync(true,
            (_, _) => Task.FromResult(false), new Progress<string>(), CancellationToken.None));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("\\\\server\\share")]
    public void RejectsNonLocalConfiguredDirectory(string path)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { ImageDirectory = path }));
            Assert.Throws<InvalidDataException>(() => HostEnvironment.ReadImageRoot(root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReusesRelocatedOwnedImageAndRejectsOtherSessions()
    {
        var old = Path.Combine(Path.GetTempPath(), "original", "session-a");
        var current = Path.Combine(Path.GetTempPath(), "restored images", "session-a");
        Assert.Equal(Path.Combine(current, "run-master"),
            ImagePreparationClient.ResolveOwnedPreparation(current, old, Path.Combine(old, "run-master")));
        Assert.Null(ImagePreparationClient.ResolveOwnedPreparation(current, old, Path.Combine(old, "..", "run-other")));
        Assert.Null(ImagePreparationClient.ResolveOwnedPreparation(current, old, Path.Combine(old, "run-master", "nested")));
        Assert.Null(ImagePreparationClient.ResolveOwnedPreparation(Path.Combine(current, "different"), old, Path.Combine(old, "run-master")));
    }

    [Fact]
    public void KeepsExistingDefaultAndResolvesConfiguredFolderWithSpaces()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Equal(Path.Combine(root.FullName, "ImageRuns"), HostEnvironment.ReadImageRoot(root.FullName));
            var custom = root.CreateSubdirectory("Other images");
            File.WriteAllText(Path.Combine(root.FullName, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { ImageDirectory = custom.FullName }));
            Assert.Equal(custom.FullName, HostEnvironment.ReadImageRoot(root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }
}