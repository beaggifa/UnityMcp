using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Tools/Unity MCP control panel: server status, clients, connections, tools, logs, settings.</summary>
    public sealed class McpWindow : EditorWindow
    {
        private const string WindowTitle = "Unity MCP";
        private const double RepaintInterval = 0.25;
        private const int TabServer = 0;
        private const int TabClients = 1;
        private const int TabConnections = 2;
        private const int TabTools = 3;
        private const int TabLogs = 4;
        private const int TabSettings = 5;
        private const int LogCapacity = 800;

        private static readonly string[] PreferredGroupOrder =
        {
            "core", "scripting_ext", "animation", "ui", "vfx", "profiling", "testing", "probuilder", "docs", "asset_gen", "engineering", "render"
        };

        private static readonly Color BadgeRunning = new Color(0.45f, 0.85f, 0.5f);
        private static readonly Color BadgePaused = new Color(0.95f, 0.78f, 0.35f);
        private static readonly Color BadgeStopped = new Color(0.7f, 0.7f, 0.7f);

        private int _activeTab;
        private Vector2 _scroll;
        private string _portInput = string.Empty;
        private bool _showToken;
        private int _clientIndex;
        private string _portMessage = string.Empty;
        private string _tokenMessage = string.Empty;
        private string _configMessage = string.Empty;
        private string _toolsMessage = string.Empty;
        private string _assetGenMessage = string.Empty;
        private string _assetGenEndpoint = string.Empty;
        private string _assetGenModel = string.Empty;
        private string _assetGenKey = string.Empty;
        private string _relayPath = string.Empty;
        private string _relayMessage = string.Empty;
        private string _headerMessage = string.Empty;
        private string _infoMessage = string.Empty;
        private string _toolSearch = string.Empty;
        private string _logSearch = string.Empty;
        private bool _logOnlyProblems;

        [NonSerialized] private Dictionary<string, bool> _groupFoldouts;
        [NonSerialized] private bool _hooksInstalled;
        [NonSerialized] private double _lastRepaint;
        [NonSerialized] private bool _selfTestRunning;
        [NonSerialized] private string _selfTestResult = string.Empty;
        [NonSerialized] private object _selfTestSync = new object();
        [NonSerialized] private List<McpLogEntry> _logCache;
        [NonSerialized] private long _logCacheSequence = -1;
        [NonSerialized] private List<McpSession> _sessionsCache;
        [NonSerialized] private Vector2 _logScroll;
        [NonSerialized] private GUIStyle _badgeStyle;
        [NonSerialized] private bool _hasLanguage;
        [NonSerialized] private McpLanguage _lastLanguage;

        [MenuItem("Tools/Unity MCP")]
        public static void Open()
        {
            McpWindow window = GetWindow<McpWindow>();
            window.titleContent = new GUIContent(McpText.T("window.title"));
            window.minSize = new Vector2(680f, 540f);
            window.Show();
        }

        private void OnEnable()
        {
            EnsureRuntimeState();
            McpEditorLanguage.InvalidateCache();
            ApplyLanguage(true);
            McpServerHost host = McpServerHost.EnsureInitialized();
            if (host != null)
            {
                _portInput = host.Settings.Port.ToString();
                LoadAssetGenDrafts(host);
                _relayPath = host.Settings.RelayPath ?? string.Empty;
            }
            if (string.IsNullOrEmpty(_portInput))
            {
                _portInput = McpServerSettings.DefaultPort.ToString();
            }
            if (!_hooksInstalled)
            {
                EditorApplication.update -= OnEditorUpdate;
                EditorApplication.update += OnEditorUpdate;
                _hooksInstalled = true;
            }
        }

        private void OnDisable()
        {
            if (_hooksInstalled)
            {
                EditorApplication.update -= OnEditorUpdate;
                _hooksInstalled = false;
            }
        }

        private void EnsureRuntimeState()
        {
            if (_groupFoldouts == null)
            {
                _groupFoldouts = new Dictionary<string, bool>(StringComparer.Ordinal);
            }
            if (_selfTestSync == null)
            {
                _selfTestSync = new object();
            }
            if (_toolSearch == null)
            {
                _toolSearch = string.Empty;
            }
            if (_logSearch == null)
            {
                _logSearch = string.Empty;
            }
        }

        private void OnEditorUpdate()
        {
            if (this == null)
            {
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastRepaint < RepaintInterval)
            {
                return;
            }
            _lastRepaint = now;
            Repaint();
        }

        private void OnGUI()
        {
            EnsureRuntimeState();
            ApplyLanguage(false);
            McpServerHost host = McpServerHost.Instance ?? McpServerHost.EnsureInitialized();
            if (host == null)
            {
                EditorGUILayout.HelpBox(McpText.T("host.notInitialized"), MessageType.Error);
                return;
            }
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawHeader(host);
            EditorGUILayout.Space(6f);
            DrawTabs(host);
            EditorGUILayout.EndScrollView();
        }

        private void ApplyLanguage(bool force)
        {
            McpLanguage language = McpEditorLanguage.Current;
            if (!force && _hasLanguage && language == _lastLanguage)
            {
                return;
            }
            _lastLanguage = language;
            _hasLanguage = true;
            titleContent = new GUIContent(McpText.T("window.title"));
        }

        private void DrawTabs(McpServerHost host)
        {
            string[] tabs =
            {
                McpText.T("tab.server"),
                McpText.T("tab.clients"),
                McpText.T("tab.connections"),
                McpText.T("tab.tools"),
                McpText.T("tab.logs"),
                McpText.T("tab.settings")
            };
            int newTab = GUILayout.Toolbar(_activeTab, tabs, GUILayout.Height(24f));
            if (newTab != _activeTab)
            {
                _activeTab = newTab;
                _scroll = Vector2.zero;
            }
            EditorGUILayout.Space(4f);
            switch (_activeTab)
            {
                case TabClients:
                    DrawClientsTab(host);
                    break;
                case TabConnections:
                    DrawConnectionsTab(host);
                    break;
                case TabTools:
                    DrawToolsTab(host);
                    break;
                case TabLogs:
                    DrawLogsTab();
                    break;
                case TabSettings:
                    DrawSettingsTab(host);
                    break;
                default:
                    DrawServerTab(host);
                    break;
            }
        }

        // ------------------------------------------------------------------ Header

        private void DrawHeader(McpServerHost host)
        {
            bool compiling = McpCompileTracker.IsCompiling;
            Color badgeColor;
            string stateText = GetStateLabel(host, compiling, out badgeColor);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(McpText.T("window.headerTitle"), EditorStyles.boldLabel, GUILayout.Width(160f));
            DrawStatusBadge(stateText, badgeColor);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(host.IsRunning || host.IsStopping || compiling))
            {
                if (GUILayout.Button(McpText.T("header.start"), GUILayout.Width(ButtonWidth(McpText.T("header.start")))))
                {
                    StartServer(host);
                }
            }
            using (new EditorGUI.DisabledScope(!host.IsRunning || host.IsStopping))
            {
                if (GUILayout.Button(McpText.T("header.stop"), GUILayout.Width(ButtonWidth(McpText.T("header.stop")))))
                {
                    StopServer(host);
                }
                if (GUILayout.Button(McpText.T("header.restart"), GUILayout.Width(ButtonWidth(McpText.T("header.restart")))))
                {
                    RestartServer(host);
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(McpText.T("header.subtitle", McpCompat.PackageVersion, Application.unityVersion, McpCompat.RuntimeKind), EditorStyles.miniLabel);
            EditorGUILayout.Space(2f);
            if (host.IsRunning)
            {
                DrawEndpointRow("Streamable HTTP", ClientConfigTemplates.BuildEndpoint(host.Port));
                DrawEndpointRow("Legacy SSE", ClientConfigTemplates.BuildSseEndpoint(host.Port));
            }
            else
            {
                EditorGUILayout.LabelField(McpText.T("header.notRunning", host.Settings.Port), EditorStyles.wordWrappedMiniLabel);
                int pendingPort = host.PendingResumePort;
                if (pendingPort > 0)
                {
                    EditorGUILayout.HelpBox(McpText.T("header.resumePending", pendingPort), MessageType.Info);
                }
            }
            if (compiling && host.IsRunning)
            {
                EditorGUILayout.HelpBox(McpText.T("header.compilePaused"), MessageType.Info);
            }
            if (!string.IsNullOrEmpty(_headerMessage))
            {
                EditorGUILayout.LabelField(_headerMessage, EditorStyles.miniLabel);
            }
            EditorGUILayout.EndVertical();
        }

        private static string GetStateLabel(McpServerHost host, bool compiling, out Color badgeColor)
        {
            if (host.IsStopping)
            {
                badgeColor = BadgePaused;
                return McpText.T("state.stopping");
            }
            if (compiling && host.IsRunning)
            {
                badgeColor = BadgePaused;
                return McpText.T("state.compiling");
            }
            if (host.IsRunning)
            {
                badgeColor = BadgeRunning;
                return McpText.T("state.running");
            }
            badgeColor = BadgeStopped;
            return McpText.T("state.stopped");
        }

        private void DrawStatusBadge(string text, Color tint)
        {
            if (_badgeStyle == null)
            {
                _badgeStyle = new GUIStyle(EditorStyles.helpBox)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    padding = new RectOffset(8, 8, 3, 3)
                };
                _badgeStyle.normal.textColor = EditorGUIUtility.isProSkin ? new Color(0.96f, 0.96f, 0.96f) : new Color(0.08f, 0.08f, 0.08f);
            }
            Color previous = GUI.backgroundColor;
            GUI.backgroundColor = tint;
            GUILayout.Box(text, _badgeStyle, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUI.backgroundColor = previous;
        }

        private void DrawEndpointRow(string label, string url)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(110f));
            EditorGUILayout.SelectableLabel(url, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight), GUILayout.ExpandWidth(true));
            string copyLabel = McpText.T("header.copy");
            if (GUILayout.Button(copyLabel, GUILayout.Width(ButtonWidth(copyLabel))))
            {
                EditorGUIUtility.systemCopyBuffer = url;
                _headerMessage = McpText.T("header.copiedUrl", url);
            }
            EditorGUILayout.EndHorizontal();
        }

        private static float ButtonWidth(string text)
        {
            GUIStyle style = GUI.skin != null ? GUI.skin.button : EditorStyles.miniButton;
            float width = style.CalcSize(new GUIContent(text ?? string.Empty)).x + 20f;
            return Mathf.Max(60f, width);
        }

        // ------------------------------------------------------------------ Server tab

        private void DrawServerTab(McpServerHost host)
        {
            DrawServerControlCard(host);
            EditorGUILayout.Space(6f);
            DrawSelfTestCard(host);
            EditorGUILayout.Space(6f);
            DrawTokenCard(host);
            EditorGUILayout.Space(6f);
            DrawRuntimeInfoCard(host);
        }

        private void DrawServerControlCard(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("server.control.title"), EditorStyles.boldLabel);

            bool autoStart = EditorGUILayout.ToggleLeft(McpText.T("server.autoStart"), host.Settings.AutoStart);
            if (autoStart != host.Settings.AutoStart)
            {
                host.Settings.AutoStart = autoStart;
                host.SaveSettings();
                if (host.Settings.AutoStart && !host.IsRunning && !McpCompat.IsBatchMode && !McpCompileTracker.IsCompiling)
                {
                    StartServer(host);
                }
            }

            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(McpText.T("server.port"), GUILayout.Width(60f));
            _portInput = EditorGUILayout.TextField(_portInput, GUILayout.Width(80f));
            string applyLabel = McpText.T("server.port.apply");
            if (GUILayout.Button(applyLabel, GUILayout.Width(ButtonWidth(applyLabel))))
            {
                int parsed;
                if (!TryParsePort(_portInput, out parsed))
                {
                    _portMessage = McpText.T("server.port.invalid");
                }
                else
                {
                    host.Settings.Port = parsed;
                    host.SaveSettings();
                    _portMessage = host.IsRunning && host.Port != parsed
                        ? McpText.T("server.port.savedRunning", parsed, host.Port)
                        : McpText.T("server.port.saved", parsed);
                }
            }
            if (host.IsRunning && host.Port != host.Settings.Port)
            {
                EditorGUILayout.LabelField(McpText.T("server.port.occupiedNote", host.Settings.Port, host.Port), EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(McpText.T("server.port.hint", McpServerSettings.MaxPort), EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(_portMessage))
            {
                EditorGUILayout.HelpBox(_portMessage, MessageType.None);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawSelfTestCard(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("server.selfTest.title"), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(McpText.T("server.selfTest.desc"), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!host.IsRunning || host.IsStopping || _selfTestRunning || McpCompileTracker.IsCompiling))
            {
                string buttonLabel = McpText.T("server.selfTest.button");
                if (GUILayout.Button(buttonLabel, GUILayout.Width(ButtonWidth(buttonLabel))))
                {
                    StartSelfTest(host.Port, host.Settings.RequireAuth ? host.Settings.Token : null);
                }
            }
            EditorGUILayout.EndHorizontal();
            string selfTestText;
            lock (_selfTestSync)
            {
                selfTestText = _selfTestResult;
            }
            if (!string.IsNullOrEmpty(selfTestText))
            {
                EditorGUILayout.HelpBox(selfTestText, MessageType.None);
            }
            else
            {
                EditorGUILayout.LabelField(McpText.T("server.selfTest.idle"), EditorStyles.miniLabel);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawTokenCard(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("server.token.title"), EditorStyles.boldLabel);
            bool requireAuth = EditorGUILayout.ToggleLeft(McpText.T("server.token.require"), host.Settings.RequireAuth);
            if (requireAuth != host.Settings.RequireAuth)
            {
                host.SetRequireAuth(requireAuth);
                _tokenMessage = McpText.T(requireAuth ? "server.token.requireEnabled" : "server.token.requireDisabled");
            }
            EditorGUILayout.LabelField(McpText.T(requireAuth ? "server.token.descRequired" : "server.token.descOptional"), EditorStyles.wordWrappedMiniLabel);
            string token = host.Settings.Token ?? string.Empty;
            EditorGUILayout.BeginHorizontal();
            string displayToken = _showToken ? token : MaskToken(token);
            if (string.IsNullOrEmpty(displayToken))
            {
                displayToken = McpText.T("server.token.empty");
            }
            EditorGUILayout.SelectableLabel(displayToken, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight), GUILayout.ExpandWidth(true));
            string toggleLabel = _showToken ? McpText.T("server.token.hide") : McpText.T("server.token.show");
            if (GUILayout.Button(toggleLabel, GUILayout.Width(ButtonWidth(toggleLabel))))
            {
                _showToken = !_showToken;
            }
            string copyLabel = McpText.T("server.token.copy");
            if (GUILayout.Button(copyLabel, GUILayout.Width(ButtonWidth(copyLabel))))
            {
                EditorGUIUtility.systemCopyBuffer = token;
                _tokenMessage = McpText.T("server.token.copied");
            }
            string regenerateLabel = McpText.T("server.token.regenerate");
            if (GUILayout.Button(regenerateLabel, GUILayout.Width(ButtonWidth(regenerateLabel))))
            {
                if (EditorUtility.DisplayDialog(McpText.T("dialog.regenerate.title"),
                    McpText.T("dialog.regenerate.body"), McpText.T("dialog.regenerate.confirm"), McpText.T("dialog.cancel")))
                {
                    host.Settings.RegenerateToken();
                    _showToken = false;
                    _tokenMessage = McpText.T("server.token.regenerated");
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_tokenMessage))
            {
                EditorGUILayout.HelpBox(_tokenMessage, MessageType.None);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawRuntimeInfoCard(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("server.info.title"), EditorStyles.boldLabel);
            bool compiling = McpCompileTracker.IsCompiling;
            Color ignored;
            string stateText = GetStateLabel(host, compiling, out ignored);
            DrawInfoRow(McpText.T("info.state"), stateText);
            DrawInfoRow(McpText.T("info.pid"), GetProcessId().ToString());
            DrawInfoRow(McpText.T("info.unity"), Application.unityVersion);
            DrawInfoRow(McpText.T("info.runtime"), McpCompat.RuntimeKind + " (" + McpCompat.RuntimeDescription + ")");
            DrawInfoRow(McpText.T("info.sessions"), host.Sessions != null ? host.Sessions.Count.ToString() : "0");
            DrawInfoRow(McpText.T("info.protocols"), string.Join(", ", McpProtocol.SupportedVersions));
            DrawInfoRow(McpText.T("info.sseProtocol"), McpProtocol.LegacyVersion);
            DrawInfoRow(McpText.T("info.auth"), McpText.T(host.Settings.RequireAuth ? "info.authRequired" : "info.authOptional"));
            int pendingPort = host.PendingResumePort;
            if (pendingPort > 0)
            {
                DrawInfoRow(McpText.T("info.pendingResume"), pendingPort.ToString());
            }
            DrawInfoRow(McpText.T("info.stopReason"), GetStopReasonLabel(host.StopReason));
            DrawInfoRow(McpText.T("info.lastError"), string.IsNullOrEmpty(host.LastError) ? McpText.T("info.none") : host.LastError);
            if (!string.IsNullOrEmpty(host.LastError))
            {
                EditorGUILayout.HelpBox(host.LastError, MessageType.Error);
            }
            DrawInfoRow(McpText.T("info.discovery"), DiscoveryFile.FilePath, true);
            if (!string.IsNullOrEmpty(_infoMessage))
            {
                EditorGUILayout.LabelField(_infoMessage, EditorStyles.miniLabel);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawInfoRow(string label, string value, bool copyable = false)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(150f));
            string display = string.IsNullOrEmpty(value) ? "-" : value;
            EditorGUILayout.SelectableLabel(display, EditorStyles.label, GUILayout.Height(EditorGUIUtility.singleLineHeight), GUILayout.ExpandWidth(true));
            if (copyable)
            {
                string copyLabel = McpText.T("common.copy");
                if (GUILayout.Button(copyLabel, GUILayout.Width(ButtonWidth(copyLabel))))
                {
                    EditorGUIUtility.systemCopyBuffer = display;
                    _infoMessage = McpText.T("common.copied");
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private static string GetStopReasonLabel(McpStopReason reason)
        {
            switch (reason)
            {
                case McpStopReason.User:
                    return McpText.T("stopReason.user");
                case McpStopReason.Reload:
                    return McpText.T("stopReason.reload");
                case McpStopReason.Quit:
                    return McpText.T("stopReason.quit");
                case McpStopReason.Error:
                    return McpText.T("stopReason.error");
                default:
                    return McpText.T("stopReason.none");
            }
        }

        private static int GetProcessId()
        {
            try
            {
                return System.Diagnostics.Process.GetCurrentProcess().Id;
            }
            catch
            {
                return 0;
            }
        }

        private void StartServer(McpServerHost host)
        {
            int port;
            if (!TryReadPortOrDefault(host, out port))
            {
                return;
            }
            host.Settings.Port = port;
            host.SaveSettings();
            try
            {
                int bound = host.Start(port);
                if (bound != port)
                {
                    _portInput = bound.ToString();
                    _portMessage = McpText.T("server.port.startedFallback", port, bound);
                }
                else
                {
                    _portMessage = McpText.T("server.port.started", bound);
                }
            }
            catch (Exception ex)
            {
                _portMessage = McpText.T("server.start.failed", ex.Message);
            }
        }

        private void StopServer(McpServerHost host)
        {
            try
            {
                host.Stop();
                _portMessage = McpText.T("server.port.stopped");
            }
            catch (Exception ex)
            {
                _portMessage = McpText.T("server.stop.failed", ex.Message);
            }
        }

        private void RestartServer(McpServerHost host)
        {
            int port;
            if (!TryReadPortOrDefault(host, out port))
            {
                return;
            }
            host.Settings.Port = port;
            host.SaveSettings();
            try
            {
                int bound = host.Restart(port);
                if (bound != port)
                {
                    _portInput = bound.ToString();
                    _portMessage = McpText.T("server.port.restartedFallback", port, bound);
                }
                else
                {
                    _portMessage = McpText.T("server.port.restarted", bound);
                }
            }
            catch (Exception ex)
            {
                _portMessage = McpText.T("server.restart.failed", ex.Message);
            }
        }

        private bool TryReadPortOrDefault(McpServerHost host, out int port)
        {
            if (string.IsNullOrWhiteSpace(_portInput))
            {
                port = host.Settings.Port;
                return true;
            }
            if (!TryParsePort(_portInput, out port))
            {
                _portMessage = McpText.T("server.port.invalid");
                return false;
            }
            return true;
        }

        private static bool TryParsePort(string text, out int port)
        {
            port = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            if (!int.TryParse(text.Trim(), out port))
            {
                return false;
            }
            return port >= 1024 && port <= 65535;
        }

        private static string MaskToken(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return string.Empty;
            }
            return new string('*', Math.Min(32, token.Length));
        }

        private void StartSelfTest(int port, string token)
        {
            McpLanguage language = McpEditorLanguage.Current;
            object sync = _selfTestSync;
            lock (sync)
            {
                _selfTestRunning = true;
                _selfTestResult = McpText.Get(language, "server.selfTest.running");
            }
            string tokenCopy = token ?? string.Empty;
            Task.Run(delegate
            {
                string result = RunSelfTest(port, tokenCopy, language);
                lock (sync)
                {
                    _selfTestRunning = false;
                    _selfTestResult = result;
                }
            });
        }

        private static string RunSelfTest(int port, string token, McpLanguage language)
        {
            string baseUrl = "http://127.0.0.1:" + port;
            try
            {
                using (var handler = new HttpClientHandler { UseProxy = false })
                using (var client = new HttpClient(handler))
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    client.Timeout = TimeSpan.FromSeconds(10);
                    string initBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + McpProtocol.LatestVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"unity-mcp-panel-self-test\",\"version\":\"" + McpCompat.PackageVersion + "\"}}}";
                    int status;
                    string sessionId;
                    string body;
                    string error = SendJson(client, "POST", baseUrl + "/mcp", token, initBody, null, null, cts.Token, language, out status, out sessionId, out body);
                    if (error != null)
                    {
                        return McpText.Get(language, "selfTest.failed", error);
                    }
                    if (status != 200)
                    {
                        return McpText.Get(language, "selfTest.failedInitHttp", status, Truncate(body, 160));
                    }
                    string protocol = null;
                    try
                    {
                        JObject parsed = JObject.Parse(body);
                        JObject result = parsed["result"] as JObject;
                        protocol = result != null ? result.Value<string>("protocolVersion") : null;
                    }
                    catch
                    {
                        protocol = null;
                    }
                    if (string.IsNullOrEmpty(protocol))
                    {
                        return McpText.Get(language, "selfTest.failedProtocol", Truncate(body, 160));
                    }
                    if (string.IsNullOrEmpty(sessionId))
                    {
                        return McpText.Get(language, "selfTest.failedSession");
                    }
                    try
                    {
                        string initNotification = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";
                        int noteStatus;
                        string ignoredSession;
                        string noteBody;
                        SendJson(client, "POST", baseUrl + "/mcp", token, initNotification, sessionId, protocol, cts.Token, language, out noteStatus, out ignoredSession, out noteBody);

                        string pingBody = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}";
                        int pingStatus;
                        string pingSession;
                        string pingResponse;
                        string pingError = SendJson(client, "POST", baseUrl + "/mcp", token, pingBody, sessionId, protocol, cts.Token, language, out pingStatus, out pingSession, out pingResponse);
                        if (pingError != null)
                        {
                            return McpText.Get(language, "selfTest.failedPing", pingError);
                        }
                        if (pingStatus != 200 || pingResponse == null || pingResponse.IndexOf("\"result\"", StringComparison.Ordinal) < 0)
                        {
                            return McpText.Get(language, "selfTest.failedPingHttp", pingStatus, Truncate(pingResponse, 160));
                        }
                        return McpText.Get(language, "selfTest.passed", protocol);
                    }
                    finally
                    {
                        int statusCode;
                        string ignored1;
                        string ignored2;
                        try
                        {
                            using (var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                            {
                                SendJson(client, "DELETE", baseUrl + "/mcp", token, null, sessionId, protocol, cleanupCts.Token, language, out statusCode, out ignored1, out ignored2);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                return McpText.Get(language, "selfTest.failed", ex.Message);
            }
        }

        private static string SendJson(HttpClient client, string method, string url, string token, string jsonBody, string sessionId, string protocolVersion, CancellationToken cancellationToken, McpLanguage language, out int status, out string responseSessionId, out string responseBody)
        {
            status = 0;
            responseSessionId = null;
            responseBody = null;
            try
            {
                using (var request = new HttpRequestMessage(new HttpMethod(method), url))
                {
                    if (!string.IsNullOrEmpty(token))
                    {
                        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    }
                    request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                    if (!string.IsNullOrEmpty(sessionId))
                    {
                        request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
                    }
                    if (!string.IsNullOrEmpty(protocolVersion))
                    {
                        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);
                    }
                    if (jsonBody != null)
                    {
                        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    }
                    using (HttpResponseMessage response = client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).GetAwaiter().GetResult())
                    {
                        status = (int)response.StatusCode;
                        IEnumerable<string> values;
                        if (response.Headers.TryGetValues("Mcp-Session-Id", out values))
                        {
                            foreach (string value in values)
                            {
                                responseSessionId = value;
                                break;
                            }
                        }
                        if (response.Content != null)
                        {
                            responseBody = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        }
                        return null;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return McpText.Get(language, "selfTest.timeout");
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        // ------------------------------------------------------------------ Clients tab

        private void DrawClientsTab(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("clients.title"), EditorStyles.boldLabel);
            int port = host.IsRunning ? host.Port : host.Settings.Port;
            string token = host.Settings.Token ?? string.Empty;
            string authToken = host.Settings.RequireAuth ? token : null;
            string[] names = ClientConfigTemplates.Names;
            int newIndex = EditorGUILayout.Popup(McpText.T("clients.client"), _clientIndex, names);
            if (newIndex != _clientIndex)
            {
                _clientIndex = newIndex;
                _configMessage = string.Empty;
            }
            EditorGUILayout.Space(2f);
            EditorGUILayout.HelpBox(ClientConfigTemplates.GetFileHint(_clientIndex) + "\n" + ClientConfigTemplates.GetNote(_clientIndex, port, authToken), MessageType.None);
            if (!host.IsRunning)
            {
                EditorGUILayout.LabelField(McpText.T("clients.notRunningNote", port), EditorStyles.wordWrappedMiniLabel);
            }
            string snippet = ClientConfigTemplates.BuildSnippet(_clientIndex, port, authToken, host.Settings.RelayPath, GetProjectRoot());
            EditorGUILayout.SelectableLabel(snippet, EditorStyles.textArea, GUILayout.Height(GetSnippetHeight(snippet)));
            EditorGUILayout.BeginHorizontal();
            string copyLabel = McpText.T("clients.copy");
            if (GUILayout.Button(copyLabel, GUILayout.Width(ButtonWidth(copyLabel))))
            {
                EditorGUIUtility.systemCopyBuffer = snippet;
                _configMessage = McpText.T("clients.copied");
            }
            string targetRelativePath = ClientConfigTemplates.GetProjectConfigPath(_clientIndex);
            if (!string.IsNullOrEmpty(targetRelativePath))
            {
                string writeLabel = McpText.T("clients.write", targetRelativePath);
                if (GUILayout.Button(writeLabel, GUILayout.Width(ButtonWidth(writeLabel))))
                {
                    WriteProjectConfig(port, authToken, targetRelativePath);
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_configMessage))
            {
                EditorGUILayout.HelpBox(_configMessage, MessageType.None);
            }
            EditorGUILayout.EndVertical();
        }

        private static string GetProjectRoot()
        {
            try
            {
                return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            }
            catch
            {
                return null;
            }
        }

        private static float GetSnippetHeight(string snippet)
        {
            GUIStyle style = EditorStyles.textArea;
            int lineCount = 1;
            for (int i = 0; i < snippet.Length; i++)
            {
                if (snippet[i] == '\n')
                {
                    lineCount++;
                }
            }
            float lineHeight = style.lineHeight > 0f ? style.lineHeight : EditorGUIUtility.singleLineHeight;
            float width = Mathf.Max(200f, EditorGUIUtility.currentViewWidth - 80f);
            float contentHeight = Mathf.Max(lineCount * lineHeight, style.CalcHeight(new GUIContent(snippet), width));
            return contentHeight + lineHeight;
        }

        private void WriteProjectConfig(int port, string token, string relativePath)
        {
            try
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string path = Path.Combine(projectRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                string existing = File.Exists(path) ? File.ReadAllText(path) : null;
                bool existingUnity;
                string content = ClientConfigTemplates.BuildConfigJson(_clientIndex, port, token, existing, out existingUnity);
                if (File.Exists(path))
                {
                    string detail = existingUnity
                        ? McpText.T("clients.dialog.overwriteUnity", relativePath)
                        : McpText.T("clients.dialog.mergeOther", relativePath);
                    if (!EditorUtility.DisplayDialog(McpText.T("clients.write", relativePath), detail, McpText.T("dialog.write"), McpText.T("dialog.cancel")))
                    {
                        _configMessage = McpText.T("clients.cancelled", relativePath);
                        return;
                    }
                }
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                File.WriteAllText(path, content);
                _configMessage = McpText.T("clients.written", path);
            }
            catch (Exception ex)
            {
                _configMessage = McpText.T("clients.writeFailed", relativePath, ex.Message);
            }
        }

        // ------------------------------------------------------------------ Connections tab

        private void DrawConnectionsTab(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("sessions.title"), EditorStyles.boldLabel);
            bool requireApproval = EditorGUILayout.ToggleLeft(McpText.T("sessions.requireApproval"), host.Sessions.RequireApproval);
            if (requireApproval != host.Sessions.RequireApproval)
            {
                host.SetRequireApproval(requireApproval);
            }
            EditorGUILayout.LabelField(McpText.T("sessions.requireApproval.desc"), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndVertical();

            bool layoutPass = Event.current == null || Event.current.type == EventType.Layout;
            if (_sessionsCache == null || layoutPass)
            {
                _sessionsCache = host.Sessions.Snapshot();
            }
            List<McpSession> sessions = _sessionsCache;
            var pending = new List<McpSession>();
            var connected = new List<McpSession>();
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].Approved)
                {
                    connected.Add(sessions[i]);
                }
                else
                {
                    pending.Add(sessions[i]);
                }
            }
            if (pending.Count > 0)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.LabelField(McpText.T("sessions.pending", pending.Count), EditorStyles.boldLabel);
                for (int i = 0; i < pending.Count; i++)
                {
                    DrawPendingSession(host, pending[i]);
                }
            }
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField(McpText.T("sessions.connected", connected.Count), EditorStyles.boldLabel);
            if (connected.Count == 0)
            {
                EditorGUILayout.HelpBox(McpText.T("sessions.none"), MessageType.None);
            }
            for (int i = 0; i < connected.Count; i++)
            {
                DrawConnectedSession(host, connected[i]);
            }
        }

        private void DrawPendingSession(McpServerHost host, McpSession session)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(DescribeClient(session), EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
            string acceptLabel = McpText.T("sessions.accept");
            if (GUILayout.Button(acceptLabel, GUILayout.Width(ButtonWidth(acceptLabel))))
            {
                host.Sessions.Approve(session.Id);
            }
            string denyLabel = McpText.T("sessions.deny");
            if (GUILayout.Button(denyLabel, GUILayout.Width(ButtonWidth(denyLabel))))
            {
                host.Sessions.Deny(session.Id);
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(McpText.T("sessions.userAgent", string.IsNullOrEmpty(session.UserAgent) ? McpText.T("sessions.noneValue") : session.UserAgent), EditorStyles.wordWrappedMiniLabel);
            string transport = session.IsLegacy ? McpText.T("sessions.transport.sse") : McpText.T("sessions.transport.streamable");
            EditorGUILayout.LabelField(McpText.T("sessions.transport", transport, ShortId(session.Id), FormatLocal(session.CreatedUtc)), EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(2f);
        }

        private void DrawConnectedSession(McpServerHost host, McpSession session)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(DescribeClient(session), EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
            string disconnectLabel = McpText.T("sessions.disconnect");
            if (GUILayout.Button(disconnectLabel, GUILayout.Width(ButtonWidth(disconnectLabel))))
            {
                host.Sessions.Remove(session.Id);
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(McpText.T("sessions.userAgent", string.IsNullOrEmpty(session.UserAgent) ? McpText.T("sessions.noneValue") : session.UserAgent), EditorStyles.wordWrappedMiniLabel);
            string transport = session.IsLegacy ? McpText.T("sessions.transport.sse") : McpText.T("sessions.transport.streamable");
            string protocol = string.IsNullOrEmpty(session.ProtocolVersion) ? "-" : session.ProtocolVersion;
            EditorGUILayout.LabelField(McpText.T("sessions.detailLine1", protocol, ShortId(session.Id)) + " · " + transport, EditorStyles.miniLabel);
            string lastMethod = string.IsNullOrEmpty(session.LastMethod) ? "-" : session.LastMethod;
            EditorGUILayout.LabelField(McpText.T("sessions.detailLine2", FormatLocal(session.CreatedUtc), FormatLocal(session.LastActivityUtc), lastMethod), EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(2f);
        }

        private static string DescribeClient(McpSession session)
        {
            bool hasName = !string.IsNullOrEmpty(session.ClientName);
            string name = hasName ? session.ClientName : McpText.T("sessions.unknownClient");
            if (hasName && !string.IsNullOrEmpty(session.ClientVersion))
            {
                name += " " + session.ClientVersion;
            }
            return name;
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return "-";
            }
            return id.Length <= 8 ? id : id.Substring(0, 8);
        }

        private static string FormatLocal(DateTime utc)
        {
            if (utc == default(DateTime))
            {
                return "-";
            }
            return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        }

        // ------------------------------------------------------------------ Tools tab

        private void DrawToolsTab(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("tools.title"), EditorStyles.boldLabel);
            ToolRegistry registry = host.Registry;
            if (registry == null)
            {
                EditorGUILayout.HelpBox(McpText.T("tools.registryMissing"), MessageType.Warning);
                EditorGUILayout.EndVertical();
                return;
            }
            List<ToolDescriptor> all = new List<ToolDescriptor>(registry.All());
            List<string> groups = new List<string>(registry.GetGroups());
            groups.Sort(CompareGroups);
            int exposedCount = registry.GetExposedTools().Count;

            EditorGUILayout.BeginHorizontal();
            _toolSearch = EditorGUILayout.TextField(_toolSearch ?? string.Empty, GUILayout.ExpandWidth(true), GUILayout.Height(18f));
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_toolSearch)))
            {
                string clearLabel = McpText.T("tools.clear");
                if (GUILayout.Button(clearLabel, GUILayout.Width(ButtonWidth(clearLabel))))
                {
                    _toolSearch = string.Empty;
                    GUI.FocusControl(null);
                }
            }
            string expandLabel = McpText.T("tools.expandAll");
            if (GUILayout.Button(expandLabel, GUILayout.Width(ButtonWidth(expandLabel))))
            {
                SetAllFoldouts(groups, true);
            }
            string collapseLabel = McpText.T("tools.collapseAll");
            if (GUILayout.Button(collapseLabel, GUILayout.Width(ButtonWidth(collapseLabel))))
            {
                SetAllFoldouts(groups, false);
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(McpText.T("tools.summary", all.Count, exposedCount), EditorStyles.miniLabel);
            if (!string.IsNullOrEmpty(_toolsMessage))
            {
                EditorGUILayout.HelpBox(_toolsMessage, MessageType.None);
            }

            string filter = (_toolSearch ?? string.Empty).Trim();
            int visibleGroups = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                string group = groups[i];
                var fullGroupTools = new List<ToolDescriptor>();
                int groupExposed = 0;
                for (int j = 0; j < all.Count; j++)
                {
                    ToolDescriptor descriptor = all[j];
                    if (descriptor.Groups != null && Array.IndexOf(descriptor.Groups, group) >= 0)
                    {
                        fullGroupTools.Add(descriptor);
                        if (registry.IsEnabled(descriptor) && descriptor.GetAvailability().Available)
                        {
                            groupExposed++;
                        }
                    }
                }
                bool groupNameMatches = filter.Length > 0 && group.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
                var matchingTools = new List<ToolDescriptor>();
                for (int j = 0; j < fullGroupTools.Count; j++)
                {
                    ToolDescriptor descriptor = fullGroupTools[j];
                    if (filter.Length == 0 || groupNameMatches || MatchesTool(descriptor, filter))
                    {
                        matchingTools.Add(descriptor);
                    }
                }
                if (filter.Length > 0 && matchingTools.Count == 0)
                {
                    continue;
                }
                visibleGroups++;
                bool groupEnabled = registry.Settings.IsGroupEnabled(group);
                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(group == "core"))
                {
                    bool newGroupEnabled = EditorGUILayout.Toggle(groupEnabled, GUILayout.Width(18f));
                    if (newGroupEnabled != groupEnabled)
                    {
                        try
                        {
                            registry.SetGroupEnabled(group, newGroupEnabled);
                            _toolsMessage = newGroupEnabled
                                ? McpText.T("tools.groupEnabled", group)
                                : McpText.T("tools.groupDisabled", group);
                        }
                        catch (Exception ex)
                        {
                            _toolsMessage = ex.Message;
                        }
                    }
                }
                string summary = McpText.T("tools.groupSummary", fullGroupTools.Count, groupExposed);
                string tags = group == "core"
                    ? " · " + McpText.T("tools.alwaysOn")
                    : (groupEnabled ? string.Empty : " · " + McpText.T("tools.disabledTag"));
                bool savedExpanded;
                _groupFoldouts.TryGetValue(group, out savedExpanded);
                bool expanded = EditorGUILayout.Foldout(savedExpanded, group + "   " + summary + tags, true);
                if (filter.Length == 0)
                {
                    _groupFoldouts[group] = expanded;
                }
                EditorGUILayout.EndHorizontal();
                bool showTools = filter.Length > 0 ? true : expanded;
                if (!showTools)
                {
                    continue;
                }
                EditorGUI.indentLevel++;
                for (int j = 0; j < matchingTools.Count; j++)
                {
                    DrawToolRow(registry, matchingTools[j]);
                }
                EditorGUI.indentLevel--;
            }
            if (filter.Length > 0 && visibleGroups == 0)
            {
                EditorGUILayout.HelpBox(McpText.T("tools.noMatch"), MessageType.None);
            }
            EditorGUILayout.EndVertical();
        }

        private static bool MatchesTool(ToolDescriptor descriptor, string filter)
        {
            if (descriptor.Name != null && descriptor.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (descriptor.Description != null && descriptor.Description.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        private void SetAllFoldouts(List<string> groups, bool expanded)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                _groupFoldouts[groups[i]] = expanded;
            }
        }

        private void DrawToolRow(ToolRegistry registry, ToolDescriptor descriptor)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            bool enabled = registry.IsEnabled(descriptor);
            using (new EditorGUI.DisabledScope(descriptor.IsCustom))
            {
                bool newEnabled = EditorGUILayout.Toggle(enabled, GUILayout.Width(18f));
                if (newEnabled != enabled)
                {
                    try
                    {
                        registry.SetToolEnabled(descriptor.Name, newEnabled);
                        _toolsMessage = newEnabled
                            ? McpText.T("tools.toolEnabled", descriptor.Name)
                            : McpText.T("tools.toolDisabled", descriptor.Name);
                    }
                    catch (Exception ex)
                    {
                        _toolsMessage = ex.Message;
                    }
                }
            }
            EditorGUILayout.LabelField(descriptor.Name, EditorStyles.boldLabel, GUILayout.MinWidth(150f));
            GUILayout.FlexibleSpace();
            ToolAvailability availability = descriptor.GetAvailability();
            string stateText = availability.Available
                ? McpText.T("tools.available")
                : McpText.T("tools.unavailable", availability.Reason ?? "unknown");
            EditorGUILayout.LabelField(stateText, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            EditorGUILayout.EndHorizontal();
            EditorGUI.indentLevel++;
            string[] actions = descriptor.GetActions();
            if (actions.Length > 0)
            {
                EditorGUILayout.LabelField(McpText.T("tools.actions", string.Join(", ", actions)), EditorStyles.wordWrappedMiniLabel);
            }
            string assembly = string.IsNullOrEmpty(descriptor.AssemblyName) ? "-" : descriptor.AssemblyName;
            string assemblyLine = string.IsNullOrEmpty(descriptor.Source)
                ? McpText.T("tools.assembly", assembly)
                : McpText.T("tools.assemblySource", assembly, descriptor.Source);
            string lastCall = descriptor.LastCalledUtc == default(DateTime)
                ? McpText.T("tools.neverCalled")
                : (descriptor.LastCallSucceeded
                    ? McpText.T("tools.lastCallOk", FormatLocal(descriptor.LastCalledUtc))
                    : McpText.T("tools.lastCallFail", FormatLocal(descriptor.LastCalledUtc)));
            EditorGUILayout.LabelField(assemblyLine + "  ·  " + McpText.T("tools.lastCall", lastCall), EditorStyles.wordWrappedMiniLabel);
            EditorGUI.indentLevel--;
            EditorGUILayout.EndVertical();
        }

        private static int CompareGroups(string a, string b)
        {
            int ia = Array.IndexOf(PreferredGroupOrder, a);
            int ib = Array.IndexOf(PreferredGroupOrder, b);
            if (ia < 0)
            {
                ia = int.MaxValue;
            }
            if (ib < 0)
            {
                ib = int.MaxValue;
            }
            if (ia != ib)
            {
                return ia.CompareTo(ib);
            }
            return string.CompareOrdinal(a, b);
        }

        // ------------------------------------------------------------------ Logs tab

        private void DrawLogsTab()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("logs.title"), EditorStyles.boldLabel);
            if (_logCache == null)
            {
                _logCache = McpLog.Snapshot(200);
                _logCacheSequence = McpLog.Sequence;
            }
            EditorGUILayout.BeginHorizontal();
            _logSearch = EditorGUILayout.TextField(_logSearch ?? string.Empty, GUILayout.ExpandWidth(true), GUILayout.Height(18f));
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_logSearch)))
            {
                string clearLabel = McpText.T("tools.clear");
                if (GUILayout.Button(clearLabel, GUILayout.Width(ButtonWidth(clearLabel))))
                {
                    _logSearch = string.Empty;
                    GUI.FocusControl(null);
                }
            }
            _logOnlyProblems = EditorGUILayout.ToggleLeft(McpText.T("logs.onlyProblems"), _logOnlyProblems, GUILayout.ExpandWidth(false));
            string copyLabel = McpText.T("logs.copy");
            if (GUILayout.Button(copyLabel, GUILayout.Width(ButtonWidth(copyLabel))))
            {
                var sb = new StringBuilder();
                for (int i = 0; i < _logCache.Count; i++)
                {
                    sb.AppendLine(_logCache[i].ToDisplayString());
                }
                EditorGUIUtility.systemCopyBuffer = sb.ToString();
            }
            string clearLogsLabel = McpText.T("logs.clear");
            if (GUILayout.Button(clearLogsLabel, GUILayout.Width(ButtonWidth(clearLogsLabel))))
            {
                McpLog.Clear();
                _logCacheSequence = -1;
                _logCache = new List<McpLogEntry>();
            }
            EditorGUILayout.EndHorizontal();

            bool layoutPass = Event.current == null || Event.current.type == EventType.Layout;
            if (_logCache == null || layoutPass)
            {
                long sequence = McpLog.Sequence;
                if (_logCache == null || _logCacheSequence != sequence)
                {
                    _logCache = McpLog.Snapshot(200);
                    _logCacheSequence = sequence;
                }
            }
            string filter = (_logSearch ?? string.Empty).Trim();
            var filtered = new List<McpLogEntry>();
            for (int i = _logCache.Count - 1; i >= 0; i--)
            {
                McpLogEntry entry = _logCache[i];
                if (_logOnlyProblems && entry.Level != "WARN" && entry.Level != "ERROR")
                {
                    continue;
                }
                if (filter.Length > 0 && !MatchesLog(entry, filter))
                {
                    continue;
                }
                filtered.Add(entry);
            }
            EditorGUILayout.LabelField(McpText.T("logs.count", filtered.Count, _logCache.Count, LogCapacity), EditorStyles.miniLabel);
            if (_logCache.Count == 0)
            {
                EditorGUILayout.HelpBox(McpText.T("logs.empty"), MessageType.None);
            }
            else if (filtered.Count == 0)
            {
                EditorGUILayout.HelpBox(McpText.T("logs.noMatch"), MessageType.None);
            }
            else
            {
                float height = Mathf.Clamp(24f + filtered.Count * 18f, 80f, 380f);
                _logScroll = EditorGUILayout.BeginScrollView(_logScroll, GUILayout.Height(height));
                for (int i = 0; i < filtered.Count; i++)
                {
                    McpLogEntry entry = filtered[i];
                    EditorGUILayout.SelectableLabel(entry.ToDisplayString(), EditorStyles.miniLabel, GUILayout.Height(16f));
                }
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.EndVertical();
        }

        private static bool MatchesLog(McpLogEntry entry, string filter)
        {
            if (entry.Message != null && entry.Message.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (entry.Category != null && entry.Category.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (entry.Method != null && entry.Method.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (entry.Level != null && entry.Level.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ Settings tab

        private void DrawSettingsTab(McpServerHost host)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("settings.assetGen.title"), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(McpText.T("settings.assetGen.desc"), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(2f);
            _assetGenEndpoint = EditorGUILayout.TextField(McpText.T("settings.endpoint"), _assetGenEndpoint ?? string.Empty);
            _assetGenModel = EditorGUILayout.TextField(McpText.T("settings.model"), _assetGenModel ?? string.Empty);
            _assetGenKey = EditorGUILayout.PasswordField(McpText.T("settings.apiKey"), _assetGenKey ?? string.Empty);
            string keyState = string.IsNullOrEmpty(host.Settings.AssetGenApiKey)
                ? McpText.T("settings.apiKeyMissing")
                : McpText.T("settings.apiKeyConfigured");
            EditorGUILayout.LabelField(McpText.T("settings.apiKeyStatus", keyState), EditorStyles.miniLabel);
            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            string saveLabel = McpText.T("settings.save");
            if (GUILayout.Button(saveLabel, GUILayout.Width(ButtonWidth(saveLabel))))
            {
                SaveAssetGenDrafts(host);
            }
            string clearLabel = McpText.T("settings.clearKey");
            if (GUILayout.Button(clearLabel, GUILayout.Width(ButtonWidth(clearLabel))))
            {
                host.Settings.AssetGenApiKey = string.Empty;
                host.SaveSettings();
                _assetGenKey = string.Empty;
                _assetGenMessage = McpText.T("settings.keyCleared");
            }
            string reloadLabel = McpText.T("settings.reload");
            if (GUILayout.Button(reloadLabel, GUILayout.Width(ButtonWidth(reloadLabel))))
            {
                LoadAssetGenDrafts(host);
                _assetGenMessage = McpText.T("settings.reloaded");
            }
            using (new EditorGUI.DisabledScope(!host.IsRunning || host.IsStopping || McpCompileTracker.IsCompiling))
            {
                string testLabel = McpText.T("settings.test");
                if (GUILayout.Button(testLabel, GUILayout.Width(ButtonWidth(testLabel))))
                {
                    SaveAssetGenDrafts(host);
                    RunAssetGenConnectionTest(host);
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_assetGenMessage))
            {
                EditorGUILayout.HelpBox(_assetGenMessage, MessageType.None);
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("settings.relay.title"), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(McpText.T("settings.relay.desc"), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(2f);
            _relayPath = EditorGUILayout.TextField(McpText.T("settings.relay.path"), _relayPath ?? string.Empty);
            EditorGUILayout.BeginHorizontal();
            string saveRelayLabel = McpText.T("settings.save");
            if (GUILayout.Button(saveRelayLabel, GUILayout.Width(ButtonWidth(saveRelayLabel))))
            {
                host.Settings.RelayPath = (_relayPath ?? string.Empty).Trim();
                host.SaveSettings();
                _relayMessage = McpText.T("settings.relay.saved");
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_relayMessage))
            {
                EditorGUILayout.HelpBox(_relayMessage, MessageType.None);
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(6f);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(McpText.T("settings.language.title"), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(McpText.T("settings.language.desc", McpEditorLanguage.LanguageDisplayName), EditorStyles.wordWrappedLabel);
            EditorGUILayout.EndVertical();
        }

        private void LoadAssetGenDrafts(McpServerHost host)
        {
            _assetGenEndpoint = host.Settings.AssetGenEndpoint ?? string.Empty;
            _assetGenModel = host.Settings.AssetGenModel ?? string.Empty;
            _assetGenKey = host.Settings.AssetGenApiKey ?? string.Empty;
        }

        private void SaveAssetGenDrafts(McpServerHost host)
        {
            string endpoint = (_assetGenEndpoint ?? string.Empty).Trim();
            if (endpoint.Length > 0)
            {
                Uri uri;
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    _assetGenMessage = McpText.T("settings.endpointInvalid");
                    return;
                }
            }
            host.Settings.AssetGenEndpoint = endpoint;
            host.Settings.AssetGenModel = (_assetGenModel ?? string.Empty).Trim();
            host.Settings.AssetGenApiKey = _assetGenKey ?? string.Empty;
            host.SaveSettings();
            _assetGenMessage = McpText.T("settings.saved");
        }

        private void RunAssetGenConnectionTest(McpServerHost host)
        {
            if (host.Invoker == null)
            {
                _assetGenMessage = McpText.T("settings.test.noInvoker");
                return;
            }
            try
            {
                JObject result = host.Invoker.Invoke("manage_asset_gen", new JObject { ["action"] = "test_connection" }, new McpToolContext { Host = host });
                bool ok = ToolResult.IsSuccess(result);
                string message = result != null ? (result.Value<string>("message") ?? string.Empty) : McpText.T("settings.test.noResult");
                _assetGenMessage = ok ? McpText.T("settings.test.ok", message) : McpText.T("settings.test.failed", message);
            }
            catch (Exception ex)
            {
                _assetGenMessage = McpText.T("settings.test.failed", ex.Message);
            }
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text ?? string.Empty;
            }
            return text.Substring(0, max) + "...";
        }
    }
}
