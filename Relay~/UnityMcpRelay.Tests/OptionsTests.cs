using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace UnityMcp.Relay.Tests
{
    public sealed class OptionsTests
    {
        [Fact]
        public void Defaults_AreApplied()
        {
            RelayOptions options = RelayOptions.Parse(new string[0], delegate { return null; });
            Assert.True(options.Valid);
            Assert.Equal(string.Empty, options.Url);
            Assert.Equal(string.Empty, options.ProjectPath);
            Assert.Equal(8765, options.Port);
            Assert.Equal(30, options.RetrySeconds);
            Assert.Equal(string.Empty, options.Token);
            Assert.True(options.UseCache);
            Assert.False(options.ShowHelp);
            Assert.False(options.ShowVersion);
        }

        [Fact]
        public void AllOptions_AreParsed()
        {
            RelayOptions options = RelayOptions.Parse(
                new[] { "--project", "C:\\proj", "--port", "9000", "--retry-seconds", "7", "--no-cache", "--token", "abc", "--url", "http://127.0.0.1:9000/mcp" },
                delegate { return null; });
            Assert.True(options.Valid);
            Assert.Equal("C:\\proj", options.ProjectPath);
            Assert.Equal(9000, options.Port);
            Assert.Equal(7, options.RetrySeconds);
            Assert.False(options.UseCache);
            Assert.Equal("abc", options.Token);
            Assert.Equal("http://127.0.0.1:9000/mcp", options.Url);
        }

        [Fact]
        public void InlineValues_AreSupported()
        {
            RelayOptions options = RelayOptions.Parse(
                new[] { "--port=9001", "--retry-seconds=0", "--url=http://127.0.0.1:1/mcp" },
                delegate { return null; });
            Assert.True(options.Valid);
            Assert.Equal(9001, options.Port);
            Assert.Equal(0, options.RetrySeconds);
            Assert.Equal("http://127.0.0.1:1/mcp", options.Url);
        }

        [Fact]
        public void EnvironmentToken_IsUsedAndOverriddenByFlag()
        {
            RelayOptions fromEnv = RelayOptions.Parse(new string[0], name => name == "UNITY_MCP_TOKEN" ? "env-token" : null);
            Assert.Equal("env-token", fromEnv.Token);

            RelayOptions overridden = RelayOptions.Parse(new[] { "--token", "flag-token" }, name => name == "UNITY_MCP_TOKEN" ? "env-token" : null);
            Assert.Equal("flag-token", overridden.Token);
        }

        [Fact]
        public void HelpAndVersion_Flags()
        {
            Assert.True(RelayOptions.Parse(new[] { "--help" }, null).ShowHelp);
            Assert.True(RelayOptions.Parse(new[] { "-h" }, null).ShowHelp);
            Assert.True(RelayOptions.Parse(new[] { "--version" }, null).ShowVersion);
            Assert.Contains("unity-mcp-relay", RelayOptions.VersionText);
            Assert.Contains("--project", RelayOptions.HelpText);
        }

        [Theory]
        [InlineData("--unknown")]
        [InlineData("--port")]
        [InlineData("--url")]
        [InlineData("--port", "abc")]
        [InlineData("--port", "70000")]
        [InlineData("--port", "0")]
        [InlineData("--retry-seconds", "-1")]
        [InlineData("--retry-seconds", "x")]
        [InlineData("--url", "ftp://127.0.0.1/mcp")]
        public void InvalidArguments_AreRejected(params string[] args)
        {
            RelayOptions options = RelayOptions.Parse(args, delegate { return null; });
            Assert.False(options.Valid);
            Assert.False(string.IsNullOrEmpty(options.Error));
        }

        [Fact]
        public void Cache_ExpiresAfterTtl()
        {
            string directory = Path.Combine(Path.GetTempPath(), "unity-mcp-relay-cache-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                var cache = new RelayCache(directory, "project:test");
                cache.SaveInitialize("{\"protocolVersion\":\"2025-06-18\"}");
                cache.SaveToolsList("{\"tools\":[{\"name\":\"ping\"}]}");
                Assert.Equal("{\"protocolVersion\":\"2025-06-18\"}", cache.LoadInitialize());
                Assert.Equal("{\"tools\":[{\"name\":\"ping\"}]}", cache.LoadToolsList());

                JsonObject root = JsonNode.Parse(File.ReadAllText(cache.FilePath)) as JsonObject;
                Assert.NotNull(root);
                string old = DateTime.UtcNow.AddDays(-8).ToString("o", CultureInfo.InvariantCulture);
                root["initialize"]["savedAtUtc"] = old;
                File.WriteAllText(cache.FilePath, root.ToJsonString());

                Assert.Null(cache.LoadInitialize());
                Assert.NotNull(cache.LoadToolsList());
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch
                {
                }
            }
        }

        [Fact]
        public void Cache_IsDisabledForNullDirectoryOrKey()
        {
            Assert.False(new RelayCache(null, "k").Enabled);
            Assert.False(new RelayCache("dir", null).Enabled);
            Assert.True(new RelayCache("dir", "k").Enabled);
        }

        [Fact]
        public void RelayVersion_MatchesPackageJsonAndProject()
        {
            string root = FindRepositoryRoot();
            Assert.NotNull(root);
            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "package.json"))))
            {
                string packageVersion = document.RootElement.GetProperty("version").GetString();
                Assert.Equal(packageVersion, RelayOptions.Version);
                string project = File.ReadAllText(Path.Combine(root, "Relay~", "UnityMcpRelay", "UnityMcpRelay.csproj"));
                Assert.Contains("<Version>" + packageVersion + "</Version>", project);
            }
        }

        private static string FindRepositoryRoot()
        {
            string directory = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(directory))
            {
                if (File.Exists(Path.Combine(directory, "package.json")) && Directory.Exists(Path.Combine(directory, "Editor")))
                {
                    return directory;
                }
                directory = Path.GetDirectoryName(directory);
            }
            return null;
        }
    }
}
