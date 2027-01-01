using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Writes Temp/unity-mcp.json so local clients can discover the port. Never contains the token.</summary>
    public static class DiscoveryFile
    {
        public static string FilePath
        {
            get
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(projectRoot, "Temp", "unity-mcp.json");
            }
        }

        public static void Write(int port, int sessionCount)
        {
            try
            {
                string path = FilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var obj = new JObject
                {
                    ["port"] = port,
                    ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                    ["unityVersion"] = Application.unityVersion,
                    ["runtime"] = McpCompat.RuntimeKind,
                    ["packageVersion"] = McpCompat.PackageVersion,
                    ["projectPath"] = Path.GetFullPath(Path.Combine(Application.dataPath, "..")),
                    ["startedAtUtc"] = DateTime.UtcNow.ToString("o"),
                    ["sessions"] = sessionCount,
                    ["endpoints"] = new JObject
                    {
                        ["streamableHttp"] = "http://127.0.0.1:" + port + "/mcp",
                        ["sse"] = "http://127.0.0.1:" + port + "/sse"
                    }
                };
                File.WriteAllText(path, obj.ToString());
            }
            catch (Exception ex)
            {
                McpLog.Warn("discovery", "Could not write discovery file: " + ex.Message);
            }
        }

        public static void Delete()
        {
            try
            {
                string path = FilePath;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                McpLog.Warn("discovery", "Could not delete discovery file: " + ex.Message);
            }
        }

        /// <summary>
        /// Removes a discovery file left behind by an editor process that exited or crashed without cleanup.
        /// Returns true when a stale file was deleted.
        /// </summary>
        public static bool DeleteIfStale()
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path))
                {
                    return false;
                }
                bool stale = true;
                try
                {
                    JObject parsed = JObject.Parse(File.ReadAllText(path));
                    int pid = parsed.Value<int?>("pid") ?? 0;
                    if (pid > 0 && IsProcessAlive(pid))
                    {
                        stale = false;
                    }
                }
                catch
                {
                    stale = true;
                }
                if (!stale)
                {
                    return false;
                }
                File.Delete(path);
                McpLog.Info("discovery", "Removed stale discovery file from a previous editor session");
                return true;
            }
            catch (Exception ex)
            {
                McpLog.Warn("discovery", "Could not inspect discovery file: " + ex.Message);
                return false;
            }
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid))
                {
                    return process != null && !process.HasExited;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
