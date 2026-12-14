using GamingCafe.Api.Hosting;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Tests;

public class EnvironmentFilesTests
{
    [Fact]
    public void ParsesCommentsQuotesAndEscapesWithoutExposingValues()
    {
        var parsed = EnvironmentFiles.Parse(["# comment", "", "PLAIN=value # comment", "HASH=value#part", "SINGLE='a # b'", "DOUBLE=\"a\\\"b\\n\" # comment"], "test");
        Assert.Equal("value", parsed["PLAIN"]);
        Assert.Equal("value#part", parsed["HASH"]);
        Assert.Equal("a # b", parsed["SINGLE"]);
        Assert.Equal("a\"b\n", parsed["DOUBLE"]);
    }

    [Theory]
    [InlineData("a=secret\nA=other")]
    [InlineData("bad key=secret")]
    [InlineData("A=\"secret")]
    [InlineData("A='secret' garbage")]
    [InlineData("A=\"secret\\q\"")]
    public void RejectsInvalidFilesWithoutPrintingValues(string content)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.Parse(content.Split('\n'), "test"));
        Assert.DoesNotContain("secret", ex.Message);
    }

    [Fact]
    public void AppliesFilePrecedenceAndProtectedTlsPrecedence()
    {
        var root = Directory.CreateTempSubdirectory("gcms-env-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Backend"));
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "Example__Key=root\nASPNETCORE_ENVIRONMENT=Development\n");
            File.WriteAllText(Path.Combine(root.FullName, ".env.development"), "Example__Key=environment\n");
            File.WriteAllText(Path.Combine(root.FullName, "Backend", ".env"), "Example__Key=backend\nLanTls__Host=unapproved\n");
            File.WriteAllText(Path.Combine(root.FullName, "Backend", ".env.development"), "Example__Key=backend-environment\n");
            var values = EnvironmentFiles.Read(root.FullName, "Development");
            var config = new ConfigurationBuilder().AddInMemoryCollection(values)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["LanTls:Host"] = "approved", ["Example:Key"] = "process" }).Build();
            Assert.Equal("backend-environment", values["Example:Key"]);
            Assert.Equal("approved", config["LanTls:Host"]);
            Assert.Equal("process", config["Example:Key"]);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void MissingFilesAreOptionalAndProductionSecretsAreRejected()
    {
        var root = Directory.CreateTempSubdirectory("gcms-env-");
        try
        {
            Assert.Empty(EnvironmentFiles.Read(root.FullName, "Production"));
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "Jwt__SecretKey=private\n");
            Assert.DoesNotContain("private", Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.Read(root.FullName, "Production")).Message);
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "LanTls__Thumbprint=private\n");
            Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.Read(root.FullName, "Development"));
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "Kestrel__Endpoints__Https__Url=https://localhost:5022\n");
            Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.Read(root.FullName, "Production"));
            File.WriteAllText(Path.Combine(root.FullName, ".env"), "ASPNETCORE_ENVIRONMENT=Production\n");
            Assert.Throws<InvalidOperationException>(() => EnvironmentFiles.Read(root.FullName, "Development"));
        }
        finally { root.Delete(true); }
    }
}
