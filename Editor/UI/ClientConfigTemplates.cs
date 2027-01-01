using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Client configuration snippets for common MCP clients. All snippets target the local Streamable HTTP endpoint.</summary>
    public static class ClientConfigTemplates
    {
        public const int Trae = 0;
        public const int WorkBuddy = 1;
        public const int Cursor = 2;
        public const int ClaudeCode = 3;
        public const int Qoder = 4;
        public const int VsCode = 5;
        public const int GenericJson = 6;
        public const int ClaudeDesktopStdio = 7;

        public const string RelayPathPlaceholder = "<path-to-unity-mcp-relay>";
        public const string ProjectPathPlaceholder = "<project-path>";

        public static string[] Names
        {
            get
            {
                return new[]
                {
                    "Trae",
                    "WorkBuddy (CodeBuddy)",
                    "Cursor",
                    "Claude Code",
                    "Qoder",
                    "VS Code",
                    McpText.T("clients.genericName"),
                    "Claude Desktop (stdio)"
                };
            }
        }

        public static string GetPlatformKey(int index)
        {
            switch (index)
            {
                case Trae:
                    return "trae";
                case WorkBuddy:
                    return "workbuddy";
                case Cursor:
                    return "cursor";
                case ClaudeCode:
                    return "claude-code";
                case Qoder:
                    return "qoder";
                case VsCode:
                    return "vscode";
                case ClaudeDesktopStdio:
                    return "claude-desktop-stdio";
                default:
                    return "generic";
            }
        }

        public static string BuildEndpoint(int port)
        {
            return "http://127.0.0.1:" + port + "/mcp";
        }

        public static string BuildSseEndpoint(int port)
        {
            return "http://127.0.0.1:" + port + "/sse";
        }

        public static string GetFileHint(int index)
        {
            switch (index)
            {
                case Trae:
                    return McpText.T("hint.trae");
                case WorkBuddy:
                    return McpText.T("hint.workbuddy");
                case Cursor:
                    return McpText.T("hint.cursor");
                case ClaudeCode:
                    return McpText.T("hint.claudecode");
                case Qoder:
                    return McpText.T("hint.qoder");
                case VsCode:
                    return McpText.T("hint.vscode");
                case ClaudeDesktopStdio:
                    return McpText.T("hint.claudedesktopstdio");
                default:
                    return McpText.T("hint.generic");
            }
        }

        /// <summary>Project-relative config file path for the selected client (always uses '/' separators).</summary>
        public static string GetProjectConfigPath(int index)
        {
            switch (index)
            {
                case Trae:
                    return ".trae/mcp.json";
                case Cursor:
                    return ".cursor/mcp.json";
                case VsCode:
                    return ".vscode/mcp.json";
                case ClaudeDesktopStdio:
                    return null;
                default:
                    return ".mcp.json";
            }
        }

        public static bool SupportsProjectWrite(int index)
        {
            return !string.IsNullOrEmpty(GetProjectConfigPath(index));
        }

        public static string GetNote(int index, int port, string token)
        {
            string sse = BuildSseEndpoint(port);
            if (index == ClaudeDesktopStdio)
            {
                return McpText.T("note.claudedesktopstdio");
            }
            if (index == ClaudeCode)
            {
                string header = string.IsNullOrEmpty(token) ? string.Empty : " --header \"Authorization: Bearer " + token + "\"";
                string command = "claude mcp add --transport http unity --scope project " + BuildEndpoint(port) + header;
                return McpText.T("note.claudecode", command, sse);
            }
            if (index == VsCode)
            {
                return McpText.T("note.vscode", sse);
            }
            if (index == GenericJson)
            {
                return McpText.T("note.generic", sse);
            }
            return McpText.T("note.default", sse);
        }

        public static string BuildSnippet(int index, int port, string token)
        {
            return BuildSnippet(index, port, token, null, null);
        }

        public static string BuildSnippet(int index, int port, string token, string relayPath, string projectPath)
        {
            if (index == ClaudeDesktopStdio)
            {
                return BuildStdioConfig(port, token, relayPath, projectPath).ToString(Formatting.Indented);
            }
            return BuildFreshConfig(index, BuildEndpoint(port), BuildAuthHeader(token)).ToString(Formatting.Indented);
        }

        private static JObject BuildStdioConfig(int port, string token, string relayPath, string projectPath)
        {
            string command = string.IsNullOrEmpty(relayPath) || string.IsNullOrWhiteSpace(relayPath)
                ? RelayPathPlaceholder
                : relayPath.Trim();
            string project = string.IsNullOrEmpty(projectPath) || string.IsNullOrWhiteSpace(projectPath)
                ? ProjectPathPlaceholder
                : projectPath.Trim();
            var args = new JArray("--project", project, "--port", port.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(token))
            {
                args.Add("--token");
                args.Add(token);
            }
            return new JObject
            {
                ["mcpServers"] = new JObject
                {
                    ["unity"] = new JObject
                    {
                        ["command"] = command,
                        ["args"] = args
                    }
                }
            };
        }

        private static string BuildAuthHeader(string token)
        {
            return string.IsNullOrEmpty(token) ? null : "Bearer " + token;
        }

        private static JObject BuildServerEntry(int index, string endpoint, string auth)
        {
            var server = new JObject
            {
                ["url"] = endpoint
            };
            if (!string.IsNullOrEmpty(auth))
            {
                server["headers"] = new JObject
                {
                    ["Authorization"] = auth
                };
            }
            if (index == ClaudeCode || index == VsCode || index == Qoder)
            {
                server.AddFirst(new JProperty("type", "http"));
            }
            return server;
        }

        private static JObject BuildFreshConfig(int index, string endpoint, string auth)
        {
            string rootKey = index == VsCode ? "servers" : "mcpServers";
            return new JObject
            {
                [rootKey] = new JObject
                {
                    ["unity"] = BuildServerEntry(index, endpoint, auth)
                }
            };
        }

        /// <summary>Builds a fresh config document matching the selected client's schema.</summary>
        public static string BuildConfigJson(int index, int port, string token)
        {
            return BuildSnippet(index, port, token);
        }

        /// <summary>
        /// Merges the unity entry into an existing config document using the selected client's root key and entry schema.
        /// Other entries and root properties are preserved; invalid existing JSON is replaced by a fresh document.
        /// </summary>
        public static string BuildConfigJson(int index, int port, string token, string existingJson, out bool existingUnityEntry)
        {
            existingUnityEntry = false;
            if (index == ClaudeDesktopStdio)
            {
                return BuildSnippet(index, port, token);
            }
            string endpoint = BuildEndpoint(port);
            string auth = BuildAuthHeader(token);
            JObject root = ParseConfigObject(existingJson);
            if (root == null)
            {
                return BuildFreshConfig(index, endpoint, auth).ToString(Formatting.Indented);
            }
            string rootKey = index == VsCode ? "servers" : "mcpServers";
            JObject servers = root[rootKey] as JObject;
            if (servers == null)
            {
                servers = new JObject();
                root[rootKey] = servers;
            }
            existingUnityEntry = servers["unity"] != null;
            servers["unity"] = BuildServerEntry(index, endpoint, auth);
            return root.ToString(Formatting.Indented);
        }

        /// <summary>Parses an existing config document, tolerating UTF-8 BOM, comments and trailing commas (JSONC).</summary>
        private static JObject ParseConfigObject(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            try
            {
                return JObject.Parse(text);
            }
            catch
            {
                // Some clients (WorkBuddy / CodeBuddy) document JSONC config files.
            }
            try
            {
                string cleaned = RemoveTrailingCommas(StripJsonComments(text));
                return JObject.Parse(cleaned);
            }
            catch
            {
                return null;
            }
        }

        private static string StripJsonComments(string text)
        {
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1);
            }
            var sb = new StringBuilder(text.Length);
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (escape)
                    {
                        escape = false;
                    }
                    else if (c == '\\')
                    {
                        escape = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    sb.Append(c);
                    continue;
                }
                if (c == '/' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == '/')
                    {
                        i += 2;
                        while (i < text.Length && text[i] != '\n' && text[i] != '\r')
                        {
                            i++;
                        }
                        if (i < text.Length)
                        {
                            sb.Append(text[i]);
                        }
                        continue;
                    }
                    if (next == '*')
                    {
                        i += 2;
                        while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                        {
                            i++;
                        }
                        if (i + 1 < text.Length)
                        {
                            i++;
                            continue;
                        }
                        break;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string RemoveTrailingCommas(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (escape)
                    {
                        escape = false;
                    }
                    else if (c == '\\')
                    {
                        escape = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    sb.Append(c);
                    continue;
                }
                if (c == ',')
                {
                    int j = i + 1;
                    while (j < text.Length && char.IsWhiteSpace(text[j]))
                    {
                        j++;
                    }
                    if (j < text.Length && (text[j] == '}' || text[j] == ']'))
                    {
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        public static string BuildProjectMcpJson(int port, string token)
        {
            return BuildConfigJson(ClaudeCode, port, token);
        }

        public static string BuildProjectMcpJson(int port, string token, string existingJson, out bool existingHadUnityEntry)
        {
            return BuildConfigJson(ClaudeCode, port, token, existingJson, out existingHadUnityEntry);
        }
    }
}
