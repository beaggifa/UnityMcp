using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcp.Editor.Tests
{
    public class UiHelperTests
    {
        [TearDown]
        public void TearDown()
        {
            McpConsoleBuffer.Clear();
        }

        [Test]
        public void ClientConfigTemplates_CoverAllClients()
        {
            Assert.AreEqual(8, ClientConfigTemplates.Names.Length);
            string[] keys = { "trae", "workbuddy", "cursor", "claude-code", "qoder", "vscode", "generic", "claude-desktop-stdio" };
            string[] configPaths = { ".trae/mcp.json", ".mcp.json", ".cursor/mcp.json", ".mcp.json", ".mcp.json", ".vscode/mcp.json", ".mcp.json", null };
            const int port = 9876;
            const string token = "secret-token-value";
            string endpoint = "http://127.0.0.1:" + port + "/mcp";
            string sse = "http://127.0.0.1:" + port + "/sse";

            for (int i = 0; i < ClientConfigTemplates.Names.Length; i++)
            {
                Assert.IsFalse(string.IsNullOrEmpty(ClientConfigTemplates.Names[i]));
                Assert.AreEqual(keys[i], ClientConfigTemplates.GetPlatformKey(i));
                Assert.AreEqual(configPaths[i], ClientConfigTemplates.GetProjectConfigPath(i));
                Assert.AreEqual(configPaths[i] != null, ClientConfigTemplates.SupportsProjectWrite(i));
                Assert.IsFalse(string.IsNullOrEmpty(ClientConfigTemplates.GetFileHint(i)));
                string note = ClientConfigTemplates.GetNote(i, port, token);
                if (i == ClientConfigTemplates.ClaudeDesktopStdio)
                {
                    StringAssert.Contains("--project", note);
                    StringAssert.Contains("--port", note);
                    StringAssert.Contains("--token", note);
                    string stdioSnippet = ClientConfigTemplates.BuildSnippet(i, port, token);
                    JObject stdio = JObject.Parse(stdioSnippet);
                    Assert.IsNull(stdio["servers"]);
                    JObject stdioServer = (JObject)stdio["mcpServers"]["unity"];
                    Assert.AreEqual(ClientConfigTemplates.RelayPathPlaceholder, stdioServer.Value<string>("command"));
                    CollectionAssert.AreEqual(
                        new[] { "--project", ClientConfigTemplates.ProjectPathPlaceholder, "--port", "9876", "--token", token },
                        ((JArray)stdioServer["args"]).Select(t => t.Value<string>()).ToArray());
                    Assert.IsNull(stdioServer["url"]);
                    Assert.IsNull(stdioServer["headers"]);
                    continue;
                }
                StringAssert.Contains(sse, note);
                if (i == ClientConfigTemplates.ClaudeCode)
                {
                    StringAssert.Contains("claude mcp add --transport http", note);
                    StringAssert.Contains("--scope project", note);
                    StringAssert.Contains(endpoint, note);
                    StringAssert.Contains(token, note);
                }

                string snippet = ClientConfigTemplates.BuildSnippet(i, port, token);
                JObject parsed = JObject.Parse(snippet);
                if (i == ClientConfigTemplates.VsCode)
                {
                    Assert.IsNull(parsed["mcpServers"]);
                    JObject server = (JObject)parsed["servers"]["unity"];
                    Assert.AreEqual("http", server.Value<string>("type"));
                    Assert.AreEqual(endpoint, server.Value<string>("url"));
                    Assert.AreEqual("Bearer " + token, server["headers"].Value<string>("Authorization"));
                }
                else
                {
                    Assert.IsNull(parsed["servers"]);
                    JObject server = (JObject)parsed["mcpServers"]["unity"];
                    Assert.AreEqual(endpoint, server.Value<string>("url"));
                    Assert.AreEqual("Bearer " + token, server["headers"].Value<string>("Authorization"));
                    if (i == ClientConfigTemplates.ClaudeCode || i == ClientConfigTemplates.Qoder)
                    {
                        Assert.AreEqual("http", server.Value<string>("type"));
                    }
                    else
                    {
                        Assert.IsNull(server["type"]);
                    }
                }
            }

            Assert.AreEqual(endpoint, ClientConfigTemplates.BuildEndpoint(port));
            Assert.AreEqual(sse, ClientConfigTemplates.BuildSseEndpoint(port));
            JObject project = JObject.Parse(ClientConfigTemplates.BuildProjectMcpJson(port, token));
            Assert.AreEqual("http", project["mcpServers"]["unity"].Value<string>("type"));
        }

        [Test]
        public void ClientConfigTemplates_OmitsAuthorizationWhenTokenNotRequired()
        {
            const int port = 9876;
            for (int i = 0; i < ClientConfigTemplates.Names.Length; i++)
            {
                string rootKey = i == ClientConfigTemplates.VsCode ? "servers" : "mcpServers";
                string existing = "{\"" + rootKey + "\":{\"other\":{\"url\":\"http://127.0.0.1:9999/mcp\"}}}";
                string snippet = ClientConfigTemplates.BuildSnippet(i, port, null);
                if (i == ClientConfigTemplates.ClaudeDesktopStdio)
                {
                    JObject stdio = JObject.Parse(snippet);
                    JObject stdioServer = (JObject)stdio["mcpServers"]["unity"];
                    Assert.AreEqual(ClientConfigTemplates.RelayPathPlaceholder, stdioServer.Value<string>("command"));
                    CollectionAssert.AreEqual(
                        new[] { "--project", ClientConfigTemplates.ProjectPathPlaceholder, "--port", "9876" },
                        ((JArray)stdioServer["args"]).Select(t => t.Value<string>()).ToArray());
                    Assert.IsFalse(snippet.Contains("--token"));
                    Assert.IsFalse(snippet.Contains("Authorization"));
                    bool stdioHadUnity;
                    Assert.AreEqual(snippet, ClientConfigTemplates.BuildConfigJson(i, port, null, existing, out stdioHadUnity));
                    Assert.IsFalse(stdioHadUnity);
                    continue;
                }
                JObject parsed = JObject.Parse(snippet);
                JObject server = (JObject)parsed[rootKey]["unity"];
                Assert.AreEqual(ClientConfigTemplates.BuildEndpoint(port), server.Value<string>("url"));
                Assert.IsNull(server["headers"]);
                Assert.IsFalse(snippet.Contains("Authorization"));
                Assert.AreEqual(snippet, ClientConfigTemplates.BuildSnippet(i, port, string.Empty));

                string note = ClientConfigTemplates.GetNote(i, port, null);
                Assert.IsFalse(note.Contains("--header"));
                if (i == ClientConfigTemplates.ClaudeCode)
                {
                    StringAssert.Contains("claude mcp add --transport http unity --scope project " + ClientConfigTemplates.BuildEndpoint(port), note);
                }

                bool hadUnity;
                JObject merged = JObject.Parse(ClientConfigTemplates.BuildConfigJson(i, port, null, existing, out hadUnity));
                Assert.IsTrue(merged[rootKey]["other"] != null);
                Assert.IsNull(merged[rootKey]["unity"]["headers"]);
            }
        }

        [Test]
        public void ClientConfigTemplates_BuildsStdioSnippetWithConfiguredRelayPath()
        {
            JObject parsed = JObject.Parse(ClientConfigTemplates.BuildSnippet(
                ClientConfigTemplates.ClaudeDesktopStdio, 8765, "tok", " C:\\tools\\unity-mcp-relay.exe ", "D:\\My Project"));
            JObject server = (JObject)parsed["mcpServers"]["unity"];
            Assert.AreEqual("C:\\tools\\unity-mcp-relay.exe", server.Value<string>("command"));
            CollectionAssert.AreEqual(
                new[] { "--project", "D:\\My Project", "--port", "8765", "--token", "tok" },
                ((JArray)server["args"]).Select(t => t.Value<string>()).ToArray());

            JObject blank = JObject.Parse(ClientConfigTemplates.BuildSnippet(
                ClientConfigTemplates.ClaudeDesktopStdio, 8765, null, "   ", string.Empty));
            Assert.AreEqual(ClientConfigTemplates.RelayPathPlaceholder, blank["mcpServers"]["unity"].Value<string>("command"));
            Assert.AreEqual(ClientConfigTemplates.ProjectPathPlaceholder, blank["mcpServers"]["unity"]["args"][1].Value<string>());
        }

        [Test]
        public void ClientConfigTemplates_BuildPerClientProjectConfigAndMerge()
        {
            const int port = 9876;
            const string token = "merge-token";
            string endpoint = ClientConfigTemplates.BuildEndpoint(port);

            for (int i = 0; i < ClientConfigTemplates.Names.Length; i++)
            {
                string fresh = ClientConfigTemplates.BuildConfigJson(i, port, token);
                Assert.AreEqual(ClientConfigTemplates.BuildSnippet(i, port, token), fresh);
                bool hadEntry;
                string fromEmpty = ClientConfigTemplates.BuildConfigJson(i, port, token, "", out hadEntry);
                Assert.IsFalse(hadEntry);
                Assert.AreEqual(fresh, fromEmpty);
            }

            bool hadUnity;
            string vscodeExisting = "{\"inputs\":[{\"id\":\"x\"}],\"servers\":{\"other\":{\"type\":\"http\",\"url\":\"http://127.0.0.1:1111/mcp\"}}}";
            string vscodeMerged = ClientConfigTemplates.BuildConfigJson(ClientConfigTemplates.VsCode, port, token, vscodeExisting, out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject vscodeParsed = JObject.Parse(vscodeMerged);
            Assert.IsNull(vscodeParsed["mcpServers"]);
            Assert.AreEqual("x", vscodeParsed["inputs"][0].Value<string>("id"));
            Assert.AreEqual("http://127.0.0.1:1111/mcp", vscodeParsed["servers"]["other"].Value<string>("url"));
            Assert.AreEqual("http", vscodeParsed["servers"]["unity"].Value<string>("type"));
            Assert.AreEqual(endpoint, vscodeParsed["servers"]["unity"].Value<string>("url"));
            Assert.AreEqual("Bearer " + token, vscodeParsed["servers"]["unity"]["headers"].Value<string>("Authorization"));

            string cursorExisting = "{\"mcpServers\":{\"unity\":{\"url\":\"http://old\"},\"other\":{\"url\":\"http://127.0.0.1:2222/mcp\"}}}";
            string cursorMerged = ClientConfigTemplates.BuildConfigJson(ClientConfigTemplates.Cursor, port, token, cursorExisting, out hadUnity);
            Assert.IsTrue(hadUnity);
            JObject cursorParsed = JObject.Parse(cursorMerged);
            Assert.IsNull(cursorParsed["servers"]);
            Assert.AreEqual("http://127.0.0.1:2222/mcp", cursorParsed["mcpServers"]["other"].Value<string>("url"));
            Assert.AreEqual(endpoint, cursorParsed["mcpServers"]["unity"].Value<string>("url"));
            Assert.IsNull(cursorParsed["mcpServers"]["unity"]["type"]);

            string traeMerged = ClientConfigTemplates.BuildConfigJson(ClientConfigTemplates.Trae, port, token, "{ not json", out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject traeParsed = JObject.Parse(traeMerged);
            Assert.IsNull(traeParsed["mcpServers"]["unity"]["type"]);
            Assert.AreEqual(endpoint, traeParsed["mcpServers"]["unity"].Value<string>("url"));
        }

        [Test]
        public void ClientConfigTemplates_MergesJsoncConfigAndPreservesOtherEntries()
        {
            const int port = 9876;
            const string token = "jsonc-token";
            string existing = "{\n"
                + "  // WorkBuddy / CodeBuddy allow comments in MCP config files\n"
                + "  \"mcpServers\": {\n"
                + "    \"other\": {\n"
                + "      \"url\": \"http://127.0.0.1:1111/mcp\", /* keep https://example.com untouched */\n"
                + "      \"headers\": { \"X-Note\": \"a // b /* c */\" },\n"
                + "    },\n"
                + "  },\n"
                + "}\n";
            bool hadUnity;
            string merged = ClientConfigTemplates.BuildConfigJson(ClientConfigTemplates.WorkBuddy, port, token, existing, out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject parsed = JObject.Parse(merged);
            Assert.AreEqual("http://127.0.0.1:1111/mcp", parsed["mcpServers"]["other"].Value<string>("url"));
            Assert.AreEqual("a // b /* c */", parsed["mcpServers"]["other"]["headers"].Value<string>("X-Note"));
            Assert.IsNull(parsed["mcpServers"]["unity"]["type"]);
            Assert.AreEqual(ClientConfigTemplates.BuildEndpoint(port), parsed["mcpServers"]["unity"].Value<string>("url"));
            Assert.AreEqual("Bearer " + token, parsed["mcpServers"]["unity"]["headers"].Value<string>("Authorization"));
        }

        [Test]
        public void ClientConfigTemplates_MergesExistingProjectJson()
        {
            const int port = 9876;
            const string token = "merge-token";
            string existingWithUnity = "{\"mcpServers\":{\"other\":{\"url\":\"http://127.0.0.1:1111/mcp\"},\"unity\":{\"url\":\"http://old\"}},\"extra\":true}";
            bool hadUnity;
            string merged = ClientConfigTemplates.BuildProjectMcpJson(port, token, existingWithUnity, out hadUnity);
            Assert.IsTrue(hadUnity);
            JObject parsed = JObject.Parse(merged);
            Assert.IsTrue(parsed.Value<bool>("extra"));
            Assert.AreEqual("http://127.0.0.1:1111/mcp", parsed["mcpServers"]["other"].Value<string>("url"));
            Assert.AreEqual(ClientConfigTemplates.BuildEndpoint(port), parsed["mcpServers"]["unity"].Value<string>("url"));
            Assert.AreEqual("Bearer " + token, parsed["mcpServers"]["unity"]["headers"].Value<string>("Authorization"));
            Assert.AreEqual("http", parsed["mcpServers"]["unity"].Value<string>("type"));

            string existingWithoutUnity = "{\"mcpServers\":{\"other\":{\"url\":\"http://127.0.0.1:1111/mcp\"}}}";
            string merged2 = ClientConfigTemplates.BuildProjectMcpJson(port, token, existingWithoutUnity, out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject parsed2 = JObject.Parse(merged2);
            Assert.IsNotNull(parsed2["mcpServers"]["other"]);
            Assert.IsNotNull(parsed2["mcpServers"]["unity"]);

            string existingNoServers = "{\"otherRoot\":1}";
            string merged3 = ClientConfigTemplates.BuildProjectMcpJson(port, token, existingNoServers, out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject parsed3 = JObject.Parse(merged3);
            Assert.AreEqual(1, parsed3.Value<int>("otherRoot"));
            Assert.AreEqual(ClientConfigTemplates.BuildEndpoint(port), parsed3["mcpServers"]["unity"].Value<string>("url"));

            string invalidJson = "{ this is not json";
            string merged4 = ClientConfigTemplates.BuildProjectMcpJson(port, token, invalidJson, out hadUnity);
            Assert.IsFalse(hadUnity);
            JObject parsed4 = JObject.Parse(merged4);
            Assert.AreEqual(ClientConfigTemplates.BuildEndpoint(port), parsed4["mcpServers"]["unity"].Value<string>("url"));

            string empty = ClientConfigTemplates.BuildProjectMcpJson(port, token, "", out hadUnity);
            Assert.IsFalse(hadUnity);
            Assert.AreEqual(ClientConfigTemplates.BuildProjectMcpJson(port, token), empty);
        }

        [Test]
        public void Localization_FollowsEditorLanguageAndCoversBothLanguages()
        {
            try
            {
                Assert.AreEqual(McpLanguage.ChineseSimplified, McpEditorLanguage.Resolve(SystemLanguage.ChineseSimplified));
                Assert.AreEqual(McpLanguage.ChineseSimplified, McpEditorLanguage.Resolve(SystemLanguage.ChineseTraditional));
                Assert.AreEqual(McpLanguage.ChineseSimplified, McpEditorLanguage.Resolve(SystemLanguage.Chinese));
                Assert.AreEqual(McpLanguage.English, McpEditorLanguage.Resolve(SystemLanguage.English));
                Assert.AreEqual(McpLanguage.English, McpEditorLanguage.Resolve(SystemLanguage.Japanese));
                Assert.AreEqual(McpLanguage.ChineseSimplified, McpEditorLanguage.ResolveLocale("zh-Hans"));
                Assert.AreEqual(McpLanguage.ChineseSimplified, McpEditorLanguage.ResolveLocale("zh_CN"));
                Assert.AreEqual(McpLanguage.English, McpEditorLanguage.ResolveLocale("en-US"));
                Assert.AreEqual(McpLanguage.English, McpEditorLanguage.ResolveLocale("ja-JP"));
                Assert.AreEqual(McpLanguage.English, McpEditorLanguage.ResolveLocale(""));

                SystemLanguage detected;
                Assert.IsTrue(McpEditorLanguage.TryGetEditorSystemLanguage(out detected), "UnityEditor.LocalizationDatabase.currentEditorLanguage should be readable through reflection");
                Assert.AreNotEqual(SystemLanguage.Unknown, detected);
                McpEditorLanguage.SetOverride(null);
                McpLanguage automatic = McpEditorLanguage.Current;
                Assert.IsTrue(automatic == McpLanguage.ChineseSimplified || automatic == McpLanguage.English);

                int keyCount = 0;
                foreach (string key in McpText.Keys)
                {
                    keyCount++;
                    string zh = McpText.GetRaw(McpLanguage.ChineseSimplified, key);
                    string en = McpText.GetRaw(McpLanguage.English, key);
                    Assert.IsFalse(string.IsNullOrEmpty(zh), "Missing Chinese text: " + key);
                    Assert.IsFalse(string.IsNullOrEmpty(en), "Missing English text: " + key);
                    CollectionAssert.AreEqual(McpText.ExtractPlaceholders(zh), McpText.ExtractPlaceholders(en), "Placeholder mismatch: " + key);
                }
                Assert.Greater(keyCount, 100);

                McpEditorLanguage.SetOverride(McpLanguage.ChineseSimplified);
                string zhHint = ClientConfigTemplates.GetFileHint(ClientConfigTemplates.Trae);
                string zhGeneric = ClientConfigTemplates.Names[ClientConfigTemplates.GenericJson];
                string zhNote = McpText.T("header.start");
                McpEditorLanguage.SetOverride(McpLanguage.English);
                string enHint = ClientConfigTemplates.GetFileHint(ClientConfigTemplates.Trae);
                string enGeneric = ClientConfigTemplates.Names[ClientConfigTemplates.GenericJson];
                string enNote = McpText.T("header.start");
                Assert.AreEqual("通用 JSON", zhGeneric);
                Assert.AreEqual("Generic JSON", enGeneric);
                Assert.AreEqual("启动", zhNote);
                Assert.AreEqual("Start", enNote);
                Assert.AreNotEqual(zhHint, enHint);
                StringAssert.Contains(".trae/mcp.json", zhHint);
                StringAssert.Contains(".trae/mcp.json", enHint);
            }
            finally
            {
                McpEditorLanguage.SetOverride(null);
            }
        }

        [Test]
        public void LogAndConsoleBuffers_RecordAndClearEntries()
        {
            long before = McpLog.Sequence;
            McpLog.Info("test", "hello info");
            McpLog.Warn("test", "hello warn");
            McpLog.Error("test", "hello error");
            Assert.Greater(McpLog.Sequence, before);
            List<McpLogEntry> recent = McpLog.Snapshot(10);
            Assert.IsTrue(recent.Any(e => e.Message == "hello error" && e.Level == "ERROR"));
            Assert.IsFalse(string.IsNullOrEmpty(recent.Last().ToDisplayString()));
            McpLog.Add("INFO", "tool", "custom entry", "manage_editor", 12, "ok");
            Assert.IsTrue(McpLog.Snapshot(5).Any(e => e.Method == "manage_editor" && e.DurationMs == 12));
            McpLog.Clear();
            Assert.AreEqual(0, McpLog.Snapshot(10).Count);

            McpConsoleBuffer.Initialize();
            McpConsoleBuffer.Clear();
            Debug.Log("mcp-console-buffer-test-1");
            Debug.Log("mcp-console-buffer-test-1");
            Debug.LogWarning("mcp-console-buffer-test-warning");
            List<McpConsoleEntry> entries = McpConsoleBuffer.Query(0, null, true);
            Assert.IsTrue(entries.Any(e => e.Message == "mcp-console-buffer-test-warning" && e.Type == "Warning"));
            McpConsoleEntry merged = entries.Last(e => e.Message == "mcp-console-buffer-test-1");
            Assert.GreaterOrEqual(merged.Count, 2);
            List<McpConsoleEntry> errorsOnly = McpConsoleBuffer.Query(0, new[] { "Error" }, false);
            Assert.IsFalse(errorsOnly.Any(e => e.Message == "mcp-console-buffer-test-1"));
            McpConsoleBuffer.Clear();
            Assert.AreEqual(0, McpConsoleBuffer.Query(0, null, false).Count);
        }

        [Test]
        public void SettingsAndCompat_ExposeStableIdentityAndRuntime()
        {
            var settings = new McpServerSettings();
            string key = McpServerSettings.ProjectKey;
            Assert.AreEqual(16, key.Length);
            Assert.IsTrue(Regex.IsMatch(key, "^[0-9a-f]{16}$"));
            Assert.AreEqual(8765, settings.Port);
            Assert.AreEqual(8765, McpServerSettings.DefaultPort);
            Assert.AreEqual(8799, McpServerSettings.MaxPort);

            string token1 = McpServerSettings.GenerateToken();
            string token2 = McpServerSettings.GenerateToken();
            Assert.AreEqual(32, token1.Length);
            Assert.IsTrue(Regex.IsMatch(token1, "^[0-9a-f]{32}$"));
            Assert.AreNotEqual(token1, token2);

            var normalize = new McpServerSettings { Port = 80, DisabledTools = null, DisabledGroups = null, RelayPath = null };
            normalize.Normalize();
            Assert.AreEqual(8765, normalize.Port);
            Assert.IsNotNull(normalize.DisabledTools);
            Assert.IsNotNull(normalize.DisabledGroups);
            Assert.AreEqual(string.Empty, normalize.RelayPath);
            normalize.Port = 70000;
            normalize.Normalize();
            Assert.AreEqual(8765, normalize.Port);

            Assert.AreEqual("0.2.0", McpCompat.PackageVersion);
            Assert.AreEqual(Application.unityVersion, McpCompat.UnityVersion);
            Assert.IsFalse(string.IsNullOrEmpty(McpCompat.RuntimeDescription));
            Assert.AreEqual(McpCompat.IsCoreClr ? "CoreCLR" : "Mono", McpCompat.RuntimeKind);
            Assert.IsFalse(McpCompat.IsPackageInstalled("com.unity.probuilder"));
            Assert.IsTrue(McpCompat.IsPackageInstalled("com.unity.test-framework"));

            GameObject go = new GameObject("McpObjectIdProbe");
            try
            {
                Assert.AreNotEqual(0, McpCompat.GetObjectId(go));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
