using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MasterDeploy.Windows;
using Xunit;

namespace MasterDeploy.Tests;

public sealed class ProtectedPublicationTests
{
    [Theory]
    [InlineData("Executor/runtime.dll", true)]
    [InlineData("Executor/../runtime.dll", false)]
    [InlineData("Executor/other/missing.dll", false)]
    public void RejectsTamperedOrOutOfDirectoryPrivilegedComponents(string relative, bool corrupt)
    {
        var temporary = Directory.CreateTempSubdirectory("md-package-");
        try
        {
            var version = Path.Combine(temporary.FullName, "0.1.10");
            var helper = Directory.CreateDirectory(Path.Combine(version, "Executor"));
            byte[] expected = [1, 2, 3];
            File.WriteAllBytes(Path.Combine(helper.FullName, "runtime.dll"), corrupt ? [1, 2, 4] : expected);
            var manifest = Path.Combine(version, "build-manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                Version = "0.1.10",
                SourceCommit = new string('a', 40),
                Runtime = "win-x64",
                Components = new[] { new { Path = relative, Bytes = expected.Length, Sha256 = Convert.ToHexString(SHA256.HashData(expected)) } }
            }), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var error = Assert.Throws<InvalidDataException>(() => PhysicalProtocol.VerifyHelperComponents(version, manifest));
            Assert.Contains(corrupt ? "diverge do manifesto" : "nome inválido", error.Message);
        }
        finally { temporary.Delete(recursive: true); }
    }
}
