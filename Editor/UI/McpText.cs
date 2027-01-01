using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public enum McpLanguage
    {
        // Catalog entries are stored as { Chinese, English }; keep enum values aligned with the pair indexes.
        ChineseSimplified = 0,
        English = 1
    }

    /// <summary>Detects the Unity Editor UI language so the panel can follow it automatically.</summary>
    public static class McpEditorLanguage
    {
        private const string LocalePrefKey = "LocalizationDatabase_currentLocale";
        private static readonly object Sync = new object();
        private static McpLanguage? _override;
        private static McpLanguage _cached = McpLanguage.English;
        private static double _cachedAt = -1000.0;
        private static bool _hasCache;

        /// <summary>Current UI language; re-detected at most once per second.</summary>
        public static McpLanguage Current
        {
            get
            {
                McpLanguage overridden;
                if (TryGetOverride(out overridden))
                {
                    return overridden;
                }
                double now = GetNow();
                lock (Sync)
                {
                    if (!_hasCache || now < _cachedAt || now - _cachedAt >= 1.0)
                    {
                        _cached = Detect();
                        _cachedAt = now;
                        _hasCache = true;
                    }
                    return _cached;
                }
            }
        }

        public static bool IsChinese
        {
            get { return Current == McpLanguage.ChineseSimplified; }
        }

        public static string LanguageDisplayName
        {
            get
            {
                return Current == McpLanguage.ChineseSimplified
                    ? McpText.T("language.name.zh")
                    : McpText.T("language.name.en");
            }
        }

        /// <summary>Tests and tooling may pin a language; pass null to resume automatic detection.</summary>
        public static void SetOverride(McpLanguage? language)
        {
            lock (Sync)
            {
                _override = language;
                _hasCache = false;
            }
        }

        public static void InvalidateCache()
        {
            lock (Sync)
            {
                _hasCache = false;
            }
        }

        public static McpLanguage Detect()
        {
            McpLanguage overridden;
            if (TryGetOverride(out overridden))
            {
                return overridden;
            }
            SystemLanguage editorLanguage;
            if (TryGetEditorSystemLanguage(out editorLanguage) && editorLanguage != SystemLanguage.Unknown)
            {
                return Resolve(editorLanguage);
            }
            string locale = string.Empty;
            try
            {
                locale = EditorPrefs.GetString(LocalePrefKey, string.Empty);
            }
            catch
            {
                locale = string.Empty;
            }
            if (!string.IsNullOrEmpty(locale))
            {
                return ResolveLocale(locale);
            }
            return Resolve(Application.systemLanguage);
        }

        public static McpLanguage Resolve(SystemLanguage language)
        {
            switch (language)
            {
                case SystemLanguage.Chinese:
                case SystemLanguage.ChineseSimplified:
                case SystemLanguage.ChineseTraditional:
                    return McpLanguage.ChineseSimplified;
                default:
                    return McpLanguage.English;
            }
        }

        public static McpLanguage ResolveLocale(string locale)
        {
            if (string.IsNullOrEmpty(locale))
            {
                return McpLanguage.English;
            }
            string normalized = locale.Trim().Replace('_', '-').ToLowerInvariant();
            if (normalized == "zh" || normalized.StartsWith("zh-", StringComparison.Ordinal))
            {
                return McpLanguage.ChineseSimplified;
            }
            return McpLanguage.English;
        }

        /// <summary>Reads UnityEditor.LocalizationDatabase.currentEditorLanguage (internal API) via reflection.</summary>
        public static bool TryGetEditorSystemLanguage(out SystemLanguage language)
        {
            language = SystemLanguage.Unknown;
            string[] typeNames =
            {
                "UnityEditor.LocalizationDatabase, UnityEditor",
                "UnityEditor.LocalizationDatabase, UnityEditor.CoreModule"
            };
            for (int i = 0; i < typeNames.Length; i++)
            {
                try
                {
                    Type type = Type.GetType(typeNames[i], false);
                    if (type == null)
                    {
                        continue;
                    }
                    PropertyInfo property = type.GetProperty("currentEditorLanguage", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (property == null || !property.CanRead)
                    {
                        continue;
                    }
                    object value = property.GetValue(null, null);
                    if (value is SystemLanguage)
                    {
                        language = (SystemLanguage)value;
                        return true;
                    }
                    if (value != null)
                    {
                        language = (SystemLanguage)Convert.ToInt32(value, CultureInfo.InvariantCulture);
                        return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        private static bool TryGetOverride(out McpLanguage language)
        {
            lock (Sync)
            {
                if (_override.HasValue)
                {
                    language = _override.Value;
                    return true;
                }
            }
            language = McpLanguage.English;
            return false;
        }

        private static double GetNow()
        {
            try
            {
                return EditorApplication.timeSinceStartup;
            }
            catch
            {
                return 0.0;
            }
        }
    }

    /// <summary>Bilingual UI text catalog. Current language follows the Unity Editor language.</summary>
    public static class McpText
    {
        private static readonly Regex PlaceholderPattern = new Regex(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);

        private static readonly Dictionary<string, string[]> Catalog = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "window.title", new[] { "Unity MCP", "Unity MCP" } },
            { "window.headerTitle", new[] { "Unity MCP 服务器", "Unity MCP Server" } },
            { "host.notInitialized", new[] { "Unity MCP 服务器宿主尚未初始化。", "Unity MCP server host is not initialized." } },

            { "tab.server", new[] { "服务器", "Server" } },
            { "tab.clients", new[] { "客户端", "Clients" } },
            { "tab.connections", new[] { "连接", "Connections" } },
            { "tab.tools", new[] { "工具", "Tools" } },
            { "tab.logs", new[] { "日志", "Logs" } },
            { "tab.settings", new[] { "设置", "Settings" } },

            { "state.running", new[] { "运行中", "Running" } },
            { "state.stopped", new[] { "已停止", "Stopped" } },
            { "state.stopping", new[] { "正在停止…", "Stopping..." } },
            { "state.compiling", new[] { "编译中（请求暂停）", "Compiling (paused)" } },
            { "header.subtitle", new[] { "版本 {0} · Unity {1} · {2}", "Version {0} · Unity {1} · {2}" } },
            { "header.start", new[] { "启动", "Start" } },
            { "header.stop", new[] { "停止", "Stop" } },
            { "header.restart", new[] { "重启", "Restart" } },
            { "header.copy", new[] { "复制", "Copy" } },
            { "header.copiedUrl", new[] { "已复制地址：{0}", "Copied URL: {0}" } },
            { "header.notRunning", new[] { "服务器未运行。配置端口 {0}，启动后监听 http://127.0.0.1:{0}/mcp。", "Server is not running. Configured port {0}; when started it listens on http://127.0.0.1:{0}/mcp." } },
            { "header.resumePending", new[] { "重载前服务器运行在端口 {0}，重载完成后会自动恢复。", "The server was running on port {0} before reload and will be restored automatically." } },
            { "header.compilePaused", new[] { "Unity Editor 正在编译脚本，期间请求返回 503，编译完成后自动恢复。", "Unity Editor is compiling scripts. Requests return 503 until compilation finishes." } },

            { "server.control.title", new[] { "服务控制", "Server Control" } },
            { "server.autoStart", new[] { "打开编辑器时自动启动", "Auto-start when the editor loads" } },
            { "server.port", new[] { "端口", "Port" } },
            { "server.port.apply", new[] { "应用", "Apply" } },
            { "server.port.hint", new[] { "端口范围 1024–65535；首选端口被占用时依次尝试到 {0}。", "Port range 1024-65535. If the preferred port is busy, subsequent ports up to {0} are tried." } },
            { "server.port.invalid", new[] { "端口必须是 1024–65535 之间的整数。", "Port must be an integer between 1024 and 65535." } },
            { "server.port.saved", new[] { "端口已保存为 {0}。", "Port saved: {0}." } },
            { "server.port.savedRunning", new[] { "端口已保存为 {0}，当前仍运行在 {1}；重启后生效。", "Port saved as {0}; currently still running on {1}. Restart to apply." } },
            { "server.port.occupiedNote", new[] { "配置端口 {0} 被占用，实际使用 {1}。", "Configured port {0} was busy; actually using {1}." } },
            { "server.port.started", new[] { "已启动，端口 {0}。", "Started on port {0}." } },
            { "server.port.startedFallback", new[] { "端口 {0} 被占用，已自动改用 {1} 并保存为首选端口。", "Port {0} was busy; started on {1} and saved it as the preferred port." } },
            { "server.port.stopped", new[] { "已停止。", "Stopped." } },
            { "server.port.restarted", new[] { "已重启，端口 {0}。", "Restarted on port {0}." } },
            { "server.port.restartedFallback", new[] { "已重启；端口 {0} 被占用，已自动改用 {1} 并保存为首选端口。", "Restarted; port {0} was busy so {1} was used and saved as the preferred port." } },
            { "server.start.failed", new[] { "启动失败：{0}", "Failed to start: {0}" } },
            { "server.stop.failed", new[] { "停止失败：{0}", "Failed to stop: {0}" } },
            { "server.restart.failed", new[] { "重启失败：{0}", "Failed to restart: {0}" } },

            { "server.selfTest.title", new[] { "链路自检", "Connection Self-test" } },
            { "server.selfTest.desc", new[] { "通过本机回环发送 initialize 与 ping，验证当前端口与协议链路（开启 Token 校验时同时验证 Token）。", "Sends initialize and ping over loopback to verify the current port and protocol path (also verifies the token when token auth is enabled)." } },
            { "server.selfTest.button", new[] { "运行自检（initialize + ping）", "Run self-test (initialize + ping)" } },
            { "server.selfTest.running", new[] { "自检中…", "Running self-test..." } },
            { "server.selfTest.idle", new[] { "尚未运行自检。", "Self-test has not run yet." } },
            { "selfTest.failed", new[] { "自检失败：{0}", "Self-test failed: {0}" } },
            { "selfTest.failedInitHttp", new[] { "自检失败：initialize 返回 HTTP {0} {1}", "Self-test failed: initialize returned HTTP {0} {1}" } },
            { "selfTest.failedProtocol", new[] { "自检失败：initialize 响应缺少 protocolVersion（{0}）", "Self-test failed: initialize response is missing protocolVersion ({0})" } },
            { "selfTest.failedSession", new[] { "自检失败：initialize 响应缺少 Mcp-Session-Id", "Self-test failed: initialize response is missing Mcp-Session-Id" } },
            { "selfTest.failedPing", new[] { "自检失败：ping {0}", "Self-test failed: ping {0}" } },
            { "selfTest.failedPingHttp", new[] { "自检失败：ping 返回 HTTP {0} {1}", "Self-test failed: ping returned HTTP {0} {1}" } },
            { "selfTest.passed", new[] { "自检通过：initialize 成功（协议 {0}），ping 成功。", "Self-test passed: initialize OK (protocol {0}), ping OK." } },
            { "selfTest.timeout", new[] { "请求超时", "Request timed out" } },

            { "server.token.title", new[] { "访问 Token", "Access Token" } },
            { "server.token.require", new[] { "要求 Authorization（Bearer Token 或路径 Token）", "Require Authorization (Bearer token or path token)" } },
            { "server.token.descOptional", new[] { "当前不强制鉴权，客户端可不带 Authorization 直接连接；开启开关后，客户端需携带 Authorization: Bearer <token> 或使用 /mcp/{token} 路径。Token 仅保存在本机，不写入日志或发现文件。", "Authorization is optional; clients can connect without it. When enabled, clients must send Authorization: Bearer <token> or use the /mcp/{token} path. The token is stored locally and never written to logs or the discovery file." } },
            { "server.token.descRequired", new[] { "当前要求鉴权，客户端需携带 Authorization: Bearer <token> 或使用 /mcp/{token} 路径。Token 仅保存在本机，不写入日志或发现文件。", "Authorization is required; clients must send Authorization: Bearer <token> or use the /mcp/{token} path. The token is stored locally and never written to logs or the discovery file." } },
            { "server.token.requireEnabled", new[] { "已开启 Token 校验；未携带或携带错误 Token 的请求将返回 401。", "Token auth enabled; requests without a valid token now return 401." } },
            { "server.token.requireDisabled", new[] { "已关闭强制鉴权；客户端可不带 Authorization 连接。", "Forced auth disabled; clients can connect without an Authorization header." } },
            { "server.token.show", new[] { "显示", "Show" } },
            { "server.token.hide", new[] { "隐藏", "Hide" } },
            { "server.token.copy", new[] { "复制", "Copy" } },
            { "server.token.regenerate", new[] { "重新生成", "Regenerate" } },
            { "server.token.empty", new[] { "（空）", "(empty)" } },
            { "server.token.copied", new[] { "Token 已复制到剪贴板。", "Token copied to clipboard." } },
            { "server.token.regenerated", new[] { "Token 已重新生成；已开启 Token 校验的客户端需更新配置。", "Token regenerated. Clients with token auth enabled must be updated." } },
            { "dialog.regenerate.title", new[] { "重新生成 Token", "Regenerate Token" } },
            { "dialog.regenerate.body", new[] { "重新生成后，旧 Token 立即失效，已开启 Token 校验的客户端需更新 Authorization 头或路径 Token。是否继续？", "The old token stops working immediately; clients with token auth enabled must update the Authorization header or path token. Continue?" } },
            { "dialog.regenerate.confirm", new[] { "重新生成", "Regenerate" } },
            { "dialog.cancel", new[] { "取消", "Cancel" } },
            { "dialog.write", new[] { "写入", "Write" } },

            { "server.info.title", new[] { "运行信息", "Runtime Details" } },
            { "info.state", new[] { "状态", "State" } },
            { "info.pid", new[] { "进程 PID", "Process ID" } },
            { "info.unity", new[] { "Unity 版本", "Unity Version" } },
            { "info.runtime", new[] { "运行时", "Runtime" } },
            { "info.sessions", new[] { "活跃会话", "Active Sessions" } },
            { "info.protocols", new[] { "Streamable 协议版本", "Streamable Protocol Versions" } },
            { "info.sseProtocol", new[] { "SSE 协议版本", "SSE Protocol Version" } },
            { "info.discovery", new[] { "发现文件", "Discovery File" } },
            { "info.lastError", new[] { "最近错误", "Last Error" } },
            { "info.stopReason", new[] { "上次停止原因", "Last Stop Reason" } },
            { "info.auth", new[] { "Token 校验", "Token Auth" } },
            { "info.authRequired", new[] { "要求", "Required" } },
            { "info.authOptional", new[] { "不要求", "Optional" } },
            { "info.pendingResume", new[] { "待恢复端口", "Pending Resume Port" } },
            { "info.none", new[] { "无", "None" } },
            { "info.notRunning", new[] { "未运行", "Not running" } },
            { "info.copy", new[] { "复制", "Copy" } },
            { "stopReason.user", new[] { "手动停止", "Stopped by user" } },
            { "stopReason.reload", new[] { "脚本重载（等待恢复）", "Assembly reload (resume pending)" } },
            { "stopReason.quit", new[] { "编辑器退出", "Editor quitting" } },
            { "stopReason.error", new[] { "启动失败", "Start failed" } },
            { "stopReason.none", new[] { "—", "—" } },

            { "clients.title", new[] { "客户端配置", "Client Configuration" } },
            { "clients.client", new[] { "客户端", "Client" } },
            { "clients.copy", new[] { "复制配置", "Copy JSON" } },
            { "clients.write", new[] { "写入 {0}", "Write to {0}" } },
            { "clients.copied", new[] { "配置片段已复制；如包含 Token 请勿公开分享。", "Configuration copied; do not share it publicly if it contains a token." } },
            { "clients.dialog.overwriteUnity", new[] { "{0} 已存在，并且包含 unity 条目。写入会覆盖该条目，是否继续？", "{0} already exists and contains a unity entry. Writing will replace that entry. Continue?" } },
            { "clients.dialog.mergeOther", new[] { "{0} 已存在。写入会保留其他条目，并新增或更新 unity 条目，是否继续？", "{0} already exists. Writing keeps other entries and adds or updates the unity entry. Continue?" } },
            { "clients.written", new[] { "已写入 {0}", "Written: {0}" } },
            { "clients.cancelled", new[] { "已取消写入 {0}", "Cancelled writing {0}" } },
            { "clients.writeFailed", new[] { "写入 {0} 失败：{1}", "Failed to write {0}: {1}" } },
            { "clients.notRunningNote", new[] { "服务器未运行，配置片段使用已保存端口 {0}。", "Server is not running; the snippet uses the saved port {0}." } },
            { "clients.genericName", new[] { "通用 JSON", "Generic JSON" } },
            { "hint.trae", new[] { "写入位置：项目根目录 .trae/mcp.json（mcpServers + url，开启 Token 校验时附加 headers，无 type 字段）；使用前需在 Trae「设置 → MCP」开启「项目级 MCP」并确认，也可在设置 → MCP 中添加并粘贴下方 JSON。", "Target: .trae/mcp.json in the project root (mcpServers + url, with headers when token auth is enabled, no type field). Enable \"Project MCP\" in Trae Settings -> MCP and confirm before use; alternatively paste the JSON below in Settings -> MCP." } },
            { "hint.workbuddy", new[] { "写入位置：项目根目录 .mcp.json（WorkBuddy / CodeBuddy Code 项目级配置，省略 type、由 url 推断 HTTP；用户级为 ~/.codebuddy/.mcp.json）；CodeBuddy IDE 使用 ~/.codebuddy/mcp.json 或 MCP 设置。", "Target: .mcp.json in the project root (project scope for WorkBuddy / CodeBuddy Code; type omitted so url infers HTTP; user scope is ~/.codebuddy/.mcp.json). CodeBuddy IDE uses ~/.codebuddy/mcp.json or its MCP settings." } },
            { "hint.cursor", new[] { "写入位置：项目根目录 .cursor/mcp.json（mcpServers + url，开启 Token 校验时附加 headers，无 type 字段）；也可使用全局 ~/.cursor/mcp.json。", "Target: .cursor/mcp.json in the project root (mcpServers + url, with headers when token auth is enabled, no type field); the global ~/.cursor/mcp.json also works." } },
            { "hint.claudecode", new[] { "写入位置：项目根目录 .mcp.json（mcpServers + type: http；首次使用需在 Claude Code 中批准项目级服务器）；也可使用下方 CLI 命令。", "Target: .mcp.json in the project root (mcpServers + type: http; approve the project-scoped server in Claude Code on first use); or use the CLI command below." } },
            { "hint.qoder", new[] { "写入位置：项目根目录 .mcp.json（mcpServers + type: http，需在 Qoder 中批准）；用户级为 ~/.qoder/settings.json（Qoder CN IDE 为 ~/.qoder-cn/mcp.json），也可在 Qoder「设置 → MCP 服务」中添加。", "Target: .mcp.json in the project root (mcpServers + type: http; the server needs approval in Qoder). User scope is ~/.qoder/settings.json (~/.qoder-cn/mcp.json for Qoder CN IDE), or add it in Qoder Settings -> MCP." } },
            { "hint.vscode", new[] { "写入位置：项目根目录 .vscode/mcp.json（顶层键为 servers，条目包含 type: http）；新版 Copilot harness 的工作区配置使用根目录 .mcp.json（顶层键改为 mcpServers）。", "Target: .vscode/mcp.json in the project root (top-level key is servers; the entry includes type: http). The newer Copilot harness uses .mcp.json in the project root (top-level key mcpServers)." } },
            { "hint.generic", new[] { "通用 mcpServers 格式：适用于支持 url 的 Streamable HTTP 客户端（开启 Token 校验时附带 headers）。", "Generic mcpServers format for Streamable HTTP clients that support url (with headers when token auth is enabled)." } },
            { "hint.claudedesktopstdio", new[] { "仅支持 stdio 的客户端通过中继接入：从 GitHub Release 下载对应平台的 UnityMcp-<版本>-relay-<平台> 附件，在设置页填写中继可执行文件路径并复制本片段。Claude Desktop 写入 claude_desktop_config.json（Windows：%APPDATA%\\Claude\\，macOS：~/Library/Application Support/Claude/），其他客户端按其 mcpServers 的 command/args 格式粘贴。中继按 --project 读取 Temp/unity-mcp.json 跟随实际端口，无需写入项目文件。", "For stdio-only clients: download the UnityMcp-<version>-relay-<platform> asset for your platform from GitHub Release, set the relay executable path on the Settings tab, then copy this snippet. Claude Desktop uses claude_desktop_config.json (Windows: %APPDATA%\\Claude\\, macOS: ~/Library/Application Support/Claude/); other clients paste command/args into their mcpServers format. The relay follows the live port via Temp/unity-mcp.json from --project, so nothing is written into the project." } },
            { "note.claudedesktopstdio", new[] { "中继参数：--project 指定工程路径以读取发现文件，--port 为发现文件缺失时的回退端口；开启 Token 校验时自动附加 --token。Editor 编译重载期间中继会重试请求，Editor 未启动时 initialize / tools/list 使用上次成功结果的缓存应答，tools/call 会重试后报错。", "Relay args: --project points at the project so the relay can read the discovery file; --port is the fallback when the discovery file is missing; --token is appended when token auth is enabled. The relay retries during editor compiles/reloads, answers initialize / tools/list from the last successful cached result while the editor is down, and retries tools/call before reporting an error." } },
            { "note.claudecode", new[] { "CLI 方式（--scope project 写入项目 .mcp.json）：{0}\n旧版 SSE 客户端回退地址：{1}", "CLI (--scope project writes the project .mcp.json): {0}\nLegacy SSE fallback URL: {1}" } },
            { "note.vscode", new[] { "VS Code 1.102+ 原生支持 Streamable HTTP；旧版本请使用 legacy SSE 地址：{0}", "VS Code 1.102+ supports Streamable HTTP natively; older versions can use the legacy SSE URL: {0}" } },
            { "note.generic", new[] { "仅支持旧版 HTTP+SSE 的客户端可使用：{0}（POST 到 /messages?sessionId=...，协议 2024-11-05）", "Clients that only support legacy HTTP+SSE can use: {0} (POST to /messages?sessionId=..., protocol 2024-11-05)" } },
            { "note.default", new[] { "若客户端仅支持旧版 SSE，可改用：{0}（仅当开启 Token 校验时需要 Authorization: Bearer 请求头）", "If the client only supports legacy SSE, use: {0} (the Authorization: Bearer header is only needed when token auth is enabled)" } },

            { "sessions.title", new[] { "连接与批准", "Connections & Approval" } },
            { "sessions.requireApproval", new[] { "新客户端首次连接需要手动批准", "Require manual approval for new client connections" } },
            { "sessions.requireApproval.desc", new[] { "开启后，新会话在面板中批准前只能执行 initialize 与 ping；拒绝会立即断开会话。", "When enabled, new sessions can only initialize and ping until approved here. Denying disconnects the session immediately." } },
            { "sessions.pending", new[] { "等待批准（{0}）", "Pending Approval ({0})" } },
            { "sessions.connected", new[] { "已连接（{0}）", "Connected ({0})" } },
            { "sessions.none", new[] { "暂无已连接的客户端会话。", "No connected client sessions." } },
            { "sessions.accept", new[] { "批准", "Accept" } },
            { "sessions.deny", new[] { "拒绝", "Deny" } },
            { "sessions.disconnect", new[] { "断开", "Disconnect" } },
            { "sessions.userAgent", new[] { "User-Agent：{0}", "User-Agent: {0}" } },
            { "sessions.noneValue", new[] { "（无）", "(none)" } },
            { "sessions.transport", new[] { "传输：{0} · 会话：{1} · 连接于 {2}", "Transport: {0} · Session: {1} · Connected {2}" } },
            { "sessions.detailLine1", new[] { "协议：{0} · 会话：{1}", "Protocol: {0} · Session: {1}" } },
            { "sessions.detailLine2", new[] { "连接于 {0} · 最近活动 {1} · 最近请求 {2}", "Connected {0} · Last activity {1} · Last request {2}" } },
            { "sessions.transport.streamable", new[] { "Streamable HTTP", "Streamable HTTP" } },
            { "sessions.transport.sse", new[] { "SSE（旧版）", "SSE (legacy)" } },
            { "sessions.unknownClient", new[] { "（未知客户端）", "(unknown client)" } },

            { "tools.title", new[] { "工具与分组", "Tools & Groups" } },
            { "tools.registryMissing", new[] { "工具注册表尚未初始化。", "Tool registry is not initialized." } },
            { "tools.search", new[] { "搜索工具", "Search tools" } },
            { "tools.clear", new[] { "清除", "Clear" } },
            { "tools.expandAll", new[] { "全部展开", "Expand All" } },
            { "tools.collapseAll", new[] { "全部折叠", "Collapse All" } },
            { "tools.summary", new[] { "已注册 {0} 个工具，当前对外暴露 {1} 个。", "{0} tools registered, {1} currently exposed." } },
            { "tools.groupSummary", new[] { "{0} 个工具，{1} 个可用", "{0} tools, {1} available" } },
            { "tools.alwaysOn", new[] { "常开", "always on" } },
            { "tools.disabledTag", new[] { "已禁用", "disabled" } },
            { "tools.noMatch", new[] { "没有匹配的工具。", "No tools match the current search." } },
            { "tools.groupEnabled", new[] { "分组 {0} 已启用。", "Group {0} enabled." } },
            { "tools.groupDisabled", new[] { "分组 {0} 已禁用。", "Group {0} disabled." } },
            { "tools.toolEnabled", new[] { "工具 {0} 已启用。", "Tool {0} enabled." } },
            { "tools.toolDisabled", new[] { "工具 {0} 已禁用。", "Tool {0} disabled." } },
            { "tools.available", new[] { "可用", "Available" } },
            { "tools.unavailable", new[] { "不可用：{0}", "Unavailable: {0}" } },
            { "tools.actions", new[] { "动作：{0}", "Actions: {0}" } },
            { "tools.assembly", new[] { "程序集：{0}", "Assembly: {0}" } },
            { "tools.assemblySource", new[] { "程序集：{0}（{1}）", "Assembly: {0} ({1})" } },
            { "tools.lastCall", new[] { "最近调用：{0}", "Last call: {0}" } },
            { "tools.neverCalled", new[] { "从未调用", "Never called" } },
            { "tools.lastCallOk", new[] { "{0}（成功）", "{0} (ok)" } },
            { "tools.lastCallFail", new[] { "{0}（失败）", "{0} (failed)" } },

            { "logs.title", new[] { "日志", "Logs" } },
            { "logs.search", new[] { "搜索日志", "Search logs" } },
            { "logs.onlyProblems", new[] { "只看警告与错误", "Warnings and errors only" } },
            { "logs.copy", new[] { "复制日志", "Copy Logs" } },
            { "logs.clear", new[] { "清空日志", "Clear Logs" } },
            { "logs.count", new[] { "显示 {0} / {1} 条（最多保留 {2} 条，最新在前）", "Showing {0} of {1} (up to {2} kept, newest first)" } },
            { "logs.empty", new[] { "暂无日志记录。", "No log entries." } },
            { "logs.noMatch", new[] { "没有匹配的日志。", "No log entries match the filter." } },

            { "settings.assetGen.title", new[] { "外部生成服务（asset_gen）", "External Generation Service (asset_gen)" } },
            { "settings.assetGen.desc", new[] { "配置 manage_asset_gen 使用的服务端点、模型与 API Key。配置保存在本机 EditorPrefs；API Key 不会写入日志，也不会在工具结果中回显。", "Configure the endpoint, model, and API key used by manage_asset_gen. Settings are stored in local EditorPrefs; the API key is never logged or echoed in tool results." } },
            { "settings.endpoint", new[] { "Endpoint", "Endpoint" } },
            { "settings.model", new[] { "Model", "Model" } },
            { "settings.apiKey", new[] { "API Key", "API Key" } },
            { "settings.apiKeyStatus", new[] { "API Key 状态：{0}", "API Key status: {0}" } },
            { "settings.apiKeyConfigured", new[] { "已配置（隐藏）", "Configured (hidden)" } },
            { "settings.apiKeyMissing", new[] { "未配置", "Not configured" } },
            { "settings.save", new[] { "保存配置", "Save" } },
            { "settings.clearKey", new[] { "清除密钥", "Clear Key" } },
            { "settings.reload", new[] { "重新读取", "Reload" } },
            { "settings.test", new[] { "连通性自检", "Test Connection" } },
            { "settings.saved", new[] { "配置已保存。", "Configuration saved." } },
            { "settings.keyCleared", new[] { "API Key 已清除。", "API key cleared." } },
            { "settings.reloaded", new[] { "已从设置重新读取。", "Reloaded from settings." } },
            { "settings.endpointInvalid", new[] { "Endpoint 必须是 http 或 https 的绝对地址。", "Endpoint must be an absolute http or https URL." } },
            { "settings.test.ok", new[] { "连通性自检通过：{0}", "Connection test passed: {0}" } },
            { "settings.test.failed", new[] { "连通性自检失败：{0}", "Connection test failed: {0}" } },
            { "settings.test.noInvoker", new[] { "连通性自检失败：ToolInvoker 未初始化。", "Connection test failed: ToolInvoker is not initialized." } },
            { "settings.test.noResult", new[] { "无结果", "No result" } },
            { "settings.language.title", new[] { "界面语言", "Interface Language" } },
            { "settings.language.desc", new[] { "界面语言自动跟随 Unity Editor 的语言设置（当前：{0}）。如需切换，请在 Unity 的 Preferences → Languages 中修改并重启编辑器。", "The interface follows the Unity Editor language automatically (current: {0}). To switch, change it in Unity Preferences -> Languages and restart the editor." } },
            { "settings.relay.title", new[] { "stdio 中继", "stdio Relay" } },
            { "settings.relay.desc", new[] { "仅支持 stdio 的客户端需要从 Release 下载中继可执行文件；这里填写的路径会用于「客户端 → Claude Desktop (stdio)」的配置片段。留空则显示占位符。", "stdio-only clients use the relay executable downloaded from Release; this path is inserted into the Client tab's Claude Desktop (stdio) snippet. Leave empty to show a placeholder." } },
            { "settings.relay.path", new[] { "中继可执行文件路径", "Relay Executable Path" } },
            { "settings.relay.saved", new[] { "中继路径已保存。", "Relay path saved." } },
            { "language.name.zh", new[] { "简体中文", "Chinese (Simplified)" } },
            { "language.name.en", new[] { "English", "English" } },
            { "common.copy", new[] { "复制", "Copy" } },
            { "common.copied", new[] { "已复制到剪贴板。", "Copied to clipboard." } }
        };

        public static string T(string key, params object[] args)
        {
            return Get(McpEditorLanguage.Current, key, args);
        }

        public static string Get(McpLanguage language, string key, params object[] args)
        {
            string[] pair;
            if (!Catalog.TryGetValue(key, out pair))
            {
                return key;
            }
            string template = pair[(int)language];
            if (args == null || args.Length == 0)
            {
                return template;
            }
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }

        public static IEnumerable<string> Keys
        {
            get { return Catalog.Keys; }
        }

        public static bool HasKey(string key)
        {
            return !string.IsNullOrEmpty(key) && Catalog.ContainsKey(key);
        }

        /// <summary>Returns placeholder indexes referenced by a template, used to validate translations.</summary>
        public static List<int> ExtractPlaceholders(string template)
        {
            var result = new List<int>();
            if (string.IsNullOrEmpty(template))
            {
                return result;
            }
            MatchCollection matches = PlaceholderPattern.Matches(template);
            for (int i = 0; i < matches.Count; i++)
            {
                int index;
                if (int.TryParse(matches[i].Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                {
                    result.Add(index);
                }
            }
            return result;
        }

        public static string GetRaw(McpLanguage language, string key)
        {
            string[] pair;
            if (!Catalog.TryGetValue(key, out pair))
            {
                return null;
            }
            return pair[(int)language];
        }
    }
}
