using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityMcp.Editor;

namespace UnityMcp.Probe
{
    /// <summary>Batchmode probe: starts the server, triggers a script reload, then verifies listener and discovery restoration.</summary>
    [InitializeOnLoad]
    public static class ReloadRecoveryProbe
    {
        private const string StateKey = "UnityMcpProbe.Reload.State";
        private const string BaselineKey = "UnityMcpProbe.Reload.Baseline";
        private const string DiscoveryKey = "UnityMcpProbe.Reload.Discovery";
        private const string PortKey = "UnityMcpProbe.Reload.Port";
        private const string ResultFileName = "UnityMcpReloadProbeResult.json";
        private static DateTime _deadline;
        private static DateTime _nextHttpAttempt;
        private static string _lastHttpDetail = string.Empty;

        static ReloadRecoveryProbe()
        {
            try
            {
                string state = SessionState.GetString(StateKey, string.Empty);
                if (state == "waiting_reload")
                {
                    _deadline = DateTime.UtcNow.AddSeconds(90);
                    EditorApplication.update -= OnUpdate;
                    EditorApplication.update += OnUpdate;
                }
            }
            catch (Exception ex)
            {
                WriteResult(new JObject
                {
                    ["status"] = "failed",
                    ["message"] = "static ctor: " + ex.Message
                });
                EditorApplication.Exit(1);
            }
        }

        public static void Run()
        {
            try
            {
                string resultPath = ResultPath;
                if (File.Exists(resultPath))
                {
                    File.Delete(resultPath);
                }
                SessionState.SetString(StateKey, string.Empty);
                McpServerHost host = McpServerHost.EnsureInitialized();
                if (host.IsRunning)
                {
                    host.Stop();
                }
                int port = host.Start(8777);
                string discoveryPath = DiscoveryFile.FilePath;
                JObject discovery = File.Exists(discoveryPath) ? JObject.Parse(File.ReadAllText(discoveryPath)) : null;
                string baseline = discovery != null ? (discovery.Value<string>("startedAtUtc") ?? string.Empty) : string.Empty;
                SessionState.SetInt(PortKey, port);
                SessionState.SetString(BaselineKey, baseline);
                SessionState.SetString(DiscoveryKey, discoveryPath);
                string markerDir = Path.Combine(Application.dataPath, "UnityMcpProbeMarker");
                Directory.CreateDirectory(markerDir);
                string markerPath = Path.Combine(markerDir, "ReloadMarker.cs");
                File.WriteAllText(markerPath, "// UnityMcp reload probe marker " + Guid.NewGuid().ToString("N") + "\npublic static class UnityMcpReloadMarker { }\n");
                SessionState.SetString(StateKey, "waiting_reload");
                AssetDatabase.Refresh();
                CompilationPipeline.RequestScriptCompilation();
            }
            catch (Exception ex)
            {
                try
                {
                    WriteResult(new JObject
                    {
                        ["status"] = "failed",
                        ["message"] = "run: " + ex.Message
                    });
                }
                catch
                {
                }
                EditorApplication.Exit(1);
            }
        }

        private static void OnUpdate()
        {
            try
            {
                string state = SessionState.GetString(StateKey, string.Empty);
                if (state != "waiting_reload")
                {
                    EditorApplication.update -= OnUpdate;
                    return;
                }
                McpServerHost host = McpServerHost.Instance;
                string discoveryPath = SessionState.GetString(DiscoveryKey, string.Empty);
                string baseline = SessionState.GetString(BaselineKey, string.Empty);
                int expectedPort = SessionState.GetInt(PortKey, 0);
                if (host != null && host.IsRunning && host.Port > 0 && !string.IsNullOrEmpty(discoveryPath) && File.Exists(discoveryPath))
                {
                    JObject discovery = null;
                    try
                    {
                        discovery = JObject.Parse(File.ReadAllText(discoveryPath));
                    }
                    catch
                    {
                    }
                    if (discovery != null)
                    {
                        string started = discovery.Value<string>("startedAtUtc") ?? string.Empty;
                        int discoveryPort = discovery.Value<int?>("port") ?? 0;
                        if (started != baseline && discoveryPort == host.Port)
                        {
                            if (DateTime.UtcNow >= _nextHttpAttempt)
                            {
                                _nextHttpAttempt = DateTime.UtcNow.AddMilliseconds(500);
                                string detail;
                                if (TryInitialize(host.Port, host.Settings.Token, out detail))
                                {
                                    JObject result = new JObject
                                    {
                                        ["status"] = "passed",
                                        ["message"] = "Server restored after assembly reload",
                                        ["unityVersion"] = Application.unityVersion,
                                        ["runtime"] = McpCompat.RuntimeKind,
                                        ["runtimeDescription"] = McpCompat.RuntimeDescription,
                                        ["expectedPort"] = expectedPort,
                                        ["restoredPort"] = host.Port,
                                        ["baselineStartedAtUtc"] = baseline,
                                        ["restoredStartedAtUtc"] = started,
                                        ["discoveryFile"] = discoveryPath,
                                        ["httpDetail"] = detail
                                    };
                                    Complete(result, 0);
                                    return;
                                }
                                _lastHttpDetail = detail;
                            }
                        }
                    }
                }
                if (DateTime.UtcNow > _deadline)
                {
                    JObject result = new JObject
                    {
                        ["status"] = "failed",
                        ["message"] = "Timed out waiting for server restore after reload",
                        ["unityVersion"] = Application.unityVersion,
                        ["runtime"] = McpCompat.RuntimeKind,
                        ["runtimeDescription"] = McpCompat.RuntimeDescription,
                        ["expectedPort"] = expectedPort,
                        ["restoredPort"] = host != null ? host.Port : 0,
                        ["hostRunning"] = host != null && host.IsRunning,
                        ["baselineStartedAtUtc"] = baseline,
                        ["discoveryFile"] = discoveryPath,
                        ["discoveryExists"] = !string.IsNullOrEmpty(discoveryPath) && File.Exists(discoveryPath),
                        ["lastHttpDetail"] = _lastHttpDetail
                    };
                    Complete(result, 1);
                }
            }
            catch (Exception ex)
            {
                Complete(new JObject
                {
                    ["status"] = "failed",
                    ["message"] = "update: " + ex.Message
                }, 1);
            }
        }

        private static void Complete(JObject result, int exitCode)
        {
            EditorApplication.update -= OnUpdate;
            try
            {
                SessionState.SetString(StateKey, string.Empty);
            }
            catch
            {
            }
            WriteResult(result);
            ScheduleExit(exitCode);
        }

        private static void ScheduleExit(int exitCode)
        {
            EditorApplication.delayCall -= ExitNow;
            _exitCode = exitCode;
            EditorApplication.delayCall += ExitNow;
        }

        private static int _exitCode;

        private static void ExitNow()
        {
            EditorApplication.delayCall -= ExitNow;
            EditorApplication.Exit(_exitCode);
        }

        private static bool TryInitialize(int port, string token, out string detail)
        {
            detail = string.Empty;
            try
            {
                string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"reload-probe\",\"version\":\"1.0\"}}}";
                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(2000))
                    {
                        detail = "connect timeout";
                        return false;
                    }
                    client.EndConnect(ar);
                    client.SendTimeout = 2000;
                    client.ReceiveTimeout = 2000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        string header = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port
                            + "\r\nAuthorization: Bearer " + token
                            + "\r\nContent-Type: application/json\r\nAccept: application/json, text/event-stream"
                            + "\r\nContent-Length: " + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                        stream.Write(headerBytes, 0, headerBytes.Length);
                        stream.Write(bodyBytes, 0, bodyBytes.Length);
                        stream.Flush();
                        var sb = new StringBuilder();
                        byte[] buffer = new byte[4096];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                            if (sb.Length > 65536)
                            {
                                break;
                            }
                        }
                        string response = sb.ToString();
                        detail = response.Length > 1200 ? response.Substring(0, 1200) : response;
                        return response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)
                            && response.IndexOf("protocolVersion", StringComparison.Ordinal) >= 0;
                    }
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static string ResultPath
        {
            get
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(root, "logs", ResultFileName);
            }
        }

        private static void WriteResult(JObject result)
        {
            try
            {
                string path = ResultPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, result.ToString());
            }
            catch
            {
            }
        }
    }
}
