using System;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Tracks compilation state and the latest compilation report across reloads using SessionState.</summary>
    public static class McpCompileTracker
    {
        private static bool _hooked;
        private static readonly object ReportSync = new object();
        private static JArray _pendingAssemblies = new JArray();
        private static JArray _pendingMessages = new JArray();
        private static volatile bool _liveCompiling;
        private static long _liveCompileStartedTicks;
        private const int MaxReportMessages = 200;

        private static string CompilingKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".Compiling"; }
        }

        private static string LastCompileKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".LastCompileUtc"; }
        }

        private static string CompileReportKey
        {
            get { return "UnityMcp." + McpServerSettings.ProjectKey + ".CompileReport"; }
        }

        public static void Initialize()
        {
            if (_hooked)
            {
                return;
            }
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.assemblyCompilationFinished -= OnAssemblyCompilationFinished;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompilationFinished;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;
            _hooked = true;
        }

        public static void Shutdown()
        {
            _liveCompiling = false;
            if (!_hooked)
            {
                return;
            }
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.assemblyCompilationFinished -= OnAssemblyCompilationFinished;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            _hooked = false;
        }

        private static void OnCompilationStarted(object context)
        {
            _liveCompiling = true;
            Interlocked.Exchange(ref _liveCompileStartedTicks, DateTime.UtcNow.Ticks);
            try
            {
                SessionState.SetBool(CompilingKey, true);
                lock (ReportSync)
                {
                    _pendingAssemblies = new JArray();
                    _pendingMessages = new JArray();
                }
            }
            catch
            {
            }
        }

        private static void OnAssemblyCompilationFinished(string assemblyPath, CompilerMessage[] messages)
        {
            try
            {
                string assemblyName = string.IsNullOrEmpty(assemblyPath) ? string.Empty : Path.GetFileNameWithoutExtension(assemblyPath);
                int errors = 0;
                int warnings = 0;
                JArray messageCopy = new JArray();
                if (messages != null)
                {
                    for (int i = 0; i < messages.Length; i++)
                    {
                        CompilerMessage message = messages[i];
                        if (message.type == CompilerMessageType.Error)
                        {
                            errors++;
                        }
                        else if (message.type == CompilerMessageType.Warning)
                        {
                            warnings++;
                        }
                        else
                        {
                            continue;
                        }
                        if (messageCopy.Count < MaxReportMessages)
                        {
                            messageCopy.Add(new JObject
                            {
                                ["assembly"] = assemblyName,
                                ["file"] = message.file ?? string.Empty,
                                ["line"] = message.line,
                                ["column"] = message.column,
                                ["message"] = message.message ?? string.Empty,
                                ["type"] = message.type.ToString()
                            });
                        }
                    }
                }
                lock (ReportSync)
                {
                    if (_pendingAssemblies == null)
                    {
                        _pendingAssemblies = new JArray();
                    }
                    if (_pendingMessages == null)
                    {
                        _pendingMessages = new JArray();
                    }
                    _pendingAssemblies.Add(new JObject
                    {
                        ["name"] = assemblyName,
                        ["errorCount"] = errors,
                        ["warningCount"] = warnings
                    });
                    for (int i = 0; i < messageCopy.Count && _pendingMessages.Count < MaxReportMessages; i++)
                    {
                        _pendingMessages.Add(messageCopy[i]);
                    }
                }
            }
            catch
            {
            }
        }

        private static void OnCompilationFinished(object context)
        {
            _liveCompiling = false;
            try
            {
                string finishedUtc = DateTime.UtcNow.ToString("o");
                JObject report;
                lock (ReportSync)
                {
                    int assemblyCount = _pendingAssemblies != null ? _pendingAssemblies.Count : 0;
                    int errorCount = 0;
                    int warningCount = 0;
                    if (_pendingAssemblies != null)
                    {
                        for (int i = 0; i < _pendingAssemblies.Count; i++)
                        {
                            JToken entry = _pendingAssemblies[i];
                            if (entry == null)
                            {
                                continue;
                            }
                            errorCount += entry.Value<int?>("errorCount") ?? 0;
                            warningCount += entry.Value<int?>("warningCount") ?? 0;
                        }
                    }
                    report = new JObject
                    {
                        ["finishedUtc"] = finishedUtc,
                        ["assemblyCount"] = assemblyCount,
                        ["errorCount"] = errorCount,
                        ["warningCount"] = warningCount,
                        ["assemblies"] = _pendingAssemblies != null ? (JArray)_pendingAssemblies.DeepClone() : new JArray(),
                        ["messages"] = _pendingMessages != null ? (JArray)_pendingMessages.DeepClone() : new JArray()
                    };
                }
                SessionState.SetBool(CompilingKey, false);
                SessionState.SetString(LastCompileKey, finishedUtc);
                SessionState.SetString(CompileReportKey, report.ToString(Formatting.None));
            }
            catch
            {
            }
        }

        public static JObject GetReport()
        {
            try
            {
                string json = SessionState.GetString(CompileReportKey, string.Empty);
                if (!string.IsNullOrEmpty(json))
                {
                    JObject parsed = JObject.Parse(json);
                    if (parsed != null)
                    {
                        return parsed;
                    }
                }
            }
            catch
            {
            }
            return new JObject
            {
                ["finishedUtc"] = null,
                ["assemblyCount"] = 0,
                ["errorCount"] = 0,
                ["warningCount"] = 0,
                ["assemblies"] = new JArray(),
                ["messages"] = new JArray()
            };
        }

        public static bool IsCompiling
        {
            get
            {
                try
                {
                    return _liveCompiling || SessionState.GetBool(CompilingKey, false) || EditorApplication.isCompiling;
                }
                catch
                {
                    return _liveCompiling;
                }
            }
        }

        /// <summary>
        /// Thread-safe compilation flag used by HTTP workers to answer 503 without touching main-thread-only APIs.
        /// </summary>
        public static bool IsCompilationGateActive
        {
            get { return _liveCompiling; }
        }

        public static void ResetLiveCompiling()
        {
            _liveCompiling = false;
        }

        internal static void SetCompilingForTests(bool compiling)
        {
            _liveCompiling = compiling;
        }

        public static string LastCompileUtc
        {
            get
            {
                try
                {
                    return SessionState.GetString(LastCompileKey, string.Empty);
                }
                catch
                {
                    return string.Empty;
                }
            }
        }
    }

    /// <summary>Editor entry point: hooks reload/quit lifecycle and schedules auto-start.</summary>
    [InitializeOnLoad]
    public static class McpBootstrap
    {
        private static bool _hooked;

        static McpBootstrap()
        {
            try
            {
                Hook();
                McpCompileTracker.Initialize();
                EditorApplication.delayCall -= OnDelayCall;
                EditorApplication.delayCall += OnDelayCall;
            }
            catch (Exception ex)
            {
                McpLog.Error("bootstrap", "Static initialization failed: " + ex.Message);
            }
        }

        private static void Hook()
        {
            if (_hooked)
            {
                return;
            }
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.quitting -= OnQuitting;
            EditorApplication.quitting += OnQuitting;
            _hooked = true;
        }

        private static void OnDelayCall()
        {
            try
            {
                DiscoveryFile.DeleteIfStale();
                McpServerHost host = McpServerHost.EnsureInitialized();
                McpLog.Info("bootstrap", "Ready: Unity " + Application.unityVersion + " (" + McpCompat.RuntimeKind + ", " + McpCompat.RuntimeDescription + ")");
                McpServerHost.Bootstrap(Application.isBatchMode);
                if (!host.IsRunning && !Application.isBatchMode)
                {
                    McpLog.Info("bootstrap", "Server not started (autostart disabled or pending restart from UI).");
                }
            }
            catch (Exception ex)
            {
                McpLog.Error("bootstrap", "Delayed initialization failed: " + ex.Message);
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            try
            {
                McpServerHost host = McpServerHost.Instance;
                if (host != null)
                {
                    host.ShutdownForReload();
                }
            }
            catch
            {
            }
        }

        private static void OnQuitting()
        {
            try
            {
                McpServerHost host = McpServerHost.Instance;
                if (host != null)
                {
                    host.ShutdownForQuit();
                }
            }
            catch
            {
            }
        }
    }
}
