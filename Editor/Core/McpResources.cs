using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor
{
    /// <summary>Built-in MCP resources and prompt templates. All Unity API access is marshalled to the main thread.</summary>
    public static class McpResources
    {
        public const string ProjectInfoUri = "unity://project/info";
        public const string ProjectStatusUri = "unity://project/status";
        public const string ScenesUri = "unity://scenes";
        public const string ActiveSceneUri = "unity://scenes/active";
        public const string ScriptsUri = "unity://scripts";
        public const string ConsoleUri = "unity://console";
        public const string FilePrefix = "unity://project/file/";
        public const string ScenePrefix = "unity://scene/";
        public const string SceneSuffix = "/hierarchy";

        public static JArray ListResources(McpServerHost host)
        {
            CancellationToken token = host != null ? host.ShutdownToken : CancellationToken.None;
            return MainThreadDispatcher.RunOnMainThread(delegate
            {
                var list = new JArray();
                list.Add(Resource(ProjectInfoUri, "unity_project_info", "Project name, path, Unity version, runtime and platform.", "application/json"));
                list.Add(Resource(ProjectStatusUri, "unity_server_status", "Live server status including port, sessions and tool groups.", "application/json"));
                list.Add(Resource(ScenesUri, "unity_scenes", "Scenes in build settings and currently open scenes.", "application/json"));
                list.Add(Resource(ActiveSceneUri, "unity_active_scene", "Active scene summary and root object names.", "application/json"));
                list.Add(Resource(ScriptsUri, "unity_scripts", "MonoScript assets under Assets (up to 500).", "application/json"));
                list.Add(Resource(ConsoleUri, "unity_console", "Recent Unity console entries captured by the bridge.", "application/json"));
                return list;
            }, 15000, token);
        }

        public static JArray ListResourceTemplates()
        {
            var list = new JArray();
            list.Add(new JObject
            {
                ["uriTemplate"] = FilePrefix + "{path}",
                ["name"] = "unity_project_file",
                ["description"] = "Read a text asset under the project Assets folder (relative path, max 512 KiB).",
                ["mimeType"] = "text/plain"
            });
            list.Add(new JObject
            {
                ["uriTemplate"] = ScenePrefix + "{scene}" + SceneSuffix,
                ["name"] = "unity_scene_hierarchy",
                ["description"] = "Root object hierarchy of a scene, addressed by scene name or asset path.",
                ["mimeType"] = "application/json"
            });
            return list;
        }

        private static JObject Resource(string uri, string name, string description, string mimeType)
        {
            return new JObject
            {
                ["uri"] = uri,
                ["name"] = name,
                ["description"] = description,
                ["mimeType"] = mimeType
            };
        }

        public static bool TryReadResource(string uri, McpServerHost host, out string mimeType, out string text, out string error)
        {
            mimeType = "application/json";
            text = null;
            error = null;
            if (string.IsNullOrEmpty(uri))
            {
                error = "Missing resource uri";
                return false;
            }
            CancellationToken token = host != null ? host.ShutdownToken : CancellationToken.None;
            if (uri.StartsWith(FilePrefix, StringComparison.Ordinal))
            {
                string relative = Uri.UnescapeDataString(uri.Substring(FilePrefix.Length));
                string fileError;
                string fileText;
                if (!TryReadProjectTextFile(relative, out fileText, out fileError))
                {
                    error = fileError;
                    return false;
                }
                mimeType = "text/plain";
                text = fileText;
                return true;
            }
            if (uri.StartsWith(ScenePrefix, StringComparison.Ordinal) && uri.EndsWith(SceneSuffix, StringComparison.Ordinal))
            {
                string sceneName = Uri.UnescapeDataString(uri.Substring(ScenePrefix.Length, uri.Length - ScenePrefix.Length - SceneSuffix.Length));
                JObject hierarchy = MainThreadDispatcher.RunOnMainThread(delegate { return BuildSceneHierarchy(sceneName); }, 15000, token);
                if (hierarchy == null)
                {
                    error = "Scene not found: " + sceneName;
                    return false;
                }
                text = hierarchy.ToString();
                return true;
            }

            JObject result = MainThreadDispatcher.RunOnMainThread(delegate { return BuildFixedResource(uri, host); }, 15000, token);
            if (result == null)
            {
                error = "Unknown resource: " + uri;
                return false;
            }
            text = result.ToString();
            return true;
        }

        private static JObject BuildFixedResource(string uri, McpServerHost host)
        {
            switch (uri)
            {
                case ProjectInfoUri:
                    return BuildProjectInfo();
                case ProjectStatusUri:
                    return BuildStatus(host);
                case ScenesUri:
                    return BuildScenes();
                case ActiveSceneUri:
                    return BuildActiveScene();
                case ScriptsUri:
                    return BuildScripts();
                case ConsoleUri:
                    return BuildConsole();
                default:
                    return null;
            }
        }

        private static JObject BuildProjectInfo()
        {
            string dataPath = Application.dataPath ?? string.Empty;
            string projectRoot = dataPath.Length > 0 ? Path.GetFullPath(Path.Combine(dataPath, "..")) : string.Empty;
            return new JObject
            {
                ["projectName"] = Path.GetFileName(projectRoot),
                ["projectPath"] = projectRoot,
                ["unityVersion"] = Application.unityVersion,
                ["runtime"] = McpCompat.RuntimeKind,
                ["runtimeDescription"] = McpCompat.RuntimeDescription,
                ["platform"] = Application.platform.ToString(),
                ["productName"] = Application.productName,
                ["companyName"] = Application.companyName,
                ["packageVersion"] = McpCompat.PackageVersion,
                ["dataPath"] = dataPath
            };
        }

        private static JObject BuildStatus(McpServerHost host)
        {
            var obj = new JObject
            {
                ["running"] = host != null && host.IsRunning,
                ["port"] = host != null ? host.Port : 0,
                ["unityVersion"] = Application.unityVersion,
                ["runtime"] = McpCompat.RuntimeKind,
                ["packageVersion"] = McpCompat.PackageVersion,
                ["sessionCount"] = host != null && host.Sessions != null ? host.Sessions.Count : 0,
                ["toolCount"] = host != null && host.Registry != null ? host.Registry.GetExposedTools().Count : 0,
                ["groups"] = host != null && host.Registry != null ? new JArray(host.Registry.GetGroups()) : new JArray()
            };
            return obj;
        }

        private static JObject BuildScenes()
        {
            var buildScenes = new JArray();
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
            for (int i = 0; i < scenes.Length; i++)
            {
                buildScenes.Add(new JObject
                {
                    ["path"] = scenes[i].path,
                    ["name"] = Path.GetFileNameWithoutExtension(scenes[i].path),
                    ["enabled"] = scenes[i].enabled,
                    ["exists"] = File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenes[i].path)))
                });
            }
            var openScenes = new JArray();
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                openScenes.Add(new JObject
                {
                    ["name"] = scene.name,
                    ["path"] = scene.path,
                    ["isActive"] = SceneManager.GetActiveScene() == scene,
                    ["isDirty"] = scene.isDirty,
                    ["rootCount"] = scene.rootCount
                });
            }
            Scene active = SceneManager.GetActiveScene();
            return new JObject
            {
                ["buildScenes"] = buildScenes,
                ["openScenes"] = openScenes,
                ["activeScene"] = new JObject
                {
                    ["name"] = active.name,
                    ["path"] = active.path ?? string.Empty,
                    ["isDirty"] = active.isDirty
                }
            };
        }

        private static JObject BuildActiveScene()
        {
            Scene active = SceneManager.GetActiveScene();
            var roots = new JArray();
            if (active.IsValid())
            {
                GameObject[] rootObjects = active.GetRootGameObjects();
                for (int i = 0; i < rootObjects.Length; i++)
                {
                    roots.Add(new JObject
                    {
                        ["name"] = rootObjects[i].name,
                        ["activeSelf"] = rootObjects[i].activeSelf,
                        ["childCount"] = rootObjects[i].transform.childCount,
                        ["components"] = new JArray(rootObjects[i].GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name))
                    });
                }
            }
            return new JObject
            {
                ["name"] = active.name,
                ["path"] = active.path ?? string.Empty,
                ["isDirty"] = active.isDirty,
                ["rootCount"] = roots.Count,
                ["roots"] = roots
            };
        }

        private static JObject BuildScripts()
        {
            string[] guids = AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" });
            Array.Sort(guids, StringComparer.Ordinal);
            var files = new JArray();
            int limit = Math.Min(guids.Length, 500);
            for (int i = 0; i < limit; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!string.IsNullOrEmpty(path))
                {
                    files.Add(path);
                }
            }
            return new JObject
            {
                ["total"] = guids.Length,
                ["truncated"] = guids.Length > limit,
                ["scripts"] = files
            };
        }

        private static JObject BuildConsole()
        {
            List<McpConsoleEntry> entries = McpConsoleBuffer.Snapshot(100);
            var array = new JArray();
            for (int i = 0; i < entries.Count; i++)
            {
                McpConsoleEntry entry = entries[i];
                array.Add(new JObject
                {
                    ["type"] = entry.Type,
                    ["message"] = entry.Message,
                    ["stackTrace"] = entry.StackTrace,
                    ["timestampUtc"] = entry.TimestampUtc.ToString("o"),
                    ["count"] = entry.Count
                });
            }
            return new JObject
            {
                ["count"] = array.Count,
                ["entries"] = array
            };
        }

        private static JObject BuildSceneHierarchy(string sceneNameOrPath)
        {
            if (string.IsNullOrEmpty(sceneNameOrPath))
            {
                return null;
            }
            string scenePath = null;
            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && (string.Equals(active.name, sceneNameOrPath, StringComparison.OrdinalIgnoreCase) || string.Equals(active.path, sceneNameOrPath, StringComparison.OrdinalIgnoreCase)))
            {
                scenePath = active.path;
            }
            else
            {
                EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
                for (int i = 0; i < scenes.Length; i++)
                {
                    string candidatePath = scenes[i].path;
                    if (string.Equals(Path.GetFileNameWithoutExtension(candidatePath), sceneNameOrPath, StringComparison.OrdinalIgnoreCase) || string.Equals(candidatePath, sceneNameOrPath, StringComparison.OrdinalIgnoreCase))
                    {
                        scenePath = candidatePath;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(scenePath))
            {
                string[] found = AssetDatabase.FindAssets(sceneNameOrPath + " t:Scene");
                for (int i = 0; i < found.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(found[i]);
                    if (string.Equals(Path.GetFileNameWithoutExtension(path), sceneNameOrPath, StringComparison.OrdinalIgnoreCase))
                    {
                        scenePath = path;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(scenePath))
            {
                return null;
            }
            Scene scene = SceneManager.GetSceneByPath(scenePath);
            bool wasLoaded = scene.IsValid() && scene.isLoaded;
            if (!wasLoaded)
            {
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                if (!scene.IsValid())
                {
                    return null;
                }
            }
            try
            {
                var roots = new JArray();
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    roots.Add(BuildTransformNode(root.transform));
                }
                return new JObject
                {
                    ["name"] = scene.name,
                    ["path"] = scene.path,
                    ["roots"] = roots
                };
            }
            finally
            {
                if (!wasLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        private static JObject BuildTransformNode(Transform transform)
        {
            var children = new JArray();
            for (int i = 0; i < transform.childCount; i++)
            {
                children.Add(BuildTransformNode(transform.GetChild(i)));
            }
            return new JObject
            {
                ["name"] = transform.name,
                ["activeSelf"] = transform.gameObject.activeSelf,
                ["children"] = children
            };
        }

        private static bool TryReadProjectTextFile(string relativePath, out string text, out string error)
        {
            text = null;
            error = null;
            if (string.IsNullOrEmpty(relativePath))
            {
                error = "Missing file path";
                return false;
            }
            string normalized = relativePath.Replace('\\', '/').TrimStart('/');
            if (normalized.Contains("..") || normalized.Contains(":"))
            {
                error = "Invalid file path";
                return false;
            }
            if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "Assets/" + normalized;
            }
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string fullPath = Path.GetFullPath(Path.Combine(projectRoot, normalized));
            string assetsRoot = Path.GetFullPath(Application.dataPath);
            if (!fullPath.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase))
            {
                error = "File path must be under Assets";
                return false;
            }
            if (!File.Exists(fullPath))
            {
                error = "File not found: " + normalized;
                return false;
            }
            FileInfo info = new FileInfo(fullPath);
            if (info.Length > 512 * 1024)
            {
                error = "File exceeds 512 KiB resource limit";
                return false;
            }
            byte[] bytes = File.ReadAllBytes(fullPath);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == 0)
                {
                    error = "Binary files are not supported as resources";
                    return false;
                }
            }
            text = Encoding.UTF8.GetString(bytes);
            return true;
        }

        public static JArray ListPrompts()
        {
            return new JArray
            {
                new JObject
                {
                    ["name"] = "create_script",
                    ["description"] = "Draft a C# script in the Unity project using the Unity MCP script tools.",
                    ["arguments"] = new JArray
                    {
                        new JObject { ["name"] = "path", ["description"] = "Asset path such as Assets/Scripts/MyBehaviour.cs", ["required"] = true },
                        new JObject { ["name"] = "description", ["description"] = "What the script should do", ["required"] = false },
                        new JObject { ["name"] = "namespace", ["description"] = "Optional C# namespace", ["required"] = false }
                    }
                },
                new JObject
                {
                    ["name"] = "fix_console_errors",
                    ["description"] = "Inspect the Unity console and fix compile or runtime errors.",
                    ["arguments"] = new JArray
                    {
                        new JObject { ["name"] = "limit", ["description"] = "Maximum number of error entries to inspect", ["required"] = false }
                    }
                },
                new JObject
                {
                    ["name"] = "edit_scene",
                    ["description"] = "Perform a described edit in the currently open Unity scene.",
                    ["arguments"] = new JArray
                    {
                        new JObject { ["name"] = "instruction", ["description"] = "Desired scene change", ["required"] = true }
                    }
                },
                new JObject
                {
                    ["name"] = "run_tests",
                    ["description"] = "Run Unity Test Framework EditMode tests and summarize results.",
                    ["arguments"] = new JArray
                    {
                        new JObject { ["name"] = "mode", ["description"] = "EditMode or PlayMode", ["required"] = false },
                        new JObject { ["name"] = "filter", ["description"] = "Optional test name filter", ["required"] = false }
                    }
                },
                new JObject
                {
                    ["name"] = "explain_project",
                    ["description"] = "Summarize the Unity project structure using MCP resources and read-only tools.",
                    ["arguments"] = new JArray
                    {
                        new JObject { ["name"] = "focus", ["description"] = "Optional area to focus on, e.g. rendering or gameplay", ["required"] = false }
                    }
                }
            };
        }

        public static bool TryGetPrompt(string name, JObject arguments, out JObject result, out string error, out int errorCode)
        {
            result = null;
            error = null;
            errorCode = 0;
            JObject args = arguments ?? new JObject();
            string text;
            string description;
            switch (name)
            {
                case "create_script":
                    {
                        string path = args.Value<string>("path");
                        if (string.IsNullOrEmpty(path))
                        {
                            error = "Missing required argument: path";
                            errorCode = -32602;
                            return false;
                        }
                        string desc = args.Value<string>("description") ?? "a C# MonoBehaviour script";
                        string ns = args.Value<string>("namespace");
                        description = "Create a Unity C# script";
                        text = "Create the script " + path + " for this Unity project. " + (string.IsNullOrEmpty(ns) ? string.Empty : "Use namespace " + ns + ". ") +
                            "Purpose: " + desc + ". Use manage_script to create it, then validate_script to confirm there are no compile errors.";
                        break;
                    }
                case "fix_console_errors":
                    {
                        string limit = args.Value<string>("limit") ?? "20";
                        description = "Fix Unity console errors";
                        text = "Call read_console with action get and types [\"Error\",\"Exception\"] (limit " + limit + "), diagnose the root causes, apply fixes with script_apply_edits or manage_script, " +
                            "then refresh_unity and validate_script. Summarize what you changed.";
                        break;
                    }
                case "edit_scene":
                    {
                        string instruction = args.Value<string>("instruction");
                        if (string.IsNullOrEmpty(instruction))
                        {
                            error = "Missing required argument: instruction";
                            errorCode = -32602;
                            return false;
                        }
                        description = "Edit the active Unity scene";
                        text = "In the currently open Unity scene, perform this edit: " + instruction +
                            ". Inspect the scene with manage_scene before changing objects, use manage_gameobject or manage_prefab, and save the scene when done.";
                        break;
                    }
                case "run_tests":
                    {
                        string mode = args.Value<string>("mode") ?? "EditMode";
                        string filter = args.Value<string>("filter");
                        description = "Run Unity tests through the MCP bridge";
                        text = "Call run_tests with mode \"" + mode + "\"" + (string.IsNullOrEmpty(filter) ? string.Empty : " and filter \"" + filter + "\"") +
                            " and poll get_test_job until the job finishes. Report failed test names and error messages.";
                        break;
                    }
                case "explain_project":
                    {
                        string focus = args.Value<string>("focus") ?? "overall structure";
                        description = "Explain the Unity project";
                        text = "Read the resources " + ProjectInfoUri + ", " + ScenesUri + ", " + ScriptsUri + " and " + ConsoleUri +
                            " and summarize this Unity project with a focus on: " + focus + ".";
                        break;
                    }
                default:
                    error = "Unknown prompt: " + name;
                    errorCode = -32602;
                    return false;
            }
            result = new JObject
            {
                ["description"] = description,
                ["messages"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JObject
                        {
                            ["type"] = "text",
                            ["text"] = text
                        }
                    }
                }
            };
            return true;
        }
    }

    public sealed class McpConsoleEntry
    {
        public string Type;
        public string Message;
        public string StackTrace;
        public DateTime TimestampUtc;
        public int Count;
    }

    /// <summary>Thread-safe ring buffer of Unity console messages for read_console and the console resource.</summary>
    public static class McpConsoleBuffer
    {
        private const int Capacity = 400;
        private static readonly object Sync = new object();
        private static readonly List<McpConsoleEntry> Entries = new List<McpConsoleEntry>();
        private static readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
        private static bool _hooked;

        public static void Initialize()
        {
            if (_hooked)
            {
                return;
            }
            Application.logMessageReceivedThreaded -= OnLog;
            Application.logMessageReceivedThreaded += OnLog;
            _hooked = true;
        }

        public static void Shutdown()
        {
            if (!_hooked)
            {
                return;
            }
            Application.logMessageReceivedThreaded -= OnLog;
            _hooked = false;
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Entries.Clear();
                Seen.Clear();
            }
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            string normalizedType;
            switch (type)
            {
                case LogType.Warning: normalizedType = "Warning"; break;
                case LogType.Error: normalizedType = "Error"; break;
                case LogType.Exception: normalizedType = "Exception"; break;
                case LogType.Assert: normalizedType = "Assert"; break;
                default: normalizedType = "Log"; break;
            }
            string key = normalizedType + "|" + condition;
            lock (Sync)
            {
                for (int i = Entries.Count - 1; i >= 0 && i >= Entries.Count - 20; i--)
                {
                    McpConsoleEntry existing = Entries[i];
                    if (existing.Type == normalizedType && existing.Message == condition)
                    {
                        existing.Count++;
                        existing.TimestampUtc = DateTime.UtcNow;
                        return;
                    }
                }
                Entries.Add(new McpConsoleEntry
                {
                    Type = normalizedType,
                    Message = condition ?? string.Empty,
                    StackTrace = stackTrace ?? string.Empty,
                    TimestampUtc = DateTime.UtcNow,
                    Count = 1
                });
                if (Entries.Count > Capacity)
                {
                    Entries.RemoveAt(0);
                }
                Seen.Add(key);
                if (Seen.Count > Capacity * 4)
                {
                    Seen.Clear();
                }
            }
        }

        public static List<McpConsoleEntry> Snapshot(int max)
        {
            lock (Sync)
            {
                int take = Math.Min(max <= 0 ? Entries.Count : max, Entries.Count);
                return Entries.Skip(Entries.Count - take).ToList();
            }
        }

        public static List<McpConsoleEntry> Query(int count, string[] types, bool includeStackTrace)
        {
            lock (Sync)
            {
                IEnumerable<McpConsoleEntry> query = Entries;
                if (types != null && types.Length > 0)
                {
                    var set = new HashSet<string>(types, StringComparer.OrdinalIgnoreCase);
                    query = query.Where(e => set.Contains(e.Type));
                }
                List<McpConsoleEntry> list = query.ToList();
                if (count > 0 && list.Count > count)
                {
                    list = list.Skip(list.Count - count).ToList();
                }
                return list;
            }
        }
    }
}
