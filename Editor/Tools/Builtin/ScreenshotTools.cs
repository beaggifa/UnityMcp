using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor
{
    /// <summary>Vision tools: Game/Scene View, camera, isolated and multi-angle PNG captures with MCP image content.</summary>
    public static class ScreenshotTools
    {
        private const string DefaultOutputFolder = "Assets/Screenshots";
        private static readonly string[] ReservedFolders = { "Library", "Temp", "Logs", "obj", "Packages", "ProjectSettings", "UserSettings" };
        private const int RepaintSettleMs = 75;

        private sealed class CaptureSettings
        {
            public string Source = "game_view";
            public bool IncludeImage;
            public int SuperSize = 1;
            public int MaxResolution = 640;
            public string FileName;
            public string SavePath;
            public string OutputFolder;
            public string CameraRef;
        }

        [McpTool("manage_screenshot", Description = "Capture screenshots of the Game View, Scene View, a camera, an isolated GameObject, or 6-view/orbit contact sheets. Supports inline MCP image content.", Groups = new[] { "vision" }, TimeoutSeconds = 180)]
        public static JObject manage_screenshot(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "game_view":
                case "game":
                case "":
                    return CaptureFromArgs(args, true, null, "game_view");
                case "scene_view":
                case "scene":
                    return CaptureFromArgs(args, true, null, "scene_view");
                case "camera":
                    return CaptureFromArgs(args, true, null, "game_view");
                case "surround":
                    return CaptureFromArgs(args, true, "surround", "game_view");
                case "orbit":
                    return CaptureFromArgs(args, true, "orbit", "game_view");
                case "isolated":
                    return CaptureIsolated(args, true);
                case "frame_scene_view":
                    return FrameSceneView(args);
                default:
                    return ToolResult.Error("Unknown action for manage_screenshot: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_screenshot_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Capture screenshots: game view, scene view, camera, isolated object, surround or orbit contact sheets.",
                new[] { "game_view", "scene_view", "camera", "isolated", "surround", "orbit", "frame_scene_view" },
                SchemaProperties());
        }

        [McpTool("capture_game_view", Description = "Capture the current Game View (official Unity CaptureGameView equivalent). Returns a saved PNG plus an MCP image content block by default.", Groups = new[] { "vision" })]
        public static JObject capture_game_view(JObject args, McpToolContext ctx)
        {
            return CaptureFromArgs(args, true, null, "game_view");
        }

        public static JObject capture_game_view_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Capture the Game View as a PNG and return it as MCP image content.",
                null,
                new[] { ToolSchemaBuilder.Prop("sceneName", ToolSchemaBuilder.String("Active scene name (logging only)")) }.Concat(SchemaProperties()).ToArray());
        }

        [McpTool("screenshot_game_view", Description = "Capture the Game View. Optional savePath writes a project-relative PNG without overwriting; returns the image content.", Groups = new[] { "vision" })]
        public static JObject screenshot_game_view(JObject args, McpToolContext ctx)
        {
            return CaptureFromArgs(args, true, null, "game_view");
        }

        public static JObject screenshot_game_view_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Capture the Game View as an image.",
                null,
                SchemaProperties());
        }

        [McpTool("screenshot_scene_view", Description = "Capture the active Scene View viewport. Optional savePath writes a project-relative PNG without overwriting; returns the image content. Requires an interactive Editor.", Groups = new[] { "vision" })]
        public static JObject screenshot_scene_view(JObject args, McpToolContext ctx)
        {
            return CaptureFromArgs(args, true, null, "scene_view");
        }

        public static JObject screenshot_scene_view_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Capture the active Scene View as an image.",
                null,
                SchemaProperties());
        }

        [McpTool("screenshot_camera", Description = "Capture a camera's view as an image. Optional savePath writes a project-relative PNG without overwriting; returns the image content.", Groups = new[] { "vision" })]
        public static JObject screenshot_camera(JObject args, McpToolContext ctx)
        {
            JObject work = args != null ? (JObject)args.DeepClone() : new JObject();
            if (!ToolHelpers.Has(work, "camera") && !ToolHelpers.Has(work, "target"))
            {
                work["camera"] = ToolArgs.GetString(work, "path", ToolArgs.GetString(work, "name", null));
            }
            else if (!ToolHelpers.Has(work, "camera"))
            {
                work["camera"] = work["target"];
            }
            return CaptureFromArgs(work, true, null, "game_view");
        }

        public static JObject screenshot_camera_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Capture a camera view as an image.",
                null,
                new[] { ToolSchemaBuilder.Prop("camera", ToolSchemaBuilder.String("Camera GameObject name or path (default: Camera.main or first scene camera)")) }.Concat(SchemaProperties()).ToArray());
        }

        [McpTool("screenshot_isolated", Description = "Render a GameObject in isolation from a chosen angle, optionally as a 2x2 composite view. Returns image content and saves a PNG.", Groups = new[] { "vision" })]
        public static JObject screenshot_isolated(JObject args, McpToolContext ctx)
        {
            return CaptureIsolated(args, true);
        }

        public static JObject screenshot_isolated_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Render a GameObject in isolation as an image.",
                null,
                SchemaProperties());
        }

        public static JProperty[] SchemaProperties()
        {
            return new[]
            {
                ToolSchemaBuilder.Prop("capture_source", ToolSchemaBuilder.String("Capture source (default game_view)", "game_view", "scene_view")),
                ToolSchemaBuilder.Prop("camera", ToolSchemaBuilder.String("Camera GameObject name or path")),
                ToolSchemaBuilder.Prop("screenshot_file_name", ToolSchemaBuilder.String("Output PNG file name (default screenshot-yyyyMMdd-HHmmss.png)")),
                ToolSchemaBuilder.Prop("screenshot_super_size", ToolSchemaBuilder.Integer("Render scale multiplier (1-4, default 1; scene_view requires 1)")),
                ToolSchemaBuilder.Prop("include_image", ToolSchemaBuilder.Boolean("Return the capture as an MCP image content block (default true for vision tools, false for manage_camera/manage_scene screenshot)")),
                ToolSchemaBuilder.Prop("max_resolution", ToolSchemaBuilder.Integer("Longest edge of the inline image in pixels (default 640)")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Project-relative or in-project output folder (default Assets/Screenshots)")),
                ToolSchemaBuilder.Prop("save_path", ToolSchemaBuilder.String("Explicit project-relative PNG path; existing files are never overwritten")),
                ToolSchemaBuilder.Prop("batch", ToolSchemaBuilder.String("Batch mode: surround (6 views) or orbit (contact sheet)", "surround", "orbit")),
                ToolSchemaBuilder.Prop("view_target", ToolSchemaBuilder.Freeform("GameObject path/name, instance id, or world position [x,y,z] to aim at or orbit around")),
                ToolSchemaBuilder.Prop("view_position", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Temporary camera position [x,y,z]")),
                ToolSchemaBuilder.Prop("view_rotation", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Temporary camera euler angles [x,y,z] (takes priority over aiming at view_target)")),
                ToolSchemaBuilder.Prop("orbit_angles", ToolSchemaBuilder.Integer("Orbit azimuth sample count (1-36, default 8)")),
                ToolSchemaBuilder.Prop("orbit_elevations", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Orbit elevation angles in degrees (default [0, 30, -15])")),
                ToolSchemaBuilder.Prop("orbit_distance", ToolSchemaBuilder.Number("Orbit camera distance from target center (default auto from bounds)")),
                ToolSchemaBuilder.Prop("orbit_fov", ToolSchemaBuilder.Number("Orbit camera field of view (default 60)")),
                ToolSchemaBuilder.Prop("width", ToolSchemaBuilder.Integer("Render width in pixels (optional; defaults to camera/view size)")),
                ToolSchemaBuilder.Prop("height", ToolSchemaBuilder.Integer("Render height in pixels (optional)")),
                ToolSchemaBuilder.Prop("angle", ToolSchemaBuilder.String("Isolated view angle: iso, front, back, left, right, top, bottom, front_left, front_right, back_left, back_right")),
                ToolSchemaBuilder.Prop("composite", ToolSchemaBuilder.Boolean("Isolated capture: render a 2x2 composite of four elevated angles")),
                ToolSchemaBuilder.Prop("transparent_background", ToolSchemaBuilder.Boolean("Isolated capture: transparent background"))
            };
        }

        public static JObject CaptureFromArgs(JObject args, bool defaultIncludeImage, string forcedBatch, string forcedSource)
        {
            JObject work = args != null ? (JObject)args.DeepClone() : new JObject();
            if (!string.IsNullOrEmpty(forcedBatch))
            {
                work["batch"] = forcedBatch;
            }
            if (!string.IsNullOrEmpty(forcedSource))
            {
                work["capture_source"] = forcedSource;
            }
            try
            {
                var settings = new CaptureSettings();
                settings.Source = (GetString(work, "capture_source", "captureSource", "source") ?? "game_view").Trim().ToLowerInvariant();
                if (settings.Source != "game_view" && settings.Source != "scene_view")
                {
                    return ToolResult.Error("Invalid capture_source '" + settings.Source + "'. Valid values: 'game_view', 'scene_view'.", new JObject { ["capture_source"] = settings.Source }, "invalid_params");
                }
                settings.SuperSize = Mathf.Clamp(GetInt(work, 1, "screenshot_super_size", "super_size", "superSize"), 1, 4);
                bool hasInclude = HasAny(work, "include_image", "includeImage");
                settings.IncludeImage = hasInclude ? GetBool(work, defaultIncludeImage, "include_image", "includeImage") : defaultIncludeImage;
                settings.MaxResolution = Mathf.Clamp(GetInt(work, 640, "max_resolution", "maxResolution"), 16, 4096);
                settings.FileName = GetString(work, "screenshot_file_name", "fileName", "file_name");
                settings.SavePath = GetString(work, "save_path", "savePath");
                settings.OutputFolder = GetString(work, "output_folder", "outputFolder");
                settings.CameraRef = GetString(work, "camera");
                string batch = (GetString(work, "batch") ?? string.Empty).Trim().ToLowerInvariant();

                if (settings.Source == "scene_view")
                {
                    if (!string.IsNullOrEmpty(batch))
                    {
                        return ToolResult.Error("capture_source='scene_view' does not support batch modes. Use capture_source='game_view' for batch capture.", null, "invalid_params");
                    }
                    if (settings.SuperSize > 1)
                    {
                        return ToolResult.Error("capture_source='scene_view' does not support screenshot_super_size above 1.", null, "invalid_params");
                    }
                    if (!string.IsNullOrEmpty(settings.CameraRef))
                    {
                        return ToolResult.Error("capture_source='scene_view' does not support camera selection.", null, "invalid_params");
                    }
                    if (HasAny(work, "view_position", "viewPosition", "view_rotation", "viewRotation"))
                    {
                        return ToolResult.Error("capture_source='scene_view' does not support view_position/view_rotation. Use view_target to frame an object.", null, "invalid_params");
                    }
                    if (Application.isBatchMode)
                    {
                        return ToolResult.Error("Scene View capture requires an interactive Editor (not available in batchmode).", null, "not_supported");
                    }
                    return CaptureSceneView(work, settings);
                }

                if (!string.IsNullOrEmpty(batch))
                {
                    if (batch == "surround")
                    {
                        return CaptureBatch(work, settings, "surround");
                    }
                    if (batch == "orbit")
                    {
                        return CaptureBatch(work, settings, "orbit");
                    }
                    return ToolResult.Error("Unknown batch mode: '" + batch + "'. Valid modes: 'surround', 'orbit'.", new JObject { ["batch"] = batch }, "invalid_params");
                }

                if (HasAny(work, "view_target", "viewTarget", "view_position", "viewPosition", "view_rotation", "viewRotation"))
                {
                    return CapturePositioned(work, settings);
                }

                Camera camera = null;
                if (!string.IsNullOrEmpty(settings.CameraRef))
                {
                    camera = ResolveCameraByRef(settings.CameraRef);
                    if (camera == null)
                    {
                        return ToolResult.Error("Camera '" + settings.CameraRef + "' not found. Provide a Camera GameObject name, path or instance ID.", new JObject { ["camera"] = settings.CameraRef }, "not_found");
                    }
                }
                else
                {
                    camera = Camera.main;
                    if (camera == null)
                    {
                        List<Camera> cameras = FindSceneCameras();
                        camera = cameras.Count > 0 ? cameras[0] : null;
                    }
                    if (camera == null)
                    {
                        return ToolResult.Error("No camera found in the scene. Add a Camera or pass the 'camera' argument.", null, "not_found");
                    }
                }
                int width, height;
                ResolveRenderSize(work, camera != null ? camera.pixelWidth : 0, camera != null ? camera.pixelHeight : 0, out width, out height);
                width = Mathf.Clamp(width * settings.SuperSize, 1, 4096);
                height = Mathf.Clamp(height * settings.SuperSize, 1, 4096);
                Texture2D texture = RenderCamera(camera, width, height);
                var meta = new JObject
                {
                    ["captureSource"] = "game_view",
                    ["captureMode"] = "camera",
                    ["camera"] = camera.name,
                    ["cameraPath"] = ToolHelpers.GetTransformPath(camera.transform),
                    ["isAsync"] = false
                };
                return FinalizeCapture(texture, settings, meta);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Screenshot capture failed: " + ex.Message, ToolHelpers.SerializeException(ex), "capture_failed");
            }
        }

        public static JObject CaptureIsolated(JObject args, bool defaultIncludeImage)
        {
            JObject work = args != null ? (JObject)args.DeepClone() : new JObject();
            try
            {
                var settings = new CaptureSettings
                {
                    Source = "game_view",
                    IncludeImage = HasAny(work, "include_image", "includeImage") ? GetBool(work, defaultIncludeImage, "include_image", "includeImage") : defaultIncludeImage,
                    SuperSize = 1,
                    MaxResolution = Mathf.Clamp(GetInt(work, 640, "max_resolution", "maxResolution"), 16, 4096),
                    FileName = GetString(work, "screenshot_file_name", "fileName", "file_name"),
                    SavePath = GetString(work, "save_path", "savePath"),
                    OutputFolder = GetString(work, "output_folder", "outputFolder")
                };
                JToken targetToken = FirstToken(work, "target", "view_target", "viewTarget", "path", "name");
                if (targetToken == null)
                {
                    return ToolResult.Error("Missing required argument: target (GameObject path, name or instance ID)", null, "invalid_params");
                }
                GameObject target = ResolveGameObjectToken(targetToken);
                if (target == null)
                {
                    return ToolResult.Error("GameObject not found: " + targetToken, null, "not_found");
                }
                if (!target.scene.IsValid() || (target.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    return ToolResult.Error("Target must be a scene GameObject (prefab assets cannot be rendered in isolation): " + target.name, null, "invalid_state");
                }
                if (!target.activeInHierarchy)
                {
                    return ToolResult.Error("Target GameObject is inactive and cannot be rendered: " + target.name, null, "invalid_state");
                }
                Bounds bounds;
                if (!TryGetHierarchyBounds(target, out bounds))
                {
                    return ToolResult.Error("Target has no active Renderer to capture: " + target.name, null, "not_found");
                }
                bool transparent = GetBool(work, false, "transparent_background", "transparentBackground");
                bool composite = GetBool(work, false, "composite");
                string angleText = GetString(work, "angle");
                int width, height;
                ResolveRenderSize(work, composite ? 512 : 768, composite ? 512 : 768, out width, out height);
                width = Mathf.Clamp(width, 16, 2048);
                height = Mathf.Clamp(height, 16, 2048);

                List<ViewSpec> views = new List<ViewSpec>();
                if (composite)
                {
                    views.Add(new ViewSpec("ne", 45f, 20f));
                    views.Add(new ViewSpec("nw", 135f, 20f));
                    views.Add(new ViewSpec("sw", 225f, 20f));
                    views.Add(new ViewSpec("se", 315f, 20f));
                }
                else
                {
                    float yaw, pitch;
                    if (!TryParseAngle(angleText, out yaw, out pitch))
                    {
                        return ToolResult.Error("Invalid angle: " + (angleText ?? string.Empty), null, "invalid_params");
                    }
                    views.Add(new ViewSpec(NormalizeAngleLabel(angleText), yaw, pitch));
                }

                List<Renderer> disabled = IsolateRenderers(target);
                var tiles = new List<Texture2D>();
                var shots = new JArray();
                try
                {
                    float fov = 30f;
                    float aspect = (float)width / Mathf.Max(1, height);
                    float distance = FitDistance(bounds, fov, aspect) * 1.05f;
                    for (int i = 0; i < views.Count; i++)
                    {
                        ViewSpec view = views[i];
                        Vector3 dir = DirectionFromAngles(view.Yaw, view.Pitch);
                        GameObject go = CreateTempCameraObject();
                        try
                        {
                            Camera cam = go.GetComponent<Camera>();
                            cam.fieldOfView = fov;
                            cam.nearClipPlane = 0.05f;
                            cam.farClipPlane = Mathf.Max(200f, distance + bounds.extents.magnitude * 12f);
                            cam.clearFlags = CameraClearFlags.SolidColor;
                            cam.backgroundColor = transparent ? new Color(0f, 0f, 0f, 0f) : new Color(0.16f, 0.17f, 0.20f, 1f);
                            cam.transform.position = bounds.center + dir * distance;
                            cam.transform.LookAt(bounds.center);
                            Texture2D tile = RenderCamera(cam, width, height);
                            tiles.Add(tile);
                            shots.Add(new JObject
                            {
                                ["label"] = view.Label,
                                ["yaw"] = view.Yaw,
                                ["pitch"] = view.Pitch,
                                ["index"] = i,
                                ["row"] = composite ? i / 2 : 0,
                                ["col"] = composite ? i % 2 : 0
                            });
                        }
                        finally
                        {
                            UnityEngine.Object.DestroyImmediate(go);
                        }
                    }
                }
                finally
                {
                    RestoreRenderers(disabled);
                }

                Texture2D output;
                if (composite)
                {
                    if (width % 2 != 0 || height % 2 != 0)
                    {
                        width = Mathf.Max(2, width - (width % 2));
                        height = Mathf.Max(2, height - (height % 2));
                    }
                    int tileW = width / 2;
                    int tileH = height / 2;
                    output = ComposeTiles(tiles, 2, 2, tileW, tileH, transparent ? new Color32(0, 0, 0, 0) : new Color32(41, 43, 51, 255));
                }
                else
                {
                    output = tiles[0];
                    tiles[0] = null;
                }
                DestroyTiles(tiles);
                var meta = new JObject
                {
                    ["captureSource"] = "game_view",
                    ["captureMode"] = "isolated",
                    ["isolated"] = true,
                    ["composite"] = composite,
                    ["target"] = ToolHelpers.GetTransformPath(target.transform),
                    ["boundsCenter"] = ToolHelpers.ToVector3Token(bounds.center),
                    ["boundsSize"] = ToolHelpers.ToVector3Token(bounds.size),
                    ["shots"] = shots,
                    ["isAsync"] = false
                };
                return FinalizeCapture(output, settings, meta);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Isolated screenshot failed: " + ex.Message, ToolHelpers.SerializeException(ex), "capture_failed");
            }
        }

        public static JObject FrameSceneView(JObject args)
        {
            if (Application.isBatchMode)
            {
                return ToolResult.Error("Scene View framing requires an interactive Editor (not available in batchmode).", null, "not_supported");
            }
            try
            {
                SceneView sceneView = GetActiveSceneView();
                if (sceneView == null)
                {
                    return ToolResult.Error("No Scene View is available.", null, "not_found");
                }
                Bounds bounds;
                string error;
                JToken targetToken = FirstToken(args, "target", "view_target", "viewTarget", "path", "name");
                string targetName = null;
                if (targetToken != null)
                {
                    GameObject target = ResolveGameObjectToken(targetToken);
                    if (target == null)
                    {
                        return ToolResult.Error("GameObject not found: " + targetToken, null, "not_found");
                    }
                    targetName = ToolHelpers.GetTransformPath(target.transform);
                    if (!TryGetHierarchyBounds(target, out bounds))
                    {
                        bounds = new Bounds(target.transform.position, Vector3.zero);
                    }
                }
                else if (!TryGetSceneBounds(out bounds, out error))
                {
                    return ToolResult.Error(error, null, "not_found");
                }
                bool instant = GetBool(args ?? new JObject(), true, "instant");
                sceneView.Frame(bounds, instant);
                sceneView.Focus();
                sceneView.Repaint();
                SceneView.RepaintAll();
                EditorApplication.QueuePlayerLoopUpdate();
                sceneView.Repaint();
                return ToolResult.Success("Scene View framed", new JObject
                {
                    ["target"] = targetName,
                    ["boundsCenter"] = ToolHelpers.ToVector3Token(bounds.center),
                    ["boundsSize"] = ToolHelpers.ToVector3Token(bounds.size),
                    ["instant"] = instant,
                    ["framed"] = true
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Scene View framing failed: " + ex.Message, ToolHelpers.SerializeException(ex), "capture_failed");
            }
        }

        private static JObject CaptureSceneView(JObject work, CaptureSettings settings)
        {
            SceneView sceneView = GetActiveSceneView();
            if (sceneView == null || sceneView.camera == null)
            {
                return ToolResult.Error("No active Scene View is available.", null, "not_found");
            }
            try
            {
                if (HasAny(work, "view_target", "viewTarget"))
                {
                    Bounds bounds;
                    string error;
                    JToken targetToken = FirstToken(work, "view_target", "viewTarget");
                    if (!TryResolveTargetBounds(targetToken, out bounds, out error, true))
                    {
                        return ToolResult.Error(error, null, "not_found");
                    }
                    sceneView.Frame(bounds, true);
                }
                sceneView.Focus();
                sceneView.Repaint();
                InvokeNoArg(sceneView, "RepaintImmediately");
                SceneView.RepaintAll();
                EditorApplication.QueuePlayerLoopUpdate();
                Thread.Sleep(RepaintSettleMs);

                Rect pixelRect = GetSceneViewViewportPixelRect(sceneView);
                int width = Mathf.RoundToInt(pixelRect.width);
                int height = Mathf.RoundToInt(pixelRect.height);
                if (width <= 0 || height <= 0)
                {
                    return ToolResult.Error("Scene View viewport is empty.", null, "capture_failed");
                }
                object hostView = GetHostView(sceneView);
                if (hostView == null)
                {
                    return ToolResult.Error("Failed to resolve the Scene View host view.", null, "capture_failed");
                }
                MethodInfo grabPixels = FindGrabPixelsMethod(hostView.GetType());
                if (grabPixels == null)
                {
                    return ToolResult.Error("This Unity version does not expose GUIView.GrabPixels(RenderTexture, Rect); Scene View capture is unavailable.", null, "not_supported");
                }
                RenderTexture rt = null;
                RenderTexture previousActive = RenderTexture.active;
                Texture2D texture;
                try
                {
                    rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                    {
                        antiAliasing = 1,
                        filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    rt.Create();
                    try
                    {
                        grabPixels.Invoke(hostView, new object[] { rt, pixelRect });
                    }
                    catch (TargetInvocationException tie)
                    {
                        ExceptionDispatchInfo.Capture(tie.InnerException ?? tie).Throw();
                        throw;
                    }
                    RenderTexture.active = rt;
                    texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
                    texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
                    texture.Apply();
                    FlipTextureVertically(texture);
                }
                finally
                {
                    RenderTexture.active = previousActive;
                    if (rt != null)
                    {
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }
                }
                var meta = new JObject
                {
                    ["captureSource"] = "scene_view",
                    ["captureMode"] = "scene_view",
                    ["sceneViewName"] = sceneView.titleContent != null ? sceneView.titleContent.text : SceneManager.GetActiveScene().name,
                    ["viewportWidth"] = width,
                    ["viewportHeight"] = height,
                    ["isAsync"] = false
                };
                return FinalizeCapture(texture, settings, meta);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Scene View capture failed: " + ex.Message, ToolHelpers.SerializeException(ex), "capture_failed");
            }
        }

        private static JObject CapturePositioned(JObject work, CaptureSettings settings)
        {
            Vector3? targetPos = null;
            Bounds targetBounds = default(Bounds);
            bool hasTarget = false;
            JToken targetToken = FirstToken(work, "view_target", "viewTarget");
            if (targetToken != null)
            {
                string error;
                if (!TryResolveTargetBounds(targetToken, out targetBounds, out error, true))
                {
                    return ToolResult.Error(error, null, "not_found");
                }
                targetPos = targetBounds.center;
                hasTarget = true;
            }
            Vector3 viewPos;
            bool hasPosition = TryGetVector(work, out viewPos, "view_position", "viewPosition");
            Vector3 viewRot;
            bool hasRotation = TryGetVector(work, out viewRot, "view_rotation", "viewRotation");
            if (!hasTarget && !hasPosition)
            {
                return ToolResult.Error("Provide 'view_target' or 'view_position' for a positioned capture.", null, "invalid_params");
            }
            int width, height;
            ResolveRenderSize(work, 1280, 720, out width, out height);
            width = Mathf.Clamp(width * settings.SuperSize, 1, 4096);
            height = Mathf.Clamp(height * settings.SuperSize, 1, 4096);

            Vector3 center = hasTarget ? targetPos.Value : viewPos;
            float distance = 5f;
            if (hasTarget)
            {
                distance = FitDistance(targetBounds, 60f, (float)width / Mathf.Max(1, height));
            }
            Vector3 cameraPos = hasPosition
                ? viewPos
                : center + new Vector3(0f, Mathf.Max(0.5f, distance * 0.25f), -Mathf.Max(1f, distance * 0.95f));

            GameObject go = CreateTempCameraObject();
            try
            {
                Camera cam = go.GetComponent<Camera>();
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = Mathf.Max(1000f, distance * 10f + 100f);
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.backgroundColor = new Color(0.12f, 0.13f, 0.16f, 1f);
                cam.transform.position = cameraPos;
                if (hasRotation)
                {
                    cam.transform.rotation = Quaternion.Euler(viewRot);
                }
                else
                {
                    cam.transform.LookAt(center);
                }
                Texture2D texture = RenderCamera(cam, width, height);
                var meta = new JObject
                {
                    ["captureSource"] = "game_view",
                    ["captureMode"] = "positioned",
                    ["camera"] = "temporary",
                    ["viewPosition"] = ToolHelpers.ToVector3Token(cameraPos),
                    ["isAsync"] = false
                };
                if (hasTarget)
                {
                    meta["viewTarget"] = ToolHelpers.ToVector3Token(targetPos.Value);
                }
                if (hasRotation)
                {
                    meta["viewRotation"] = ToolHelpers.ToVector3Token(viewRot);
                }
                return FinalizeCapture(texture, settings, meta);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static JObject CaptureBatch(JObject work, CaptureSettings settings, string batch)
        {
            Bounds bounds;
            string error;
            JToken targetToken = FirstToken(work, "view_target", "viewTarget");
            if (targetToken != null)
            {
                if (!TryResolveTargetBounds(targetToken, out bounds, out error, true))
                {
                    return ToolResult.Error(error, null, "not_found");
                }
            }
            else if (!TryGetSceneBounds(out bounds, out error))
            {
                return ToolResult.Error(error, null, "not_found");
            }
            float fov = Mathf.Clamp(GetFloat(work, 60f, "orbit_fov", "orbitFov"), 10f, 120f);
            float radius = Mathf.Max(bounds.extents.magnitude, 0.25f);
            float defaultDistance = FitDistance(bounds, fov, 1f);
            float distance = GetFloat(work, defaultDistance, "orbit_distance", "orbitDistance");
            if (distance <= 0.01f)
            {
                distance = defaultDistance;
            }
            int tileW, tileH;
            if (batch == "surround")
            {
                ResolveRenderSize(work, 512, 512, out tileW, out tileH);
            }
            else
            {
                ResolveRenderSize(work, 320, 320, out tileW, out tileH);
            }
            tileW = Mathf.Clamp(tileW * settings.SuperSize, 16, 2048);
            tileH = Mathf.Clamp(tileH * settings.SuperSize, 16, 2048);

            List<ViewSpec> views = new List<ViewSpec>();
            if (batch == "surround")
            {
                views.Add(new ViewSpec("front", 0f, 0f));
                views.Add(new ViewSpec("back", 180f, 0f));
                views.Add(new ViewSpec("left", 270f, 0f));
                views.Add(new ViewSpec("right", 90f, 0f));
                views.Add(new ViewSpec("top", 0f, 89f));
                views.Add(new ViewSpec("bird", 45f, 35f));
            }
            else
            {
                int azimuths = Mathf.Clamp(GetInt(work, 8, "orbit_angles", "orbitAngles"), 1, 36);
                List<float> elevations = new List<float>();
                JToken elevToken = FirstToken(work, "orbit_elevations", "orbitElevations");
                if (elevToken is JArray)
                {
                    foreach (JToken item in (JArray)elevToken)
                    {
                        try
                        {
                            elevations.Add(item.Value<float>());
                        }
                        catch
                        {
                        }
                    }
                }
                if (elevations.Count == 0)
                {
                    elevations.Add(0f);
                    elevations.Add(30f);
                    elevations.Add(-15f);
                }
                for (int e = 0; e < elevations.Count; e++)
                {
                    for (int a = 0; a < azimuths; a++)
                    {
                        float azimuth = a * (360f / azimuths);
                        string label = DirectionLabel(azimuth) + "_" + (elevations[e] > 0f ? "above" : (elevations[e] < 0f ? "below" : "level")) + Mathf.Abs(elevations[e]).ToString("0");
                        if (azimuths > 8)
                        {
                            label += "_" + azimuth.ToString("0") + "deg";
                        }
                        views.Add(new ViewSpec(label, azimuth, elevations[e]));
                    }
                }
            }

            int total = views.Count;
            int columns = Mathf.Min(4, total);
            if (total <= 4)
            {
                columns = total > 0 ? total : 1;
            }
            int rows = total == 0 ? 1 : (total + columns - 1) / columns;
            var tiles = new List<Texture2D>();
            var shotMeta = new JArray();
            try
            {
                GameObject go = CreateTempCameraObject();
                try
                {
                    Camera cam = go.GetComponent<Camera>();
                    cam.fieldOfView = fov;
                    cam.nearClipPlane = 0.05f;
                    cam.farClipPlane = Mathf.Max(500f, distance + radius * 20f);
                    cam.clearFlags = CameraClearFlags.Skybox;
                    cam.backgroundColor = new Color(0.12f, 0.13f, 0.16f, 1f);
                    for (int i = 0; i < views.Count; i++)
                    {
                        ViewSpec view = views[i];
                        Vector3 dir = DirectionFromAngles(view.Yaw, view.Pitch);
                        Vector3 pos = bounds.center + dir * distance;
                        cam.transform.position = pos;
                        if (Mathf.Abs(view.Pitch) > 88.5f)
                        {
                            cam.transform.rotation = Quaternion.Euler(view.Pitch >= 0f ? 90f : -90f, view.Yaw, 0f);
                        }
                        else
                        {
                            cam.transform.LookAt(bounds.center);
                        }
                        Texture2D tile = RenderCamera(cam, tileW, tileH);
                        tiles.Add(tile);
                        shotMeta.Add(new JObject
                        {
                            ["label"] = view.Label,
                            ["index"] = i,
                            ["row"] = i / columns,
                            ["col"] = i % columns,
                            ["azimuth"] = view.Yaw,
                            ["elevation"] = view.Pitch,
                            ["position"] = ToolHelpers.ToVector3Token(pos)
                        });
                    }
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
                Texture2D output = ComposeTiles(tiles, columns, rows, tileW, tileH, new Color32(20, 22, 28, 255));
                DestroyTiles(tiles);
                var meta = new JObject
                {
                    ["captureSource"] = "game_view",
                    ["captureMode"] = batch,
                    ["batch"] = batch,
                    ["camera"] = "temporary",
                    ["sceneCenter"] = ToolHelpers.ToVector3Token(bounds.center),
                    ["sceneRadius"] = radius,
                    ["orbitDistance"] = distance,
                    ["orbitFov"] = fov,
                    ["grid"] = new JObject
                    {
                        ["columns"] = columns,
                        ["rows"] = rows,
                        ["tileWidth"] = tileW,
                        ["tileHeight"] = tileH
                    },
                    ["shots"] = shotMeta,
                    ["isAsync"] = false
                };
                return FinalizeCapture(output, settings, meta);
            }
            catch
            {
                DestroyTiles(tiles);
                throw;
            }
        }

        private static JObject FinalizeCapture(Texture2D texture, CaptureSettings settings, JObject meta)
        {
            if (texture == null)
            {
                return ToolResult.Error("Capture produced no texture", null, "capture_failed");
            }
            try
            {
                int width = texture.width;
                int height = texture.height;
                byte[] fullPng = texture.EncodeToPNG();
                string fullPath;
                string projectRelative;
                string pathError;
                bool explicitSave = !string.IsNullOrEmpty(settings.SavePath);
                if (explicitSave)
                {
                    if (!TryResolveProjectPath(settings.SavePath, true, out fullPath, out projectRelative, out pathError))
                    {
                        return ToolResult.Error(pathError, new JObject { ["save_path"] = settings.SavePath }, "invalid_path");
                    }
                    if (File.Exists(fullPath) || Directory.Exists(fullPath))
                    {
                        return ToolResult.Error("Refusing to overwrite existing file: " + projectRelative, new JObject { ["save_path"] = projectRelative }, "already_exists");
                    }
                    string parent = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                }
                else
                {
                    string folderSpec = string.IsNullOrEmpty(settings.OutputFolder) ? DefaultOutputFolder : settings.OutputFolder;
                    if (!TryResolveProjectPath(folderSpec, false, out fullPath, out projectRelative, out pathError))
                    {
                        return ToolResult.Error(pathError, new JObject { ["output_folder"] = folderSpec }, "invalid_path");
                    }
                    Directory.CreateDirectory(fullPath);
                    string fileName = BuildFileName(settings.FileName);
                    fullPath = MakeUniquePath(Path.Combine(fullPath, fileName));
                    string projectRoot = ProjectRoot();
                    projectRelative = ToProjectRelative(projectRoot, fullPath);
                }
                File.WriteAllBytes(fullPath, fullPng);
                if (IsUnderAssets(projectRelative))
                {
                    AssetDatabase.ImportAsset(projectRelative, ImportAssetOptions.ForceSynchronousImport);
                }
                JObject data = meta != null ? (JObject)meta.DeepClone() : new JObject();
                data["path"] = projectRelative;
                data["fullPath"] = fullPath.Replace('\\', '/');
                data["savedTo"] = fullPath.Replace('\\', '/');
                data["bytes"] = fullPng.Length;
                data["width"] = width;
                data["height"] = height;
                data["superSize"] = settings.SuperSize;
                data["maxResolution"] = settings.MaxResolution;
                if (settings.IncludeImage)
                {
                    Texture2D inlineTexture = null;
                    try
                    {
                        byte[] inlinePng = fullPng;
                        int inlineW = width;
                        int inlineH = height;
                        int maxEdge = Mathf.Max(width, height);
                        if (maxEdge > settings.MaxResolution)
                        {
                            inlineTexture = DownscaleTexture(texture, settings.MaxResolution);
                            inlinePng = inlineTexture.EncodeToPNG();
                            inlineW = inlineTexture.width;
                            inlineH = inlineTexture.height;
                        }
                        var image = new JObject
                        {
                            ["mimeType"] = "image/png",
                            ["data"] = Convert.ToBase64String(inlinePng),
                            ["width"] = inlineW,
                            ["height"] = inlineH,
                            ["label"] = settings.SavePath != null ? Path.GetFileName(projectRelative) : Path.GetFileName(fullPath)
                        };
                        data["images"] = new JArray { image };
                        data["imageWidth"] = inlineW;
                        data["imageHeight"] = inlineH;
                    }
                    finally
                    {
                        if (inlineTexture != null)
                        {
                            UnityEngine.Object.DestroyImmediate(inlineTexture);
                        }
                    }
                }
                string message = explicitSave
                    ? "Screenshot captured. Saved to " + fullPath.Replace('\\', '/')
                    : "Screenshot captured to '" + projectRelative + "'.";
                return ToolResult.Success(message, data);
            }
            finally
            {
                if (texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                }
            }
        }

        private static Texture2D RenderCamera(Camera camera, int width, int height)
        {
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            rt.filterMode = FilterMode.Bilinear;
            RenderTexture previousActive = RenderTexture.active;
            RenderTexture previousTarget = camera.targetTexture;
            float previousAspect = camera.aspect;
            try
            {
                camera.targetTexture = rt;
                camera.aspect = (float)width / Mathf.Max(1, height);
                camera.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
                texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
                texture.Apply();
                return texture;
            }
            finally
            {
                camera.targetTexture = previousTarget;
                camera.aspect = previousAspect;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static GameObject CreateTempCameraObject()
        {
            var go = new GameObject("__UnityMcpCaptureCamera__") { hideFlags = HideFlags.HideAndDontSave };
            Camera cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.depth = -1000;
            cam.cullingMask = -1;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            return go;
        }

        private static Texture2D ComposeTiles(List<Texture2D> tiles, int columns, int rows, int tileW, int tileH, Color32 background)
        {
            int sheetW = Mathf.Max(1, columns * tileW);
            int sheetH = Mathf.Max(1, rows * tileH);
            var sheet = new Texture2D(sheetW, sheetH, TextureFormat.RGBA32, false);
            var pixels = new Color32[sheetW * sheetH];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = background;
            }
            for (int i = 0; i < tiles.Count; i++)
            {
                Texture2D tile = tiles[i];
                if (tile == null)
                {
                    continue;
                }
                int col = i % columns;
                int row = i / columns;
                int destX = col * tileW;
                int destY = (rows - 1 - row) * tileH;
                Color32[] tilePixels = tile.GetPixels32();
                for (int y = 0; y < tileH && y < tile.height; y++)
                {
                    int srcRow = y * tile.width;
                    int dstRow = (destY + y) * sheetW + destX;
                    for (int x = 0; x < tileW && x < tile.width; x++)
                    {
                        if (dstRow + x < pixels.Length && srcRow + x < tilePixels.Length)
                        {
                            pixels[dstRow + x] = tilePixels[srcRow + x];
                        }
                    }
                }
            }
            sheet.SetPixels32(pixels);
            sheet.Apply();
            return sheet;
        }

        private static void DestroyTiles(List<Texture2D> tiles)
        {
            if (tiles == null)
            {
                return;
            }
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(tiles[i]);
                    tiles[i] = null;
                }
            }
        }

        private static Texture2D DownscaleTexture(Texture2D source, int maxEdge)
        {
            int longest = Mathf.Max(source.width, source.height);
            if (longest <= maxEdge)
            {
                return UnityEngine.Object.Instantiate(source);
            }
            float scale = (float)maxEdge / longest;
            int newW = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
            int newH = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
            var result = new Texture2D(newW, newH, TextureFormat.RGBA32, false);
            Color32[] src = source.GetPixels32();
            Color32[] dst = new Color32[newW * newH];
            for (int y = 0; y < newH; y++)
            {
                int sy0 = Mathf.Clamp(Mathf.FloorToInt((y - 0.5f) * source.height / newH), 0, source.height - 1);
                int sy1 = Mathf.Clamp(sy0 + 1, 0, source.height - 1);
                float fy = Mathf.Clamp((y + 0.5f) * source.height / newH - 0.5f - sy0, 0f, 1f);
                for (int x = 0; x < newW; x++)
                {
                    int sx0 = Mathf.Clamp(Mathf.FloorToInt((x - 0.5f) * source.width / newW), 0, source.width - 1);
                    int sx1 = Mathf.Clamp(sx0 + 1, 0, source.width - 1);
                    float fx = Mathf.Clamp((x + 0.5f) * source.width / newW - 0.5f - sx0, 0f, 1f);
                    Color top = Color.Lerp(src[sy0 * source.width + sx0], src[sy0 * source.width + sx1], fx);
                    Color bottom = Color.Lerp(src[sy1 * source.width + sx0], src[sy1 * source.width + sx1], fx);
                    dst[y * newW + x] = Color.Lerp(bottom, top, fy);
                }
            }
            result.SetPixels32(dst);
            result.Apply();
            return result;
        }

        private static void FlipTextureVertically(Texture2D texture)
        {
            int width = texture.width;
            int height = texture.height;
            Color32[] pixels = texture.GetPixels32();
            var temp = new Color32[width];
            for (int y = 0; y < height / 2; y++)
            {
                int top = y * width;
                int bottom = (height - 1 - y) * width;
                Array.Copy(pixels, top, temp, 0, width);
                Array.Copy(pixels, bottom, pixels, top, width);
                Array.Copy(temp, 0, pixels, bottom, width);
            }
            texture.SetPixels32(pixels);
            texture.Apply();
        }

        private static string BuildFileName(string requested)
        {
            string name = string.IsNullOrWhiteSpace(requested)
                ? "screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"
                : requested.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                name += ".png";
            }
            return name;
        }

        private static string MakeUniquePath(string fullPath)
        {
            if (!File.Exists(fullPath))
            {
                return fullPath;
            }
            string dir = Path.GetDirectoryName(fullPath);
            string baseName = Path.GetFileNameWithoutExtension(fullPath);
            string ext = Path.GetExtension(fullPath);
            int index = 1;
            while (File.Exists(Path.Combine(dir, baseName + "_" + index + ext)))
            {
                index++;
            }
            return Path.Combine(dir, baseName + "_" + index + ext);
        }

        private static string ProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        private static string ToProjectRelative(string projectRoot, string fullPath)
        {
            string root = projectRoot.Replace('\\', '/').TrimEnd('/') + "/";
            string normalized = Path.GetFullPath(fullPath).Replace('\\', '/');
            if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return normalized.Substring(root.Length);
            }
            return normalized;
        }

        private static bool IsUnderAssets(string projectRelative)
        {
            return !string.IsNullOrEmpty(projectRelative) && projectRelative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryResolveProjectPath(string spec, bool isFile, out string fullPath, out string projectRelative, out string error)
        {
            fullPath = null;
            projectRelative = null;
            error = null;
            if (string.IsNullOrWhiteSpace(spec))
            {
                error = "Path is empty";
                return false;
            }
            string trimmed = spec.Trim().Replace('\\', '/');
            string root = ProjectRoot();
            string candidate;
            if (Path.IsPathRooted(spec))
            {
                candidate = Path.GetFullPath(spec);
            }
            else
            {
                candidate = Path.GetFullPath(Path.Combine(root, trimmed));
            }
            string rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string normalizedRoot = Path.GetFullPath(root);
            if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                error = isFile
                    ? "Invalid save_path: path must stay inside the project directory"
                    : "Invalid output_folder: path must stay inside the project directory";
                return false;
            }
            string relative = candidate.Substring(rootWithSep.Length).Replace('\\', '/');
            if (relative.Length == 0)
            {
                error = "Path must not resolve to the project root";
                return false;
            }
            string firstSegment = relative.Split('/')[0];
            for (int i = 0; i < ReservedFolders.Length; i++)
            {
                if (string.Equals(firstSegment, ReservedFolders[i], StringComparison.OrdinalIgnoreCase))
                {
                    error = "Refusing to write inside Unity's reserved folder: " + firstSegment;
                    return false;
                }
            }
            if (HasReparsePointOnExistingSegments(normalizedRoot, relative))
            {
                error = "Refusing to write through a symlink or junction in the path: " + relative;
                return false;
            }
            if (isFile)
            {
                if (!relative.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    error = "save_path must end with .png";
                    return false;
                }
                if (trimmed.EndsWith("/", StringComparison.Ordinal))
                {
                    error = "save_path must name a .png file";
                    return false;
                }
            }
            fullPath = candidate;
            projectRelative = relative;
            return true;
        }

        private static bool HasReparsePointOnExistingSegments(string projectRoot, string relative)
        {
            try
            {
                string current = projectRoot;
                string[] segments = relative.Split('/');
                for (int i = 0; i < segments.Length; i++)
                {
                    if (string.IsNullOrEmpty(segments[i]))
                    {
                        continue;
                    }
                    current = Path.Combine(current, segments[i]);
                    if (Directory.Exists(current) || File.Exists(current))
                    {
                        FileAttributes attrs = File.GetAttributes(current);
                        if ((attrs & FileAttributes.ReparsePoint) != 0)
                        {
                            return true;
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        private static string GetString(JObject args, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    JToken token = args[keys[i]];
                    if (token.Type == JTokenType.String)
                    {
                        return token.Value<string>();
                    }
                    return token.ToString();
                }
            }
            return null;
        }

        private static bool GetBool(JObject args, bool defaultValue, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    try
                    {
                        return args[keys[i]].Value<bool>();
                    }
                    catch
                    {
                        string text = args[keys[i]].ToString();
                        return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
                    }
                }
            }
            return defaultValue;
        }

        private static int GetInt(JObject args, int defaultValue, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    try
                    {
                        return args[keys[i]].Value<int>();
                    }
                    catch
                    {
                        try
                        {
                            return Mathf.RoundToInt(args[keys[i]].Value<float>());
                        }
                        catch
                        {
                            return defaultValue;
                        }
                    }
                }
            }
            return defaultValue;
        }

        private static float GetFloat(JObject args, float defaultValue, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    try
                    {
                        return args[keys[i]].Value<float>();
                    }
                    catch
                    {
                        return defaultValue;
                    }
                }
            }
            return defaultValue;
        }

        private static bool HasAny(JObject args, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static JToken FirstToken(JObject args, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]))
                {
                    return args[keys[i]];
                }
            }
            return null;
        }

        private static bool TryGetVector(JObject args, out Vector3 value, params string[] keys)
        {
            value = Vector3.zero;
            for (int i = 0; i < keys.Length; i++)
            {
                if (ToolHelpers.Has(args, keys[i]) && ToolHelpers.TryVector3(args[keys[i]], out value))
                {
                    return true;
                }
            }
            return false;
        }

        private static void ResolveRenderSize(JObject args, int defaultWidth, int defaultHeight, out int width, out int height)
        {
            int parsedWidth = GetInt(args, 0, "width");
            int parsedHeight = GetInt(args, 0, "height");
            if (defaultWidth < 64)
            {
                defaultWidth = 1280;
            }
            if (defaultHeight < 64)
            {
                defaultHeight = 720;
            }
            width = parsedWidth > 0 ? parsedWidth : defaultWidth;
            height = parsedHeight > 0 ? parsedHeight : defaultHeight;
            if (parsedWidth > 0 && parsedHeight <= 0)
            {
                height = Mathf.Max(1, Mathf.RoundToInt(width * (float)defaultHeight / Mathf.Max(1, defaultWidth)));
            }
            else if (parsedHeight > 0 && parsedWidth <= 0)
            {
                width = Mathf.Max(1, Mathf.RoundToInt(height * (float)defaultWidth / Mathf.Max(1, defaultHeight)));
            }
            width = Mathf.Clamp(width, 16, 4096);
            height = Mathf.Clamp(height, 16, 4096);
        }

        private static List<Camera> FindSceneCameras()
        {
            var result = new List<Camera>();
            Camera[] all = Resources.FindObjectsOfTypeAll<Camera>();
            for (int i = 0; i < all.Length; i++)
            {
                Camera camera = all[i];
                if (camera == null || !camera.gameObject.scene.IsValid() || (camera.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    continue;
                }
                result.Add(camera);
            }
            result.Sort((a, b) => a.depth.CompareTo(b.depth));
            return result;
        }

        private static Camera ResolveCameraByRef(string cameraRef)
        {
            if (string.IsNullOrWhiteSpace(cameraRef))
            {
                return null;
            }
            string trimmed = cameraRef.Trim();
            int instanceId;
            if (int.TryParse(trimmed, out instanceId))
            {
                Camera[] all = Resources.FindObjectsOfTypeAll<Camera>();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].gameObject.scene.IsValid() &&
                        (McpCompat.GetObjectId(all[i]) == instanceId || McpCompat.GetLegacyInstanceId(all[i]) == instanceId))
                    {
                        return all[i];
                    }
                }
            }
            GameObject go = ToolHelpers.FindGameObject(trimmed);
            return go != null ? go.GetComponent<Camera>() : null;
        }

        private static bool TryResolveTargetBounds(JToken targetToken, out Bounds bounds, out string error, bool required)
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            error = null;
            if (targetToken == null || targetToken.Type == JTokenType.Null || targetToken.Type == JTokenType.Undefined)
            {
                error = "Missing view_target";
                return false;
            }
            Vector3 point;
            if (ToolHelpers.TryVector3(targetToken, out point))
            {
                bounds = new Bounds(point, Vector3.zero);
                return true;
            }
            GameObject go = ResolveGameObjectToken(targetToken);
            if (go == null)
            {
                error = "view_target not found: " + targetToken;
                return false;
            }
            if (!TryGetHierarchyBounds(go, out bounds))
            {
                bounds = new Bounds(go.transform.position, Vector3.zero);
            }
            return true;
        }

        private static GameObject ResolveGameObjectToken(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return null;
            }
            if (token.Type == JTokenType.Integer)
            {
                int instanceId = token.Value<int>();
                List<GameObject> all = ToolHelpers.FindSceneGameObjects(true);
                for (int i = 0; i < all.Count; i++)
                {
                    if (McpCompat.GetObjectId(all[i]) == instanceId || McpCompat.GetLegacyInstanceId(all[i]) == instanceId)
                    {
                        return all[i];
                    }
                }
                return null;
            }
            if (token.Type == JTokenType.Object)
            {
                JObject obj = (JObject)token;
                string path = obj.Value<string>("path");
                string name = obj.Value<string>("name");
                string instance = obj.Value<string>("instance_id");
                token = !string.IsNullOrEmpty(path) ? (JToken)path : (!string.IsNullOrEmpty(name) ? (JToken)name : (JToken)instance);
            }
            if (token == null || token.Type != JTokenType.String)
            {
                return null;
            }
            string text = (token.Value<string>() ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return null;
            }
            int parsedId;
            if (int.TryParse(text, out parsedId))
            {
                List<GameObject> all = ToolHelpers.FindSceneGameObjects(true);
                for (int i = 0; i < all.Count; i++)
                {
                    if (McpCompat.GetObjectId(all[i]) == parsedId || McpCompat.GetLegacyInstanceId(all[i]) == parsedId)
                    {
                        return all[i];
                    }
                }
            }
            if (text.StartsWith("Assets/", StringComparison.Ordinal))
            {
                GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(text);
                if (asset != null)
                {
                    return asset;
                }
            }
            return ToolHelpers.FindGameObject(text);
        }

        private static bool TryGetHierarchyBounds(GameObject go, out Bounds bounds)
        {
            bounds = new Bounds(go.transform.position, Vector3.zero);
            bool hasBounds = false;
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                {
                    continue;
                }
                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }
            if (!hasBounds)
            {
                Collider[] colliders = go.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < colliders.Length; i++)
                {
                    Collider collider = colliders[i];
                    if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy)
                    {
                        continue;
                    }
                    if (!hasBounds)
                    {
                        bounds = collider.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(collider.bounds);
                    }
                }
            }
            return hasBounds;
        }

        private static bool TryGetSceneBounds(out Bounds bounds, out string error)
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            error = null;
            bool hasBounds = false;
            Renderer[] renderers = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.gameObject.scene.IsValid() || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                {
                    continue;
                }
                if ((renderer.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    continue;
                }
                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }
            if (!hasBounds)
            {
                error = "No renderers found in the scene. Cannot determine scene bounds.";
            }
            return hasBounds;
        }

        private static float FitDistance(Bounds bounds, float fovDegrees, float aspect)
        {
            float radius = Mathf.Max(bounds.extents.magnitude, 0.25f);
            float vFov = fovDegrees * Mathf.Deg2Rad;
            float hFov = 2f * Mathf.Atan(Mathf.Tan(vFov * 0.5f) * Mathf.Max(0.1f, aspect));
            float minFov = Mathf.Min(vFov, hFov);
            return radius / Mathf.Max(0.05f, Mathf.Sin(minFov * 0.5f)) * 1.15f;
        }

        private static Vector3 DirectionFromAngles(float yawDegrees, float pitchDegrees)
        {
            float yaw = yawDegrees * Mathf.Deg2Rad;
            float pitch = pitchDegrees * Mathf.Deg2Rad;
            float cosPitch = Mathf.Cos(pitch);
            return new Vector3(Mathf.Sin(yaw) * cosPitch, Mathf.Sin(pitch), -Mathf.Cos(yaw) * cosPitch).normalized;
        }

        private static bool TryParseAngle(string text, out float yaw, out float pitch)
        {
            yaw = 35f;
            pitch = 20f;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }
            string lower = text.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            switch (lower)
            {
                case "iso":
                case "isometric":
                    return true;
                case "front": yaw = 0f; pitch = 0f; return true;
                case "back": yaw = 180f; pitch = 0f; return true;
                case "left": yaw = 270f; pitch = 0f; return true;
                case "right": yaw = 90f; pitch = 0f; return true;
                case "top": yaw = 0f; pitch = 89f; return true;
                case "bottom": yaw = 0f; pitch = -89f; return true;
                case "front_right": yaw = 45f; pitch = 20f; return true;
                case "front_left": yaw = 315f; pitch = 20f; return true;
                case "back_right": yaw = 135f; pitch = 20f; return true;
                case "back_left": yaw = 225f; pitch = 20f; return true;
            }
            string[] parts = lower.Split(new[] { ',', '/', ':' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                float parsedYaw, parsedPitch;
                if (float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsedYaw) &&
                    float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsedPitch))
                {
                    yaw = parsedYaw;
                    pitch = parsedPitch;
                    return true;
                }
            }
            return false;
        }

        private static string NormalizeAngleLabel(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "iso";
            }
            return text.Trim().ToLowerInvariant().Replace(' ', '_');
        }

        private static List<Renderer> IsolateRenderers(GameObject target)
        {
            var disabled = new List<Renderer>();
            Renderer[] all = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int i = 0; i < all.Length; i++)
            {
                Renderer renderer = all[i];
                if (renderer == null || !renderer.gameObject.scene.IsValid() || (renderer.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    continue;
                }
                if (renderer.gameObject == target || renderer.transform.IsChildOf(target.transform))
                {
                    continue;
                }
                if (renderer.enabled)
                {
                    renderer.enabled = false;
                    disabled.Add(renderer);
                }
            }
            return disabled;
        }

        private static void RestoreRenderers(List<Renderer> disabled)
        {
            if (disabled == null)
            {
                return;
            }
            for (int i = 0; i < disabled.Count; i++)
            {
                if (disabled[i] != null)
                {
                    disabled[i].enabled = true;
                }
            }
        }

        private static SceneView GetActiveSceneView()
        {
            SceneView sceneView = SceneView.lastActiveSceneView;
            if (sceneView != null)
            {
                return sceneView;
            }
            if (SceneView.sceneViews != null)
            {
                foreach (object item in SceneView.sceneViews)
                {
                    SceneView candidate = item as SceneView;
                    if (candidate != null)
                    {
                        return candidate;
                    }
                }
            }
            return null;
        }

        private static void InvokeNoArg(object instance, string methodName)
        {
            if (instance == null)
            {
                return;
            }
            try
            {
                MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (method != null)
                {
                    method.Invoke(instance, null);
                }
            }
            catch
            {
            }
        }

        private static object GetHostView(EditorWindow window)
        {
            if (window == null)
            {
                return null;
            }
            try
            {
                FieldInfo parentField = typeof(EditorWindow).GetField("m_Parent", BindingFlags.Instance | BindingFlags.NonPublic);
                if (parentField != null)
                {
                    object parent = parentField.GetValue(window);
                    if (parent != null)
                    {
                        return parent;
                    }
                }
                PropertyInfo hostProperty = typeof(EditorWindow).GetProperty("hostView", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return hostProperty != null ? hostProperty.GetValue(window, null) : null;
            }
            catch
            {
                return null;
            }
        }

        private static MethodInfo FindGrabPixelsMethod(Type hostViewType)
        {
            Type type = hostViewType;
            while (type != null)
            {
                MethodInfo method = type.GetMethod("GrabPixels", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(RenderTexture), typeof(Rect) }, null);
                if (method != null)
                {
                    return method;
                }
                type = type.BaseType;
            }
            return null;
        }

        private static Rect GetSceneViewViewportPixelRect(SceneView sceneView)
        {
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            Rect local = new Rect(0f, 0f, 0f, 0f);
            bool hasViewport = false;
            try
            {
                PropertyInfo property = typeof(SceneView).GetProperty("cameraViewport", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (property != null && property.PropertyType == typeof(Rect))
                {
                    Rect viewport = (Rect)property.GetValue(sceneView, null);
                    if (viewport.width > 0f && viewport.height > 0f)
                    {
                        local = viewport;
                        hasViewport = true;
                    }
                }
            }
            catch
            {
            }
            if (!hasViewport)
            {
                Camera camera = sceneView.camera;
                if (camera == null)
                {
                    return new Rect(0f, 0f, 0f, 0f);
                }
                float viewportWidth = camera.pixelWidth / Mathf.Max(0.0001f, pixelsPerPoint);
                float viewportHeight = camera.pixelHeight / Mathf.Max(0.0001f, pixelsPerPoint);
                Rect windowRect = sceneView.position;
                local = new Rect(0f, Mathf.Max(0f, windowRect.height - viewportHeight), Mathf.Min(windowRect.width, viewportWidth), Mathf.Min(windowRect.height, viewportHeight));
            }
            return new Rect(
                Mathf.Round(local.x * pixelsPerPoint),
                Mathf.Round(local.y * pixelsPerPoint),
                Mathf.Round(local.width * pixelsPerPoint),
                Mathf.Round(local.height * pixelsPerPoint));
        }

        private static string DirectionLabel(float azimuthDeg)
        {
            float a = ((azimuthDeg % 360f) + 360f) % 360f;
            if (a < 22.5f || a >= 337.5f) return "front";
            if (a < 67.5f) return "front_right";
            if (a < 112.5f) return "right";
            if (a < 157.5f) return "back_right";
            if (a < 202.5f) return "back";
            if (a < 247.5f) return "back_left";
            if (a < 292.5f) return "left";
            return "front_left";
        }

        private sealed class ViewSpec
        {
            public readonly string Label;
            public readonly float Yaw;
            public readonly float Pitch;

            public ViewSpec(string label, float yaw, float pitch)
            {
                Label = label;
                Yaw = yaw;
                Pitch = pitch;
            }
        }
    }
}
