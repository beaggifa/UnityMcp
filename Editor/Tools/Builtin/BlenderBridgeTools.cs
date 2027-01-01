using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Bridge to a running Blender instance with the BlenderMCP addon socket (127.0.0.1:9876).</summary>
    public static class BlenderBridgeTools
    {
        private const string DefaultHost = "127.0.0.1";
        private const int DefaultPort = 9876;
        private const int ConnectTimeoutSeconds = 3;

        private sealed class BlenderUnavailableException : Exception
        {
            public BlenderUnavailableException(string message) : base(message) { }
        }

        private sealed class BlenderCommandException : Exception
        {
            public BlenderCommandException(string message) : base(message) { }
        }

        [McpTool("blender_bridge", Description = "Bridge to a running Blender with the BlenderMCP addon: status, scene/object info, viewport screenshot, run Python in Blender, and import a model (export -> import -> place -> normalize).", Groups = new[] { "asset_gen" }, TimeoutSeconds = 300)]
        public static JObject blender_bridge(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "status";
            }
            int timeout = Mathf.Clamp(ToolArgs.GetInt(args, "timeout_seconds", ToolArgs.GetInt(args, "timeoutSeconds", 180)), 5, 3600);
            string host = ToolArgs.GetString(args, "host", DefaultHost);
            int port = Mathf.Clamp(ToolArgs.GetInt(args, "port", DefaultPort), 1, 65535);
            try
            {
                switch (action)
                {
                    case "status":
                        return Status(host, port, timeout);
                    case "scene_info":
                        return SceneInfo(host, port, timeout);
                    case "object_info":
                        return ObjectInfo(args, host, port, timeout);
                    case "screenshot":
                        return Screenshot(args, host, port, timeout);
                    case "run_python":
                        return RunPython(args, host, port, timeout);
                    case "import_model":
                        return ImportModel(args, host, port, timeout);
                    case "compare_screenshot":
                    case "setup_bloom":
                    case "check_updates":
                    case "sync_addon":
                        return ToolResult.Error("Action '" + action + "' is not supported by this build. Supported actions: status, scene_info, object_info, screenshot, run_python, import_model.", new JObject { ["action"] = action }, "not_supported");
                    default:
                        return ToolResult.Error("Unknown action for blender_bridge: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (BlenderUnavailableException ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["endpoint"] = host + ":" + port }, "blender_unavailable");
            }
            catch (BlenderCommandException ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["action"] = action }, "blender_command_failed");
            }
            catch (TimeoutException ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["action"] = action }, "timeout");
            }
            catch (Exception ex)
            {
                return ToolResult.Error("blender_bridge '" + action + "' failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject blender_bridge_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Bridge to a running Blender with the BlenderMCP addon.",
                new[] { "status", "scene_info", "object_info", "screenshot", "run_python", "import_model", "compare_screenshot", "setup_bloom", "check_updates", "sync_addon" },
                ToolSchemaBuilder.Prop("host", ToolSchemaBuilder.String("Blender addon host (default 127.0.0.1)")),
                ToolSchemaBuilder.Prop("port", ToolSchemaBuilder.Integer("Blender addon port (default 9876)")),
                ToolSchemaBuilder.Prop("timeout_seconds", ToolSchemaBuilder.Integer("Command timeout in seconds (default 180)")),
                ToolSchemaBuilder.Prop("object_name", ToolSchemaBuilder.String("Object name for object_info")),
                ToolSchemaBuilder.Prop("max_size", ToolSchemaBuilder.Integer("Viewport screenshot max dimension (default 1000)")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Optional Assets/ folder to copy the screenshot or imported model into")),
                ToolSchemaBuilder.Prop("code", ToolSchemaBuilder.String("Python code for run_python")),
                ToolSchemaBuilder.Prop("format", ToolSchemaBuilder.String("Export format for import_model", "glb", "fbx")),
                ToolSchemaBuilder.Prop("object_names", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Object name"), "Objects to export")),
                ToolSchemaBuilder.Prop("selection_only", ToolSchemaBuilder.Boolean("Export only selected objects")),
                ToolSchemaBuilder.Prop("apply_modifiers", ToolSchemaBuilder.Boolean("Apply modifiers on export (default true)")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Asset/object name for import_model")),
                ToolSchemaBuilder.Prop("target_size", ToolSchemaBuilder.Number("Target longest dimension after placement")),
                ToolSchemaBuilder.Prop("place_in_scene", ToolSchemaBuilder.Boolean("Instantiate into the active scene (default true)")),
                ToolSchemaBuilder.Prop("animation_type", ToolSchemaBuilder.String("ModelImporter animation type", "none", "legacy", "generic", "human")),
                ToolSchemaBuilder.Prop("auto_animate", ToolSchemaBuilder.Boolean("Set imported clips to loop and build a controller (default true)")),
                ToolSchemaBuilder.Prop("save_prefab", ToolSchemaBuilder.Boolean("Save the placed instance as a prefab")),
                ToolSchemaBuilder.Prop("ensure_bloom", ToolSchemaBuilder.Boolean("Requested bloom setup (not supported in this build)")),
                ToolSchemaBuilder.Prop("position", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number("Coordinate"), "World position for the placed instance")));
        }

        #region actions

        private static JObject Status(string host, int port, int timeout)
        {
            string endpoint = host + ":" + port;
            bool reachable = false;
            string error = null;
            JToken scene = null;
            try
            {
                scene = SendBlenderCommand(host, port, "get_scene_info", new JObject(), Math.Min(timeout, 10));
                reachable = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            var data = new JObject
            {
                ["blender_reachable"] = reachable,
                ["endpoint"] = endpoint,
                ["error"] = reachable ? JValue.CreateNull() : error,
                ["scene_name"] = scene != null ? scene["name"] : null,
                ["object_count"] = scene != null ? scene["object_count"] : null
            };
            return ToolResult.Success(reachable ? "Blender reachable." : "Blender not reachable.", data);
        }

        private static JObject SceneInfo(string host, int port, int timeout)
        {
            return ToolResult.Success("Retrieved Blender scene info.", SendBlenderCommand(host, port, "get_scene_info", new JObject(), timeout));
        }

        private static JObject ObjectInfo(JObject args, string host, int port, int timeout)
        {
            string objectName = ToolArgs.GetString(args, "object_name", ToolArgs.GetString(args, "objectName", ToolArgs.GetString(args, "name", null)));
            if (string.IsNullOrWhiteSpace(objectName))
            {
                return ToolResult.Error("'object_name' is required for object_info.", null, "invalid_params");
            }
            JToken info = SendBlenderCommand(host, port, "get_object_info", new JObject { ["name"] = objectName }, timeout);
            return ToolResult.Success("Retrieved info for '" + objectName + "'.", new JObject { ["object_name"] = objectName, ["info"] = info });
        }

        private static JObject Screenshot(JObject args, string host, int port, int timeout)
        {
            int maxSize = Mathf.Clamp(ToolArgs.GetInt(args, "max_size", ToolArgs.GetInt(args, "maxSize", 1000)), 64, 8192);
            string outputFolderArg = ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null));
            string assetFolder = null;
            if (!string.IsNullOrWhiteSpace(outputFolderArg))
            {
                assetFolder = ToolHelpers.NormalizeAssetPath(outputFolderArg.Trim());
                if (assetFolder == null)
                {
                    return ToolResult.Error("output_folder must be under Assets/ and cannot contain '..'", new JObject { ["output_folder"] = outputFolderArg }, "invalid_path");
                }
            }
            string dir = Path.Combine(ProjectRoot(), "Library", "BlenderBridge");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "blender_viewport_" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png").Replace('\\', '/');
            JToken result = SendBlenderCommand(host, port, "get_viewport_screenshot", new JObject
            {
                ["max_size"] = maxSize,
                ["filepath"] = file,
                ["format"] = "png"
            }, timeout);
            if (!File.Exists(file))
            {
                return ToolResult.Error("Blender did not write a screenshot to " + file, new JObject { ["response"] = result }, "blender_error");
            }
            string assetPath = null;
            if (assetFolder != null)
            {
                ToolHelpers.EnsureAssetFolder(assetFolder);
                assetPath = assetFolder.TrimEnd('/') + "/" + Path.GetFileName(file);
                File.Copy(file, ToolHelpers.AssetPathToFullPath(assetPath), true);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }
            var data = new JObject
            {
                ["path"] = file,
                ["fullPath"] = file,
                ["asset_path"] = assetPath,
                ["width"] = result != null ? result["width"] : null,
                ["height"] = result != null ? result["height"] : null,
                ["method"] = result != null ? result["method"] : null
            };
            return ToolResult.Success("Captured Blender viewport.", data);
        }

        private static JObject RunPython(JObject args, string host, int port, int timeout)
        {
            string code = ToolArgs.GetString(args, "code", null);
            if (string.IsNullOrWhiteSpace(code))
            {
                return ToolResult.Error("'code' is required for run_python.", null, "invalid_params");
            }
            JToken result = SendBlenderCommand(host, port, "execute_code", new JObject { ["code"] = code }, timeout);
            return ToolResult.Success("Executed Python in Blender.", new JObject { ["stdout"] = ExtractPythonStdout(result) });
        }

        private static string ExtractPythonStdout(JToken result)
        {
            if (result == null || result.Type == JTokenType.Null || result.Type == JTokenType.Undefined)
            {
                return string.Empty;
            }
            if (result.Type == JTokenType.String)
            {
                return result.Value<string>();
            }
            JObject obj = result as JObject;
            if (obj != null)
            {
                JToken inner = obj["result"] ?? obj["stdout"] ?? obj["output"];
                if (inner != null && inner.Type != JTokenType.Null && inner.Type != JTokenType.Undefined)
                {
                    return inner.Type == JTokenType.String ? inner.Value<string>() : inner.ToString(Formatting.None);
                }
                return obj.ToString(Formatting.None);
            }
            return result.ToString(Formatting.None);
        }

        private static JObject ImportModel(JObject args, string host, int port, int timeout)
        {
            string fmt = (ToolArgs.GetString(args, "format", "glb") ?? "glb").Trim().ToLowerInvariant();
            if (fmt != "glb" && fmt != "fbx")
            {
                return ToolResult.Error("'format' must be glb or fbx.", new JObject { ["format"] = fmt }, "invalid_params");
            }
            string[] names = ToolHelpers.GetStringArray(args, "object_names") ?? ToolHelpers.GetStringArray(args, "objectNames");
            if (names != null)
            {
                names = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
                if (names.Length == 0)
                {
                    names = null;
                }
            }
            bool selectionOnly = ToolArgs.GetBool(args, "selection_only", ToolArgs.GetBool(args, "selectionOnly", false));
            bool applyModifiers = ToolArgs.GetBool(args, "apply_modifiers", ToolArgs.GetBool(args, "applyModifiers", true));
            bool place = ToolArgs.GetBool(args, "place_in_scene", ToolArgs.GetBool(args, "placeInScene", true));
            float targetSize = GetFloat(args, 0f, "target_size", "targetSize");
            string outputFolder = ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null));
            string animationType = ToolArgs.GetString(args, "animation_type", ToolArgs.GetString(args, "animationType", null));
            bool autoAnimate = ToolArgs.GetBool(args, "auto_animate", ToolArgs.GetBool(args, "autoAnimate", true));
            bool savePrefab = ToolArgs.GetBool(args, "save_prefab", ToolArgs.GetBool(args, "savePrefab", false));
            bool ensureBloom = ToolArgs.GetBool(args, "ensure_bloom", ToolArgs.GetBool(args, "ensureBloom", false));
            string name = ToolArgs.GetString(args, "name", null);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = names != null && names.Length == 1 ? names[0] : "BlenderModel";
            }
            name = SanitizeName(name);
            string exportDir = Path.Combine(Path.GetTempPath(), "UnityMcpBlenderBridge");
            Directory.CreateDirectory(exportDir);
            string exportPath = Path.Combine(exportDir, name + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + "." + fmt).Replace('\\', '/');
            try
            {
                string stdout;
                try
                {
                    JToken exportResult = SendBlenderCommand(host, port, "export_scene", new JObject
                    {
                        ["filepath"] = exportPath,
                        ["format"] = fmt,
                        ["object_names"] = names != null ? new JArray(names.Cast<object>().ToArray()) : new JArray(),
                        ["selection_only"] = selectionOnly,
                        ["apply_modifiers"] = applyModifiers
                    }, timeout);
                    if (exportResult is JObject && ((JObject)exportResult)["error"] != null)
                    {
                        throw new BlenderCommandException("Blender export_scene failed: " + exportResult["error"]);
                    }
                    stdout = exportResult != null ? exportResult.ToString(Formatting.None) : string.Empty;
                }
                catch (BlenderCommandException ex)
                {
                    if (ex.Message.IndexOf("Unknown command type", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        throw;
                    }
                    string script = BuildExportScript(exportPath, names, selectionOnly, applyModifiers, fmt);
                    JToken codeResult = SendBlenderCommand(host, port, "execute_code", new JObject { ["code"] = script }, timeout);
                    stdout = codeResult != null ? codeResult.ToString(Formatting.None) : string.Empty;
                }
                if (!File.Exists(exportPath))
                {
                    return ToolResult.Error("Blender did not produce " + exportPath + ". Blender output: " + ToolHelpers.Truncate(stdout, 800), new JObject { ["export_path"] = exportPath }, "blender_error");
                }
                JObject imported = AssetGenCompatTools.ImportModelFileCore(exportPath, name, outputFolder, targetSize, animationType, CancellationToken.None);
                if (!ToolResult.IsSuccess(imported))
                {
                    return imported;
                }
                JObject importData = imported["data"] as JObject ?? new JObject();
                string assetPath = importData.Value<string>("asset_path");
                var data = new JObject
                {
                    ["asset_path"] = assetPath,
                    ["asset_guid"] = importData["asset_guid"],
                    ["export_path"] = exportPath,
                    ["format"] = fmt,
                    ["blender_output"] = ToolHelpers.Truncate(stdout, 400),
                    ["placed"] = false
                };
                if (!place || string.IsNullOrEmpty(assetPath))
                {
                    return ToolResult.Success("Imported " + assetPath + " (not placed).", data);
                }
                if (fmt == "fbx" && autoAnimate)
                {
                    ConfigureFbxClipLooping(assetPath);
                }
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                if (prefab == null)
                {
                    data["note"] = "Asset has no GameObject root to instantiate.";
                    return ToolResult.Success("Imported " + assetPath + " but could not instantiate it.", data);
                }
                GameObject go = PrefabUtility.InstantiatePrefab(prefab) as GameObject ?? UnityEngine.Object.Instantiate(prefab);
                go.name = name;
                Undo.RegisterCreatedObjectUndo(go, "Import from Blender");
                go.transform.position = ParsePosition(args["position"]);
                float scaleFactor = 1f;
                if (targetSize > 0f && TryGetWorldBounds(go, out Bounds b0))
                {
                    float maxDim = Mathf.Max(b0.size.x, Mathf.Max(b0.size.y, b0.size.z));
                    if (maxDim > 0.0001f)
                    {
                        scaleFactor = targetSize / maxDim;
                        go.transform.localScale *= scaleFactor;
                    }
                }
                EditorSceneManager.MarkSceneDirty(go.scene);
                Selection.activeGameObject = go;
                data["placed"] = true;
                data["game_object"] = go.name;
                data["scene"] = go.scene.name;
                data["scale_factor_applied"] = scaleFactor;
                if (TryGetWorldBounds(go, out Bounds b1))
                {
                    data["bounds_size"] = ToolHelpers.ToVector3Token(b1.size);
                    data["bounds_center"] = ToolHelpers.ToVector3Token(b1.center);
                }
                if (autoAnimate)
                {
                    JObject animation = SetupAnimation(go, assetPath, name);
                    if (animation != null)
                    {
                        data["animation"] = animation;
                    }
                }
                if (savePrefab)
                {
                    data["prefab_path"] = SavePrefab(go, assetPath, name);
                }
                if (ensureBloom)
                {
                    data["bloom"] = new JObject { ["supported"] = false, ["note"] = "ensure_bloom is not supported by this build; skipped." };
                }
                return ToolResult.Success("Imported " + assetPath + " and placed '" + go.name + "' in the scene.", data);
            }
            finally
            {
                try { if (File.Exists(exportPath)) File.Delete(exportPath); } catch { }
            }
        }

        #endregion

        #region Blender socket

        private static JToken SendBlenderCommand(string host, int port, string type, JObject parameters, int timeoutSeconds)
        {
            Task<JToken> task = Task.Run(() => SendBlenderCommandBlocking(host, port, type, parameters, timeoutSeconds));
            try
            {
                if (!task.Wait(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds) + 5)))
                {
                    throw new TimeoutException("Timed out after " + timeoutSeconds + "s waiting for Blender to answer '" + type + "'.");
                }
            }
            catch (AggregateException ex)
            {
                Exception inner = ex.GetBaseException();
                if (inner is BlenderUnavailableException || inner is BlenderCommandException || inner is TimeoutException)
                {
                    throw inner;
                }
                throw new IOException(inner.Message, inner);
            }
            return task.Result;
        }

        private static JToken SendBlenderCommandBlocking(string host, int port, string type, JObject parameters, int timeoutSeconds)
        {
            var request = new JObject { ["type"] = type, ["params"] = parameters ?? new JObject() };
            byte[] payload = Encoding.UTF8.GetBytes(request.ToString(Formatting.None));
            using (var client = new TcpClient())
            {
                IAsyncResult connect = client.BeginConnect(host, port, null, null);
                if (!connect.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(ConnectTimeoutSeconds)) || !client.Connected)
                {
                    throw new BlenderUnavailableException(
                        "Blender addon not reachable at " + host + ":" + port + ". Start Blender and press 'Connect to MCP server' in the BlenderMCP sidebar (N panel).");
                }
                client.EndConnect(connect);
                using (NetworkStream stream = client.GetStream())
                {
                    stream.ReadTimeout = Math.Max(1, timeoutSeconds) * 1000;
                    stream.WriteTimeout = Math.Max(1, timeoutSeconds) * 1000;
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[65536];
                        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
                        while (true)
                        {
                            int n;
                            try
                            {
                                n = stream.Read(chunk, 0, chunk.Length);
                            }
                            catch (IOException ex)
                            {
                                throw new TimeoutException("Timed out after " + timeoutSeconds + "s waiting for Blender to answer '" + type + "'.", ex);
                            }
                            if (n <= 0)
                            {
                                break;
                            }
                            buffer.Write(chunk, 0, n);
                            JObject parsed;
                            if (TryParseBlenderResponse(buffer.GetBuffer(), (int)buffer.Length, out parsed))
                            {
                                return UnwrapBlenderResponse(parsed, type);
                            }
                            if (DateTime.UtcNow > deadline)
                            {
                                throw new TimeoutException("Timed out after " + timeoutSeconds + "s waiting for Blender to answer '" + type + "'.");
                            }
                        }
                        JObject final;
                        if (TryParseBlenderResponse(buffer.GetBuffer(), (int)buffer.Length, out final))
                        {
                            return UnwrapBlenderResponse(final, type);
                        }
                        throw new IOException("Blender closed the connection before a complete response to '" + type + "' arrived.");
                    }
                }
            }
        }

        private static bool TryParseBlenderResponse(byte[] buffer, int length, out JObject obj)
        {
            try
            {
                obj = JObject.Parse(Encoding.UTF8.GetString(buffer, 0, length));
                return true;
            }
            catch
            {
                obj = null;
                return false;
            }
        }

        private static JToken UnwrapBlenderResponse(JObject response, string type)
        {
            string status = response != null ? response.Value<string>("status") : null;
            if (string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            {
                return response["result"] ?? new JObject();
            }
            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                throw new BlenderCommandException("Blender '" + type + "' failed: " + (response.Value<string>("message") ?? "unknown error"));
            }
            throw new InvalidDataException("Blender returned an invalid status '" + (status ?? "(none)") + "' for '" + type + "'.");
        }

        private static string BuildExportScript(string outPath, string[] names, bool selectionOnly, bool applyModifiers, string fmt)
        {
            var config = new JObject
            {
                ["out"] = outPath,
                ["names"] = names != null ? new JArray(names.Cast<object>().ToArray()) : new JArray(),
                ["selection_only"] = selectionOnly,
                ["apply_modifiers"] = applyModifiers,
                ["format"] = fmt
            };
            string configLiteral = JsonConvert.ToString(config.ToString(Formatting.None));
            const string template = @"
import bpy, os, json
cfg = json.loads(__CFG__)
out = cfg['out']
names = cfg['names']
selection_only = cfg['selection_only']
apply_mods = cfg['apply_modifiers']
fmt = cfg['format']
os.makedirs(os.path.dirname(out), exist_ok=True)
try:
    if bpy.context.object and bpy.context.object.mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')
except Exception:
    pass
use_sel = False
if names:
    missing = [n for n in names if bpy.data.objects.get(n) is None]
    if missing:
        raise Exception('Objects not found in Blender: ' + ', '.join(missing))
    bpy.ops.object.select_all(action='DESELECT')
    for n in names:
        o = bpy.data.objects[n]
        o.select_set(True)
        for c in o.children_recursive:
            c.select_set(True)
    bpy.context.view_layer.objects.active = bpy.data.objects[names[0]]
    use_sel = True
elif selection_only:
    if not bpy.context.selected_objects:
        raise Exception('Nothing is selected in Blender and no object_names were given.')
    use_sel = True
if fmt == 'glb':
    bpy.ops.export_scene.gltf(filepath=out, export_format='GLB', use_selection=use_sel,
                              use_active_scene=True, export_apply=apply_mods,
                              export_animations=True, export_skins=True, export_morph=True,
                              export_yup=True)
else:
    bpy.ops.export_scene.fbx(filepath=out, use_selection=use_sel, apply_unit_scale=True,
                             bake_space_transform=apply_mods, use_mesh_modifiers=apply_mods,
                             path_mode='COPY', embed_textures=True)
print(json.dumps({'path': out, 'bytes': os.path.getsize(out), 'selection_only': use_sel,
                  'exported': [o.name for o in (bpy.context.selected_objects if use_sel else bpy.context.scene.objects)]}))
";
            string body = template.Replace("\r\n", "\n");
            int at = body.IndexOf("__CFG__", StringComparison.Ordinal);
            return body.Substring(0, at) + configLiteral + body.Substring(at + "__CFG__".Length);
        }

        #endregion

        #region model placement helpers

        private static float GetFloat(JObject args, float defaultValue, params string[] keys)
        {
            if (args == null)
            {
                return defaultValue;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                JToken token = args[keys[i]];
                if (token != null && token.Type != JTokenType.Null)
                {
                    try { return token.Value<float>(); }
                    catch { return defaultValue; }
                }
            }
            return defaultValue;
        }

        private static string SanitizeName(string name)
        {
            string result = string.IsNullOrWhiteSpace(name) ? "BlenderModel" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                result = result.Replace(c, '_');
            }
            result = result.Replace('/', '_').Replace('\\', '_');
            if (result.Length == 0 || result == "." || result == "..")
            {
                result = "BlenderModel";
            }
            return result;
        }

        private static string ProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        private static Vector3 ParsePosition(JToken token)
        {
            Vector3 value;
            if (token != null && ToolHelpers.TryVector3(token, out value))
            {
                return value;
            }
            return Vector3.zero;
        }

        private static bool TryGetWorldBounds(GameObject go, out Bounds bounds)
        {
            bool has = false;
            bounds = new Bounds(go.transform.position, Vector3.zero);
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null)
                {
                    continue;
                }
                if (!has)
                {
                    bounds = renderers[i].bounds;
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(renderers[i].bounds);
                }
            }
            return has;
        }

        private static void ConfigureFbxClipLooping(string assetPath)
        {
            ModelImporter importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null)
            {
                return;
            }
            ModelImporterClipAnimation[] clips = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
            if (clips.Length == 0)
            {
                return;
            }
            foreach (ModelImporterClipAnimation clip in clips)
            {
                clip.loopTime = true;
            }
            importer.clipAnimations = clips;
            importer.SaveAndReimport();
        }

        private static JObject SetupAnimation(GameObject go, string assetPath, string name)
        {
            AnimationClip[] clips = AssetDatabase.LoadAllAssetRepresentationsAtPath(assetPath)
                .OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal))
                .ToArray();
            if (clips.Length == 0)
            {
                return null;
            }
            Animator animator = go.GetComponentInChildren<Animator>(true);
            if (animator == null)
            {
                animator = go.AddComponent<Animator>();
            }
            string parent = (Path.GetDirectoryName(assetPath) ?? "Assets").Replace('\\', '/');
            string controllerPath = AssetDatabase.GenerateUniqueAssetPath(parent + "/" + name + "_Controller.controller");
            UnityEditor.Animations.AnimatorController controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(controllerPath);
            UnityEditor.Animations.AnimatorStateMachine stateMachine = controller.layers[0].stateMachine;
            foreach (AnimationClip clip in clips)
            {
                AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
                if (!settings.loopTime)
                {
                    settings.loopTime = true;
                    AnimationUtility.SetAnimationClipSettings(clip, settings);
                }
                UnityEditor.Animations.AnimatorState state = stateMachine.AddState(clip.name);
                state.motion = clip;
                if (stateMachine.defaultState == null)
                {
                    stateMachine.defaultState = state;
                }
            }
            animator.runtimeAnimatorController = controller;
            EditorUtility.SetDirty(controller);
            EditorUtility.SetDirty(animator);
            AssetDatabase.SaveAssets();
            return new JObject
            {
                ["clips"] = new JArray(clips.Select(c => c.name).Cast<object>().ToArray()),
                ["controller_path"] = controllerPath,
                ["animator_on"] = animator.gameObject.name,
                ["loops"] = true
            };
        }

        private static string SavePrefab(GameObject go, string assetPath, string name)
        {
            string parent = (Path.GetDirectoryName(assetPath) ?? "Assets").Replace('\\', '/');
            string dir = parent + "/Prefabs";
            if (!AssetDatabase.IsValidFolder(dir))
            {
                string[] parts = dir.Split('/');
                string current = parts[0];
                for (int i = 1; i < parts.Length; i++)
                {
                    string next = current + "/" + parts[i];
                    if (!AssetDatabase.IsValidFolder(next))
                    {
                        AssetDatabase.CreateFolder(current, parts[i]);
                    }
                    current = next;
                }
            }
            string prefabPath = AssetDatabase.GenerateUniqueAssetPath(dir + "/" + name + ".prefab");
            PrefabUtility.SaveAsPrefabAssetAndConnect(go, prefabPath, InteractionMode.AutomatedAction);
            return prefabPath;
        }

        #endregion
    }
}
