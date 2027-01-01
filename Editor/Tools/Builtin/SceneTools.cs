using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor
{
    public static class SceneTools
    {
        [McpTool("manage_scene", Description = "Create, open, save, close and inspect Unity scenes and build settings.", Groups = new[] { "core" })]
        public static JObject manage_scene(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_info":
                    return GetInfo();
                case "get_active":
                    return GetInfo();
                case "get_hierarchy":
                    return GetHierarchy(args);
                case "list":
                    return ListScenes(args);
                case "open":
                    return Open(args);
                case "save":
                    return Save();
                case "save_as":
                    return SaveAs(args);
                case "new":
                    return NewScene(args);
                case "create":
                    return NewScene(args);
                case "close":
                    return Close(args);
                case "get_build_settings":
                    return GetBuildSettings();
                case "set_build_settings":
                    return SetBuildSettings(args);
                case "screenshot":
                    {
                        bool defaultInclude = ToolHelpers.Has(args, "include_image") || ToolHelpers.Has(args, "includeImage") ? false : false;
                        return ScreenshotTools.CaptureFromArgs(args, defaultInclude, null, null);
                    }
                case "scene_view_frame":
                    return ScreenshotTools.FrameSceneView(args);
                case "get_loaded_scenes":
                    return GetInfo();
                case "set_active_scene":
                    return SetActiveScene(args);
                case "move_to_scene":
                    return MoveToScene(args);
                default:
                    return ToolResult.Error("Unknown action for manage_scene: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_scene_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Manage Unity scenes: inspect hierarchy, open/save/new/close scenes, read and write build settings, frame Scene View, and capture screenshots.",
                new[] { "get_info", "get_active", "get_hierarchy", "list", "open", "save", "save_as", "new", "create", "close", "get_build_settings", "set_build_settings", "screenshot", "scene_view_frame", "get_loaded_scenes", "set_active_scene", "move_to_scene" },
                new[]
                {
                    ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Scene asset path, e.g. Assets/Scenes/Main.unity")),
                    ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("Open mode", "single", "additive")),
                    ToolSchemaBuilder.Prop("setup", ToolSchemaBuilder.String("New scene setup", "default", "empty")),
                    ToolSchemaBuilder.Prop("depth", ToolSchemaBuilder.Integer("Hierarchy depth for get_hierarchy (default 3)")),
                    ToolSchemaBuilder.Prop("includeComponents", ToolSchemaBuilder.Boolean("Include component type names in get_hierarchy")),
                    ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder for list (default Assets)")),
                    ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum scenes returned by list (default 100)")),
                    ToolSchemaBuilder.Prop("scenes", ToolSchemaBuilder.Array(
                        ToolSchemaBuilder.ObjectSchema("Build scene entry",
                            ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Scene path")),
                            ToolSchemaBuilder.Prop("enabled", ToolSchemaBuilder.Boolean("Include in build"))),
                        "Scene list for set_build_settings (strings or {path, enabled})")),
                    ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.Freeform("Target GameObject path/name for move_to_scene or scene_view_frame")),
                    ToolSchemaBuilder.Prop("scene", ToolSchemaBuilder.String("Loaded scene name or path for set_active_scene / move_to_scene"))
                }.Concat(ScreenshotTools.SchemaProperties()).ToArray());
        }

        private static Scene FindLoadedScene(string nameOrPath)
        {
            if (string.IsNullOrEmpty(nameOrPath))
            {
                return default(Scene);
            }
            string normalized = nameOrPath.Replace('\\', '/');
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (string.Equals(scene.path, normalized, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(scene.name, nameOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileNameWithoutExtension(scene.path), nameOrPath, StringComparison.OrdinalIgnoreCase))
                {
                    return scene;
                }
            }
            return default(Scene);
        }

        private static JObject SetActiveScene(JObject args)
        {
            string sceneRef = ToolArgs.GetString(args, "scene", ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "name", null)));
            if (string.IsNullOrEmpty(sceneRef))
            {
                return ToolResult.Error("Missing required argument: scene (loaded scene name or path)", null, "invalid_params");
            }
            Scene scene = FindLoadedScene(sceneRef);
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return ToolResult.Error("Scene is not loaded: " + sceneRef, new JObject { ["scene"] = sceneRef }, "not_found");
            }
            bool ok = EditorSceneManager.SetActiveScene(scene);
            return ToolResult.Success(ok ? "Active scene set" : "Failed to set active scene", new JObject
            {
                ["activeScene"] = scene.name,
                ["path"] = scene.path ?? string.Empty,
                ["success"] = ok
            });
        }

        private static JObject MoveToScene(JObject args)
        {
            string sceneRef = ToolArgs.GetString(args, "scene", ToolArgs.GetString(args, "targetScene", ToolArgs.GetString(args, "path", null)));
            if (string.IsNullOrEmpty(sceneRef))
            {
                return ToolResult.Error("Missing required argument: scene (destination loaded scene name or path)", null, "invalid_params");
            }
            Scene destination = FindLoadedScene(sceneRef);
            if (!destination.IsValid() || !destination.isLoaded)
            {
                return ToolResult.Error("Destination scene is not loaded: " + sceneRef, new JObject { ["scene"] = sceneRef }, "not_found");
            }
            string target = ToolArgs.GetString(args, "target", ToolArgs.GetString(args, "gameObject", null));
            if (string.IsNullOrEmpty(target))
            {
                return ToolResult.Error("Missing required argument: target (root GameObject path or name)", null, "invalid_params");
            }
            GameObject go = ToolHelpers.FindGameObject(target);
            if (go == null)
            {
                return ToolResult.Error("GameObject not found: " + target, new JObject { ["target"] = target }, "not_found");
            }
            if (go.transform.parent != null)
            {
                return ToolResult.Error("Only root GameObjects can be moved between scenes: " + target, new JObject { ["target"] = target }, "invalid_state");
            }
            if (go.scene == destination)
            {
                return ToolResult.Success("GameObject is already in scene " + destination.name, new JObject
                {
                    ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                    ["scene"] = destination.name
                });
            }
            EditorSceneManager.MoveGameObjectToScene(go, destination);
            EditorSceneManager.MarkSceneDirty(destination);
            return ToolResult.Success("GameObject moved", new JObject
            {
                ["moved"] = true,
                ["gameObject"] = go.name,
                ["scene"] = destination.name,
                ["scenePath"] = destination.path ?? string.Empty
            });
        }

        private static JObject GetInfo()
        {
            Scene active = SceneManager.GetActiveScene();
            var openScenes = new JArray();
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                openScenes.Add(new JObject
                {
                    ["name"] = scene.name,
                    ["path"] = scene.path ?? string.Empty,
                    ["isActive"] = scene == active,
                    ["isDirty"] = scene.isDirty,
                    ["rootCount"] = scene.rootCount,
                    ["isLoaded"] = scene.isLoaded
                });
            }
            var data = new JObject
            {
                ["activeScene"] = new JObject
                {
                    ["name"] = active.name,
                    ["path"] = active.path ?? string.Empty,
                    ["isDirty"] = active.IsValid() && active.isDirty,
                    ["rootCount"] = active.IsValid() ? active.rootCount : 0,
                    ["isValid"] = active.IsValid()
                },
                ["openScenes"] = openScenes,
                ["sceneCount"] = count
            };
            return ToolResult.Success("Scene info", data);
        }

        private static JObject GetHierarchy(JObject args)
        {
            int depth = ToolArgs.GetInt(args, "depth", 3);
            if (depth < 1)
            {
                depth = 1;
            }
            if (depth > 10)
            {
                depth = 10;
            }
            bool includeComponents = ToolArgs.GetBool(args, "includeComponents", false);
            Scene active = SceneManager.GetActiveScene();
            var roots = new JArray();
            bool truncated = false;
            if (active.IsValid())
            {
                GameObject[] rootObjects = active.GetRootGameObjects();
                for (int i = 0; i < rootObjects.Length; i++)
                {
                    roots.Add(BuildNode(rootObjects[i].transform, 1, depth, includeComponents, ref truncated));
                }
            }
            return ToolResult.Success("Scene hierarchy", new JObject
            {
                ["scene"] = active.name,
                ["scenePath"] = active.path ?? string.Empty,
                ["depth"] = depth,
                ["truncated"] = truncated,
                ["roots"] = roots
            });
        }

        private static JObject BuildNode(Transform transform, int level, int maxDepth, bool includeComponents, ref bool truncated)
        {
            var node = new JObject
            {
                ["name"] = transform.name,
                ["activeSelf"] = transform.gameObject.activeSelf,
                ["instanceId"] = McpCompat.GetObjectId(transform.gameObject)
            };
            if (includeComponents)
            {
                node["components"] = new JArray(transform.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name));
            }
            var children = new JArray();
            if (level < maxDepth)
            {
                for (int i = 0; i < transform.childCount; i++)
                {
                    children.Add(BuildNode(transform.GetChild(i), level + 1, maxDepth, includeComponents, ref truncated));
                }
            }
            else if (transform.childCount > 0)
            {
                truncated = true;
            }
            node["children"] = children;
            node["childCount"] = transform.childCount;
            return node;
        }

        private static JObject Open(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.RequireString(args, "path"));
            if (path == null)
            {
                return ToolResult.Error("Invalid scene path; must be under Assets/", null, "invalid_path");
            }
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null)
            {
                return ToolResult.Error("Scene not found: " + path, null, "not_found");
            }
            string mode = (ToolArgs.GetString(args, "mode", "single") ?? "single").ToLowerInvariant();
            OpenSceneMode openMode = mode == "additive" ? OpenSceneMode.Additive : OpenSceneMode.Single;
            Scene scene = EditorSceneManager.OpenScene(path, openMode);
            return ToolResult.Success("Scene opened", new JObject
            {
                ["name"] = scene.name,
                ["path"] = scene.path,
                ["mode"] = mode,
                ["rootCount"] = scene.IsValid() ? scene.rootCount : 0
            });
        }

        private static JObject Save()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid())
            {
                return ToolResult.Error("No active scene to save", null, "invalid_state");
            }
            if (string.IsNullOrEmpty(scene.path))
            {
                return ToolResult.Error("Active scene has no asset path; use save_as with a path", null, "invalid_state");
            }
            bool saved = EditorSceneManager.SaveScene(scene);
            return ToolResult.Success(saved ? "Scene saved" : "Scene save failed", new JObject
            {
                ["saved"] = saved,
                ["path"] = scene.path
            });
        }

        private static JObject SaveAs(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.RequireString(args, "path"));
            if (path == null || !path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid scene path; must be an Assets/.../*.unity path", null, "invalid_path");
            }
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid())
            {
                return ToolResult.Error("No active scene to save", null, "invalid_state");
            }
            ToolHelpers.EnsureAssetFolderForFile(path);
            bool saved = EditorSceneManager.SaveScene(scene, path);
            AssetDatabase.Refresh();
            return ToolResult.Success(saved ? "Scene saved as " + path : "Scene save_as failed", new JObject
            {
                ["saved"] = saved,
                ["path"] = path
            });
        }

        private static JObject NewScene(JObject args)
        {
            string setup = (ToolArgs.GetString(args, "setup", "default") ?? "default").ToLowerInvariant();
            NewSceneSetup sceneSetup = setup == "empty" ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            Scene scene = EditorSceneManager.NewScene(sceneSetup, NewSceneMode.Single);
            return ToolResult.Success("New scene created", new JObject
            {
                ["name"] = scene.name,
                ["path"] = scene.path ?? string.Empty,
                ["rootCount"] = scene.rootCount,
                ["setup"] = setup
            });
        }

        private static JObject Close(JObject args)
        {
            string requested = ToolArgs.GetString(args, "path");
            Scene scene;
            if (!string.IsNullOrEmpty(requested))
            {
                string normalized = ToolHelpers.NormalizeAssetPath(requested);
                if (normalized == null)
                {
                    return ToolResult.Error("Invalid scene path", null, "invalid_path");
                }
                scene = SceneManager.GetSceneByPath(normalized);
            }
            else
            {
                scene = SceneManager.GetActiveScene();
            }
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return ToolResult.Error("Scene is not open", null, "not_found");
            }
            if (SceneManager.sceneCount <= 1)
            {
                return ToolResult.Error("Cannot close the last open scene", null, "invalid_state");
            }
            bool closed = EditorSceneManager.CloseScene(scene, true);
            return ToolResult.Success(closed ? "Scene closed" : "Scene close failed", new JObject
            {
                ["closed"] = closed,
                ["path"] = scene.path ?? string.Empty
            });
        }

        private static JObject ListScenes(JObject args)
        {
            string folderArg = ToolArgs.GetString(args, "folder", "Assets");
            string folder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folderArg) ? "Assets" : folderArg);
            if (folder == null || !AssetDatabase.IsValidFolder(folder))
            {
                return ToolResult.Error("Folder not found: " + folderArg, null, "not_found");
            }
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            if (limit > 1000)
            {
                limit = 1000;
            }
            bool hasFilter = args != null && args["filter"] != null && args["filter"].Type == JTokenType.String;
            string filter = hasFilter ? (args["filter"].Value<string>() ?? string.Empty).Trim() : string.Empty;

            var buildStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            EditorBuildSettingsScene[] buildScenes = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
            for (int i = 0; i < buildScenes.Length; i++)
            {
                if (!string.IsNullOrEmpty(buildScenes[i].path))
                {
                    buildStates[buildScenes[i].path] = buildScenes[i].enabled;
                }
            }
            var openPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene openScene = SceneManager.GetSceneAt(i);
                if (!string.IsNullOrEmpty(openScene.path))
                {
                    openPaths.Add(openScene.path);
                }
            }

            string[] guids = AssetDatabase.FindAssets("t:Scene", new[] { folder });
            List<string> paths = guids
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => !string.IsNullOrEmpty(p) && p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!string.IsNullOrEmpty(filter))
            {
                paths = paths.Where(p => p.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || Path.GetFileNameWithoutExtension(p).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                string path = paths[i];
                bool enabled;
                bool inBuild = buildStates.TryGetValue(path, out enabled);
                items.Add(new JObject
                {
                    ["path"] = path,
                    ["name"] = Path.GetFileNameWithoutExtension(path),
                    ["guid"] = AssetDatabase.AssetPathToGUID(path),
                    ["inBuildSettings"] = inBuild,
                    ["enabledInBuild"] = inBuild && enabled,
                    ["isOpen"] = openPaths.Contains(path)
                });
            }
            return ToolResult.Success("Found " + paths.Count + " scene(s)", new JObject
            {
                ["folder"] = folder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["scenes"] = items
            });
        }

        private static JObject GetBuildSettings()
        {
            var scenes = new JArray();
            EditorBuildSettingsScene[] buildScenes = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
            for (int i = 0; i < buildScenes.Length; i++)
            {
                scenes.Add(new JObject
                {
                    ["path"] = buildScenes[i].path,
                    ["name"] = Path.GetFileNameWithoutExtension(buildScenes[i].path),
                    ["enabled"] = buildScenes[i].enabled
                });
            }
            return ToolResult.Success("Build settings scenes", new JObject
            {
                ["count"] = scenes.Count,
                ["scenes"] = scenes
            });
        }

        private static JObject SetBuildSettings(JObject args)
        {
            JToken token = args != null ? args["scenes"] : null;
            if (token == null || token.Type != JTokenType.Array)
            {
                return ToolResult.Error("Missing required argument: scenes (array)", null, "invalid_params");
            }
            var list = new List<EditorBuildSettingsScene>();
            foreach (JToken item in (JArray)token)
            {
                string path = null;
                bool enabled = true;
                if (item.Type == JTokenType.String)
                {
                    path = item.Value<string>();
                }
                else if (item.Type == JTokenType.Object)
                {
                    path = item.Value<string>("path");
                    JToken enabledToken = item["enabled"];
                    if (enabledToken != null && enabledToken.Type != JTokenType.Null)
                    {
                        try
                        {
                            enabled = enabledToken.Value<bool>();
                        }
                        catch
                        {
                            enabled = true;
                        }
                    }
                }
                if (string.IsNullOrEmpty(path))
                {
                    return ToolResult.Error("Each scene entry needs a path", null, "invalid_params");
                }
                string normalized = ToolHelpers.NormalizeAssetPath(path);
                if (normalized == null)
                {
                    return ToolResult.Error("Invalid scene path: " + path, null, "invalid_path");
                }
                list.Add(new EditorBuildSettingsScene(normalized, enabled));
            }
            EditorBuildSettings.scenes = list.ToArray();
            return GetBuildSettings();
        }
    }
}
