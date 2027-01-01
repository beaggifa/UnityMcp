using System;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public enum McpHostState
    {
        Stopped = 0,
        Running = 1,
        Stopping = 2
    }

    public enum McpStopReason
    {
        None = 0,
        User = 1,
        Reload = 2,
        Quit = 3,
        Error = 4
    }

    /// <summary>Owns the MCP server lifecycle and all shared services. One instance per editor domain.</summary>
    public sealed class McpServerHost
    {
        private const int StopDrainMs = 150;
        private const int ReloadDrainMs = 100;

        private static readonly object CreateLock = new object();
        private readonly object _sync = new object();
        private int _state = (int)McpHostState.Stopped;
        private int _stopReason = (int)McpStopReason.None;
        private CancellationToken _shutdownToken = CancellationToken.None;

        public static McpServerHost Instance { get; private set; }

        public McpServerSettings Settings { get; private set; }
        public ToolRegistry Registry { get; private set; }
        public ToolInvoker Invoker { get; private set; }
        public McpSessionManager Sessions { get; private set; }
        public JsonRpcDispatcher Dispatcher { get; private set; }
        public JobManager Jobs { get; private set; }
        public HttpServer Http { get; private set; }
        public StreamableHttpHandler Streamable { get; private set; }
        public LegacySseHandler Legacy { get; private set; }
        public CancellationTokenSource ShutdownCts { get; private set; }
        public string LastError { get; private set; }
        public DateTime? StartedUtc { get; private set; }

        public static string PortSessionKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".Port"; }
        }

        public static string ResumePortSessionKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".ResumePort"; }
        }

        public static string UserStoppedSessionKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".UserStopped"; }
        }

        public static string SessionsSessionKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".Sessions"; }
        }

        public McpHostState State
        {
            get { return (McpHostState)Volatile.Read(ref _state); }
        }

        public McpStopReason StopReason
        {
            get { return (McpStopReason)Volatile.Read(ref _stopReason); }
        }

        public bool IsRunning
        {
            get
            {
                HttpServer http = Http;
                return http != null && http.IsRunning;
            }
        }

        public bool IsStopping
        {
            get { return State == McpHostState.Stopping; }
        }

        /// <summary>True while the editor is compiling scripts; requests are answered with 503.</summary>
        public bool IsCompiling
        {
            get { return McpCompileTracker.IsCompilationGateActive; }
        }

        public bool AcceptingRequests
        {
            get { return IsRunning && !IsStopping && !IsCompiling; }
        }

        /// <summary>Port that will be restored after an assembly reload, or 0 when none is pending.</summary>
        public int PendingResumePort
        {
            get
            {
                try
                {
                    return SessionState.GetInt(ResumePortSessionKey, 0);
                }
                catch
                {
                    return 0;
                }
            }
        }

        public int Port
        {
            get
            {
                HttpServer http = Http;
                return http != null && http.IsRunning ? http.Port : 0;
            }
        }

        public CancellationToken ShutdownToken
        {
            get { return _shutdownToken; }
        }

        public static McpServerHost EnsureInitialized()
        {
            McpServerHost existing = Instance;
            if (existing != null)
            {
                return existing;
            }
            lock (CreateLock)
            {
                if (Instance != null)
                {
                    return Instance;
                }
                var host = new McpServerHost();
                host.Initialize();
                Instance = host;
                return host;
            }
        }

        private void Initialize()
        {
            MainThreadDispatcher.Initialize();
            McpConsoleBuffer.Initialize();
            Settings = McpServerSettings.Load();
            Jobs = new JobManager();
            Sessions = new McpSessionManager(Settings.RequireApproval);
            Sessions.Changed += OnSessionsChanged;
            Registry = new ToolRegistry(Settings);
            Registry.Scan();
            Registry.Changed += OnRegistryChanged;
            Invoker = new ToolInvoker { Registry = Registry, Host = this };
            Dispatcher = new JsonRpcDispatcher(this);
            Streamable = new StreamableHttpHandler(this);
            Legacy = new LegacySseHandler(this);
            Volatile.Write(ref _state, (int)McpHostState.Stopped);
            Volatile.Write(ref _stopReason, (int)McpStopReason.None);
        }

        public static void Bootstrap(bool isBatchMode)
        {
            McpServerHost host = EnsureInitialized();
            int resumePort = 0;
            try
            {
                resumePort = SessionState.GetInt(ResumePortSessionKey, 0);
                if (resumePort > 0)
                {
                    SessionState.EraseInt(ResumePortSessionKey);
                }
            }
            catch
            {
                resumePort = 0;
            }
            if (resumePort > 0 && !host.IsRunning)
            {
                try
                {
                    int restoredSessions = RestorePersistedSessions(host);
                    if (restoredSessions > 0)
                    {
                        McpLog.Info("sessions", "Restored " + restoredSessions + " session(s) after reload");
                    }
                }
                catch (Exception ex)
                {
                    McpLog.Warn("sessions", "Session restore after reload failed: " + ex.Message);
                }
                try
                {
                    int restored = host.Start(resumePort);
                    McpLog.Info("server", "Restored after reload on port " + restored);
                    return;
                }
                catch (Exception ex)
                {
                    host.LastError = ex.Message;
                    McpLog.Warn("server", "Reload restore failed: " + ex.Message);
                }
            }
            if (isBatchMode || !host.Settings.AutoStart)
            {
                return;
            }
            if (host.IsRunning)
            {
                return;
            }
            bool userStopped = false;
            try
            {
                userStopped = SessionState.GetBool(UserStoppedSessionKey, false);
            }
            catch
            {
                userStopped = false;
            }
            if (userStopped)
            {
                McpLog.Info("server", "Auto-start skipped: server was stopped manually in this editor session");
                return;
            }
            try
            {
                host.Start();
            }
            catch (Exception ex)
            {
                host.LastError = ex.Message;
                McpLog.Error("server", "Auto-start failed: " + ex.Message);
            }
        }

        public int Start()
        {
            return Start(null);
        }

        public int Start(int? preferredPortOverride)
        {
            lock (_sync)
            {
                if (IsRunning)
                {
                    return Port;
                }
                int preferred = preferredPortOverride.HasValue ? preferredPortOverride.Value : Settings.Port;
                LastError = null;
                MainThreadDispatcher.Initialize();
                McpConsoleBuffer.Initialize();
                var cts = new CancellationTokenSource();
                if (ShutdownCts != null)
                {
                    try
                    {
                        ShutdownCts.Cancel();
                    }
                    catch
                    {
                    }
                }
                ShutdownCts = cts;
                _shutdownToken = cts.Token;
                var router = new Router
                {
                    McpHandler = Streamable.HandleAsync,
                    LegacySseGetHandler = Legacy.HandleSseAsync,
                    LegacyMessagesHandler = Legacy.HandleMessagesAsync,
                    TokenProvider = delegate { return Settings.Token; },
                    RequireAuthProvider = delegate { return Settings.RequireAuth; },
                    PortProvider = delegate
                    {
                        HttpServer http = Http;
                        return http != null ? http.Port : 0;
                    }
                };
                var server = new HttpServer(router);
                Http = server;
                try
                {
                    int bound = server.Start(preferred);
                    if (preferred != 0 && bound != preferred)
                    {
                        Settings.Port = bound;
                        Settings.Save();
                        McpLog.Info("server", "Preferred port " + preferred + " was busy; using and saving port " + bound);
                    }
                    StartedUtc = DateTime.UtcNow;
                    LastError = null;
                    Volatile.Write(ref _state, (int)McpHostState.Running);
                    Volatile.Write(ref _stopReason, (int)McpStopReason.None);
                    SessionState.SetInt(PortSessionKey, bound);
                    try
                    {
                        SessionState.EraseInt(ResumePortSessionKey);
                        SessionState.EraseBool(UserStoppedSessionKey);
                    }
                    catch
                    {
                    }
                    WriteDiscovery();
                    McpLog.Info("server", "Started http://127.0.0.1:" + bound + "/mcp (" + McpCompat.RuntimeKind + ", Unity " + Application.unityVersion + ")");
                    return bound;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Volatile.Write(ref _stopReason, (int)McpStopReason.Error);
                    Volatile.Write(ref _state, (int)McpHostState.Stopped);
                    try
                    {
                        server.Stop();
                    }
                    catch
                    {
                    }
                    Http = null;
                    StartedUtc = null;
                    ShutdownCts = null;
                    _shutdownToken = CancellationToken.None;
                    try
                    {
                        cts.Cancel();
                    }
                    catch
                    {
                    }
                    McpLog.Error("server", "Failed to start on port " + preferred + ": " + ex.Message);
                    throw;
                }
            }
        }

        public void Stop()
        {
            StopInternal(McpStopReason.User, StopDrainMs, false);
        }

        private void StopInternal(McpStopReason reason, int drainMs, bool rememberPort)
        {
            lock (_sync)
            {
                HttpServer http = Http;
                int runningPort = Port;
                bool wasRunning = IsRunning;
                Volatile.Write(ref _state, (int)McpHostState.Stopping);
                if (http == null && !wasRunning)
                {
                    if (!rememberPort)
                    {
                        try
                        {
                            SessionState.EraseInt(ResumePortSessionKey);
                            if (reason == McpStopReason.Quit)
                            {
                                SessionState.EraseBool(UserStoppedSessionKey);
                            }
                        }
                        catch
                        {
                        }
                    }
                    if (reason != McpStopReason.Reload)
                    {
                        ErasePersistedSessions();
                    }
                    DeleteDiscovery();
                    ShutdownCts = null;
                    _shutdownToken = CancellationToken.None;
                    Volatile.Write(ref _state, (int)McpHostState.Stopped);
                    Volatile.Write(ref _stopReason, (int)reason);
                    return;
                }
                McpLog.Info("server", "Stopping (" + reason.ToString().ToLowerInvariant() + ")");
                CancellationTokenSource cts = ShutdownCts;
                if (cts != null)
                {
                    try
                    {
                        cts.Cancel();
                    }
                    catch
                    {
                    }
                }
                try
                {
                    if (reason == McpStopReason.Reload)
                    {
                        PersistSessionsForReload();
                    }
                    else
                    {
                        ErasePersistedSessions();
                    }
                }
                catch
                {
                }
                try
                {
                    Sessions.Clear();
                }
                catch
                {
                }
                try
                {
                    if (http != null)
                    {
                        http.Stop(drainMs);
                    }
                }
                catch
                {
                }
                Http = null;
                StartedUtc = null;
                ShutdownCts = null;
                _shutdownToken = CancellationToken.None;
                try
                {
                    SessionState.EraseInt(PortSessionKey);
                }
                catch
                {
                }
                try
                {
                    if (rememberPort && wasRunning && runningPort > 0)
                    {
                        SessionState.SetInt(ResumePortSessionKey, runningPort);
                    }
                    else if (!rememberPort)
                    {
                        SessionState.EraseInt(ResumePortSessionKey);
                    }
                }
                catch
                {
                }
                try
                {
                    if (reason == McpStopReason.User)
                    {
                        SessionState.SetBool(UserStoppedSessionKey, true);
                    }
                    else if (reason == McpStopReason.Quit)
                    {
                        SessionState.EraseBool(UserStoppedSessionKey);
                    }
                }
                catch
                {
                }
                DeleteDiscovery();
                Volatile.Write(ref _state, (int)McpHostState.Stopped);
                Volatile.Write(ref _stopReason, (int)reason);
            }
        }

        public int Restart()
        {
            return Restart(null);
        }

        public int Restart(int? preferredPortOverride)
        {
            lock (_sync)
            {
                StopInternal(McpStopReason.User, StopDrainMs, false);
                return Start(preferredPortOverride);
            }
        }

        /// <summary>
        /// Called before assembly reload. Stops quickly, remembers the bound port and restores it after reload.
        /// Must not block for long or leak threads.
        /// </summary>
        public void ShutdownForReload()
        {
            try
            {
                StopInternal(McpStopReason.Reload, ReloadDrainMs, true);
            }
            catch
            {
            }
            try
            {
                MainThreadDispatcher.Shutdown();
            }
            catch
            {
            }
            try
            {
                McpConsoleBuffer.Shutdown();
            }
            catch
            {
            }
            try
            {
                McpCompileTracker.ResetLiveCompiling();
            }
            catch
            {
            }
        }

        /// <summary>
        /// Called when the editor is quitting. Stops without remembering a resume port and clears persisted state.
        /// </summary>
        public void ShutdownForQuit()
        {
            try
            {
                StopInternal(McpStopReason.Quit, ReloadDrainMs, false);
            }
            catch
            {
            }
            try
            {
                MainThreadDispatcher.Shutdown();
            }
            catch
            {
            }
            try
            {
                McpConsoleBuffer.Shutdown();
            }
            catch
            {
            }
            try
            {
                McpCompileTracker.ResetLiveCompiling();
            }
            catch
            {
            }
        }

        private void PersistSessionsForReload()
        {
            try
            {
                string state = Sessions != null ? Sessions.ExportState() : null;
                if (string.IsNullOrEmpty(state))
                {
                    SessionState.EraseString(SessionsSessionKey);
                    return;
                }
                SessionState.SetString(SessionsSessionKey, state);
            }
            catch (Exception ex)
            {
                McpLog.Warn("sessions", "Could not persist sessions before reload: " + ex.Message);
            }
        }

        private static int RestorePersistedSessions(McpServerHost host)
        {
            string json;
            try
            {
                json = SessionState.GetString(SessionsSessionKey, string.Empty);
                SessionState.EraseString(SessionsSessionKey);
            }
            catch
            {
                return 0;
            }
            if (string.IsNullOrEmpty(json) || host == null || host.Sessions == null)
            {
                return 0;
            }
            return host.Sessions.RestoreState(json, DateTime.UtcNow);
        }

        private static void ErasePersistedSessions()
        {
            try
            {
                SessionState.EraseString(SessionsSessionKey);
            }
            catch
            {
            }
        }

        public void SetRequireApproval(bool value)
        {
            Settings.RequireApproval = value;
            Settings.Save();
            Sessions.RequireApproval = value;
            Sessions.RaiseChanged();
        }

        public void SetRequireAuth(bool value)
        {
            Settings.RequireAuth = value;
            Settings.Save();
        }

        /// <summary>Returns a 503 response while the server is stopping or the editor is compiling, otherwise null.</summary>
        internal HttpResponse GetUnavailableResponse()
        {
            string message = null;
            if (IsStopping)
            {
                message = "Unity MCP server is stopping";
            }
            else if (IsCompiling)
            {
                message = "Unity Editor is compiling; retry shortly";
            }
            if (message == null)
            {
                return null;
            }
            HttpResponse response = HttpResponse.Json(503, McpProtocol.ErrorResponse(null, -32000, message));
            response.Headers["Retry-After"] = "1";
            return response;
        }

        public void SaveSettings()
        {
            Settings.Save();
        }

        private void OnSessionsChanged()
        {
            try
            {
                if (IsRunning)
                {
                    DiscoveryFile.Write(Port, Sessions.Count);
                }
            }
            catch
            {
            }
        }

        private void OnRegistryChanged()
        {
            try
            {
                var notification = new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/tools/list_changed"
                };
                Sessions.Broadcast(notification);
            }
            catch (Exception ex)
            {
                McpLog.Warn("server", "Failed to broadcast tools/list_changed: " + ex.Message);
            }
        }

        private void WriteDiscovery()
        {
            if (IsRunning)
            {
                DiscoveryFile.Write(Port, Sessions.Count);
            }
        }

        private static void DeleteDiscovery()
        {
            DiscoveryFile.Delete();
        }

        public JObject BuildStatusJson()
        {
            int sessionCount = Sessions != null ? Sessions.Count : 0;
            int toolCount = Registry != null ? Registry.GetExposedTools().Count : 0;
            return new JObject
            {
                ["running"] = IsRunning,
                ["state"] = State.ToString().ToLowerInvariant(),
                ["stopping"] = IsStopping,
                ["compiling"] = IsCompiling,
                ["acceptingRequests"] = AcceptingRequests,
                ["port"] = Port,
                ["configuredPort"] = Settings != null ? Settings.Port : McpServerSettings.DefaultPort,
                ["pendingResumePort"] = PendingResumePort,
                ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                ["unityVersion"] = Application.unityVersion,
                ["runtime"] = McpCompat.RuntimeKind,
                ["runtimeDescription"] = McpCompat.RuntimeDescription,
                ["packageVersion"] = McpCompat.PackageVersion,
                ["sessions"] = sessionCount,
                ["toolCount"] = toolCount,
                ["protocolVersions"] = new JArray(McpProtocol.SupportedVersions),
                ["legacyProtocolVersion"] = McpProtocol.LegacyVersion,
                ["startedUtc"] = StartedUtc.HasValue ? StartedUtc.Value.ToString("o") : null,
                ["lastError"] = LastError ?? string.Empty,
                ["stopReason"] = StopReason == McpStopReason.None ? null : new JValue(StopReason.ToString().ToLowerInvariant()),
                ["requireApproval"] = Sessions != null && Sessions.RequireApproval,
                ["requireAuth"] = Settings != null && Settings.RequireAuth,
                ["discoveryFile"] = DiscoveryFile.FilePath
            };
        }
    }
}
