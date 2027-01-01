using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor
{
    public static class EditorTools
    {
        [McpTool("manage_editor", Description = "Inspect and control the Unity Editor: state, version/runtime info, play mode, selection, tags/layers and compilation reports.", Groups = new[] { "core" })]
        public static JObject manage_editor(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_state":
                    return GetState(ctx);
                case "get_version":
                    return ToolResult.Success("Editor version info", BuildVersionInfo());
                case "get_play_mode":
                    return ToolResult.Success("Play mode state", BuildPlayModeInfo());
                case "set_play_mode":
                    return SetPlayMode(args);
                case "play":
                    return PlayModeCommand(args, "play");
                case "pause":
                    return PlayModeCommand(args, "pause");
                case "step":
                    return StepPlayMode();
                case "stop":
                    return PlayModeCommand(args, "stop");
                case "get_selection":
                    return GetSelection();
                case "set_selection":
                    return SetSelection(args);
                case "list_tags_layers":
                    return ListTagsLayers();
                case "add_tag":
                    return AddTag(args);
                case "add_layer":
                    return AddLayer(args);
                case "get_compilation_report":
                    return GetCompilationReport();
                default:
                    return ToolResult.Error("Unknown action for manage_editor: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_editor_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Inspect and control the Unity Editor state.",
                new[] { "get_state", "get_version", "get_play_mode", "set_play_mode", "play", "pause", "step", "stop", "get_selection", "set_selection", "list_tags_layers", "add_tag", "add_layer", "get_compilation_report" },
                ToolSchemaBuilder.Prop("state", ToolSchemaBuilder.String("Target play mode state for set_play_mode", "play", "pause", "stop")),
                ToolSchemaBuilder.Prop("paths", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("GameObject path"), "GameObject paths for set_selection")),
                ToolSchemaBuilder.Prop("wait_for_completion", ToolSchemaBuilder.Boolean("For play/pause/stop: wait (bounded) until the Editor reaches the target state")),
                ToolSchemaBuilder.Prop("timeoutSeconds", ToolSchemaBuilder.Integer("Timeout in seconds when wait_for_completion is true (default 5, max 30)")),
                ToolSchemaBuilder.Prop("tag", ToolSchemaBuilder.String("Tag name for add_tag")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Tag or layer name (alias for add_tag)")),
                ToolSchemaBuilder.Prop("layerName", ToolSchemaBuilder.String("Layer name for add_layer")));
        }

        private static JObject GetState(McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            JObject data = BuildVersionInfo();
            data["isPlaying"] = EditorApplication.isPlaying;
            data["isPaused"] = EditorApplication.isPaused;
            data["isCompiling"] = McpCompileTracker.IsCompiling;
            data["isUpdating"] = EditorApplication.isUpdating;
            data["isBatchMode"] = Application.isBatchMode;
            data["lastCompileUtc"] = McpCompileTracker.LastCompileUtc;
            Scene active = SceneManager.GetActiveScene();
            data["activeScene"] = new JObject
            {
                ["name"] = active.name,
                ["path"] = active.path ?? string.Empty,
                ["isDirty"] = active.IsValid() && active.isDirty
            };
            data["selectionCount"] = Selection.objects.Length;
            data["server"] = host != null ? host.BuildStatusJson() : new JObject();
            return ToolResult.Success("Editor state", data);
        }

        private static JObject BuildVersionInfo()
        {
            return new JObject
            {
                ["unityVersion"] = Application.unityVersion,
                ["runtime"] = McpCompat.RuntimeKind,
                ["runtimeDescription"] = McpCompat.RuntimeDescription,
                ["isCoreClr"] = McpCompat.IsCoreClr,
                ["platform"] = Application.platform.ToString(),
                ["packageVersion"] = McpCompat.PackageVersion,
                ["projectPath"] = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..")),
                ["companyName"] = Application.companyName,
                ["productName"] = Application.productName
            };
        }

        private static JObject BuildPlayModeInfo()
        {
            return new JObject
            {
                ["isPlaying"] = EditorApplication.isPlaying,
                ["isPaused"] = EditorApplication.isPaused,
                ["isPlayingOrWillChangePlaymode"] = EditorApplication.isPlayingOrWillChangePlaymode
            };
        }

        private static JObject SetPlayMode(JObject args)
        {
            string state = (ToolArgs.GetString(args, "state", string.Empty) ?? string.Empty).Trim().ToLowerInvariant();
            if (state == "play")
            {
                EditorApplication.isPlaying = true;
                return ToolResult.Success("Entered play mode", BuildPlayModeInfo());
            }
            if (state == "pause")
            {
                EditorApplication.isPaused = true;
                return ToolResult.Success("Paused play mode", BuildPlayModeInfo());
            }
            if (state == "stop")
            {
                EditorApplication.isPlaying = false;
                EditorApplication.isPaused = false;
                return ToolResult.Success("Stopped play mode", BuildPlayModeInfo());
            }
            return ToolResult.Error("Invalid state for set_play_mode; expected play, pause or stop", null, "invalid_params");
        }

        private static JObject PlayModeCommand(JObject args, string command)
        {
            if (command == "play")
            {
                if (!EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorApplication.isPlaying = true;
                }
            }
            else if (command == "pause")
            {
                if (!EditorApplication.isPlaying)
                {
                    return ToolResult.Error("Cannot pause: Editor is not in play mode", BuildPlayModeInfo(), "invalid_state");
                }
                EditorApplication.isPaused = true;
            }
            else if (command == "stop")
            {
                if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorApplication.isPlaying = false;
                    EditorApplication.isPaused = false;
                }
            }

            bool wait = ToolArgs.GetBool(args, "wait_for_completion", false);
            int timeoutSeconds = ToolArgs.GetInt(args, "timeoutSeconds", 5);
            if (timeoutSeconds < 1)
            {
                timeoutSeconds = 1;
            }
            if (timeoutSeconds > 30)
            {
                timeoutSeconds = 30;
            }
            bool completed = IsPlayModeTargetReached(command);
            long waitedMs = 0;
            if (wait && !completed)
            {
                Stopwatch watch = Stopwatch.StartNew();
                long timeoutMs = timeoutSeconds * 1000L;
                while (watch.ElapsedMilliseconds < timeoutMs)
                {
                    if (IsPlayModeTargetReached(command))
                    {
                        completed = true;
                        break;
                    }
                    try
                    {
                        EditorApplication.Step();
                    }
                    catch
                    {
                    }
                    Thread.Sleep(10);
                }
                watch.Stop();
                waitedMs = watch.ElapsedMilliseconds;
                completed = IsPlayModeTargetReached(command);
            }

            JObject data = BuildPlayModeInfo();
            data["command"] = command;
            data["waitForCompletion"] = wait;
            data["completed"] = completed;
            data["waitedMs"] = waitedMs;
            string message;
            if (!wait)
            {
                message = "Play mode command issued: " + command;
            }
            else if (completed)
            {
                message = "Play mode command completed: " + command;
            }
            else
            {
                message = "Play mode command issued: " + command + " (target state not reached within " + timeoutSeconds + "s)";
            }
            return ToolResult.Success(message, data);
        }

        private static bool IsPlayModeTargetReached(string command)
        {
            if (command == "play")
            {
                return EditorApplication.isPlaying;
            }
            if (command == "pause")
            {
                return EditorApplication.isPaused;
            }
            return !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private static JObject StepPlayMode()
        {
            if (!EditorApplication.isPlaying)
            {
                return ToolResult.Error("Cannot step: Editor is not in play mode", BuildPlayModeInfo(), "invalid_state");
            }
            try
            {
                EditorApplication.Step();
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to step play mode: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            JObject data = BuildPlayModeInfo();
            data["command"] = "step";
            data["stepped"] = true;
            return ToolResult.Success("Stepped one frame in play mode", data);
        }

        private static SerializedObject LoadTagManager()
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (assets == null || assets.Length == 0)
            {
                return null;
            }
            return new SerializedObject(assets[0]);
        }

        private static List<string> ReadTagNames(SerializedObject tagManager)
        {
            var names = new List<string>();
            SerializedProperty tagsProp = tagManager != null ? tagManager.FindProperty("tags") : null;
            if (tagsProp != null && tagsProp.isArray)
            {
                for (int i = 0; i < tagsProp.arraySize; i++)
                {
                    string value = tagsProp.GetArrayElementAtIndex(i).stringValue;
                    if (!string.IsNullOrEmpty(value))
                    {
                        names.Add(value);
                    }
                }
            }
            if (names.Count == 0)
            {
                string[] builtin = UnityEditorInternal.InternalEditorUtility.tags;
                if (builtin != null)
                {
                    names.AddRange(builtin);
                }
            }
            return names;
        }

        private static JObject ListTagsLayers()
        {
            SerializedObject tagManager = LoadTagManager();
            List<string> tags = ReadTagNames(tagManager);
            SerializedProperty layersProp = tagManager != null ? tagManager.FindProperty("layers") : null;
            var layers = new JArray();
            for (int i = 0; i < 32; i++)
            {
                string layerName = LayerMask.LayerToName(i) ?? string.Empty;
                if (string.IsNullOrEmpty(layerName) && layersProp != null && layersProp.isArray && i < layersProp.arraySize)
                {
                    layerName = layersProp.GetArrayElementAtIndex(i).stringValue ?? string.Empty;
                }
                layers.Add(new JObject
                {
                    ["index"] = i,
                    ["name"] = layerName,
                    ["builtin"] = i < 8,
                    ["isEmpty"] = string.IsNullOrEmpty(layerName)
                });
            }
            return ToolResult.Success("Tags and layers", new JObject
            {
                ["tags"] = new JArray(tags),
                ["tagCount"] = tags.Count,
                ["layers"] = layers,
                ["layerCount"] = layers.Count,
                ["maxLayers"] = 32
            });
        }

        private static JObject AddTag(JObject args)
        {
            string tag = ToolArgs.GetString(args, "tag", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(tag))
            {
                return ToolResult.Error("Missing required argument: tag", null, "invalid_params");
            }
            tag = tag.Trim();
            if (tag.Length == 0 || tag.Length > 64 || tag.Any(char.IsWhiteSpace))
            {
                return ToolResult.Error("Invalid tag name; tags must be non-empty and contain no whitespace", new JObject { ["tag"] = tag }, "invalid_params");
            }
            SerializedObject tagManager = LoadTagManager();
            if (tagManager == null)
            {
                return ToolResult.Error("TagManager asset could not be loaded", null, "not_supported");
            }
            SerializedProperty tagsProp = tagManager.FindProperty("tags");
            if (tagsProp == null || !tagsProp.isArray)
            {
                return ToolResult.Error("TagManager tags property was not found", null, "not_supported");
            }
            List<string> existing = ReadTagNames(tagManager);
            if (existing.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
            {
                return ToolResult.Error("Tag already exists: " + tag, new JObject { ["tag"] = tag }, "already_exists");
            }
            int index = tagsProp.arraySize;
            tagsProp.InsertArrayElementAtIndex(index);
            tagsProp.GetArrayElementAtIndex(index).stringValue = tag;
            tagManager.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Tag added: " + tag, new JObject
            {
                ["tag"] = tag,
                ["added"] = true,
                ["tagCount"] = index + 1
            });
        }

        private static JObject AddLayer(JObject args)
        {
            string name = ToolArgs.GetString(args, "layerName", ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "layer", null)));
            if (string.IsNullOrEmpty(name))
            {
                return ToolResult.Error("Missing required argument: layerName", null, "invalid_params");
            }
            name = name.Trim();
            if (name.Length == 0 || name.Length > 64 || name.Any(char.IsWhiteSpace))
            {
                return ToolResult.Error("Invalid layer name; layers must be non-empty and contain no whitespace", new JObject { ["layerName"] = name }, "invalid_params");
            }
            SerializedObject tagManager = LoadTagManager();
            if (tagManager == null)
            {
                return ToolResult.Error("TagManager asset could not be loaded", null, "not_supported");
            }
            SerializedProperty layersProp = tagManager.FindProperty("layers");
            if (layersProp == null || !layersProp.isArray)
            {
                return ToolResult.Error("TagManager layers property was not found", null, "not_supported");
            }
            for (int i = 0; i < layersProp.arraySize; i++)
            {
                string current = layersProp.GetArrayElementAtIndex(i).stringValue ?? string.Empty;
                if (string.Equals(current, name, StringComparison.OrdinalIgnoreCase))
                {
                    return ToolResult.Error("Layer already exists: " + name, new JObject { ["layerName"] = name, ["layer"] = i }, "already_exists");
                }
            }
            int slot = -1;
            int start = Math.Min(8, layersProp.arraySize);
            for (int i = start; i < layersProp.arraySize; i++)
            {
                string current = layersProp.GetArrayElementAtIndex(i).stringValue ?? string.Empty;
                string runtimeName = LayerMask.LayerToName(i) ?? string.Empty;
                if (string.IsNullOrEmpty(current) && string.IsNullOrEmpty(runtimeName))
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
            {
                return ToolResult.Error("No free user layer slot available (layers 8-31 are full)", new JObject { ["layerName"] = name }, "limit_reached");
            }
            layersProp.GetArrayElementAtIndex(slot).stringValue = name;
            tagManager.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Layer added: " + name, new JObject
            {
                ["layerName"] = name,
                ["layer"] = slot,
                ["added"] = true
            });
        }

        private static JObject GetCompilationReport()
        {
            JObject report = McpCompileTracker.GetReport();
            report["isCompiling"] = McpCompileTracker.IsCompiling;
            report["lastCompileUtc"] = McpCompileTracker.LastCompileUtc;
            List<McpConsoleEntry> consoleErrors = McpConsoleBuffer.Query(100, new[] { "Error", "Exception", "Assert" }, true);
            var consoleArray = new JArray();
            for (int i = 0; i < consoleErrors.Count; i++)
            {
                McpConsoleEntry entry = consoleErrors[i];
                consoleArray.Add(new JObject
                {
                    ["type"] = entry.Type,
                    ["message"] = entry.Message,
                    ["stackTrace"] = entry.StackTrace,
                    ["timestampUtc"] = entry.TimestampUtc.ToString("o"),
                    ["count"] = entry.Count
                });
            }
            report["consoleErrors"] = consoleArray;
            report["consoleErrorCount"] = consoleArray.Count;
            return ToolResult.Success("Compilation report", report);
        }

        private static JObject GetSelection()
        {
            var items = new JArray();
            UnityEngine.Object[] selection = Selection.objects;
            for (int i = 0; i < selection.Length; i++)
            {
                UnityEngine.Object obj = selection[i];
                if (obj == null)
                {
                    continue;
                }
                GameObject go = obj as GameObject;
                Component comp = obj as Component;
                var item = new JObject
                {
                    ["type"] = obj.GetType().Name,
                    ["name"] = obj.name
                };
                if (go != null)
                {
                    item["path"] = ToolHelpers.GetTransformPath(go.transform);
                }
                else if (comp != null)
                {
                    item["path"] = ToolHelpers.GetTransformPath(comp.gameObject.transform);
                    item["gameObjectPath"] = ToolHelpers.GetTransformPath(comp.gameObject.transform);
                }
                else
                {
                    string assetPath = AssetDatabase.GetAssetPath(obj);
                    if (!string.IsNullOrEmpty(assetPath))
                    {
                        item["assetPath"] = assetPath;
                    }
                }
                items.Add(item);
            }
            return ToolResult.Success("Current selection", new JObject
            {
                ["count"] = items.Count,
                ["objects"] = items
            });
        }

        private static JObject SetSelection(JObject args)
        {
            string[] paths = ToolHelpers.GetStringArray(args, "paths") ?? new string[0];
            var selected = new List<UnityEngine.Object>();
            var missing = new JArray();
            for (int i = 0; i < paths.Length; i++)
            {
                string path = (paths[i] ?? string.Empty).Trim();
                if (path.Length == 0)
                {
                    continue;
                }
                GameObject go = ToolHelpers.FindGameObject(path);
                if (go != null)
                {
                    selected.Add(go);
                }
                else
                {
                    missing.Add(path);
                }
            }
            if (selected.Count == 0 && missing.Count > 0)
            {
                return ToolResult.Error("No matching GameObjects found for selection",
                    new JObject { ["notFound"] = missing }, "not_found");
            }
            Selection.objects = selected.ToArray();
            return ToolResult.Success("Selection updated", new JObject
            {
                ["selected"] = new JArray(selected.Select(o => o.name)),
                ["notFound"] = missing
            });
        }
    }
}
