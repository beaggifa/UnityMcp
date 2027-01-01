using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class PrefabTools
    {
        [McpTool("manage_prefab", Description = "Inspect, create, instantiate, unpack and manage overrides of prefabs.", Groups = new[] { "core" })]
        public static JObject manage_prefab(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_info":
                    return GetInfo(args);
                case "instantiate":
                    return Instantiate(args);
                case "create":
                    return Create(args);
                case "unpack":
                    return Unpack(args);
                case "apply_overrides":
                    return ApplyOverrides(args);
                case "apply":
                    return ApplyOverrides(args);
                case "revert_overrides":
                    return RevertOverrides(args);
                case "get_overrides":
                    return GetOverrides(args);
                case "open":
                    return OpenPrefab(args);
                case "close":
                    return ClosePrefab(args);
                case "save":
                    return SavePrefab(args);
                case "modify":
                    return ModifyPrefab(args);
                case "delete":
                    return DeletePrefab(args);
                default:
                    return ToolResult.Error("Unknown action for manage_prefab: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_prefab_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Inspect, create, instantiate, unpack and manage prefab overrides.",
                new[] { "get_info", "instantiate", "create", "unpack", "apply_overrides", "apply", "revert_overrides", "get_overrides", "open", "close", "save", "modify", "delete" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject transform path, name, instance id key or prefab asset path")),
                ToolSchemaBuilder.Prop("prefab", ToolSchemaBuilder.String("Prefab asset path for instantiate")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Prefab asset path (Assets/.../*.prefab) for create/open/save/modify/delete")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Name for the instantiated instance")),
                ToolSchemaBuilder.Prop("parent", ToolSchemaBuilder.String("Parent transform path for instantiate")),
                ToolSchemaBuilder.Prop("position", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "World position [x, y, z]")),
                ToolSchemaBuilder.Prop("localPosition", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Local position [x, y, z]")),
                ToolSchemaBuilder.Prop("eulerAngles", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "World rotation euler angles [x, y, z]")),
                ToolSchemaBuilder.Prop("localEulerAngles", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Local rotation euler angles [x, y, z]")),
                ToolSchemaBuilder.Prop("localScale", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Local scale [x, y, z]")),
                ToolSchemaBuilder.Prop("unpack", ToolSchemaBuilder.Boolean("Unpack instance after instantiate")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing prefab asset on create")),
                ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("Unpack mode", "outermost", "complete")),
                ToolSchemaBuilder.Prop("targetPath", ToolSchemaBuilder.String("Relative child path or name inside prefab contents for modify (empty = prefab root)")),
                ToolSchemaBuilder.Prop("component", ToolSchemaBuilder.String("Component type name on target for modify")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Component member values keyed by property name or dotted path")),
                ToolSchemaBuilder.Prop("active", ToolSchemaBuilder.Boolean("Active state of the target GameObject in modify")),
                ToolSchemaBuilder.Prop("save", ToolSchemaBuilder.Boolean("For close: save the open prefab stage before closing")));
        }

        [McpTool("manage_prefabs", Description = "Community-compatible prefab tool: create_from_gameobject, get_info, get_hierarchy, modify_contents, open_prefab_stage, save_prefab_stage, close_prefab_stage.", Groups = new[] { "core" })]
        public static JObject manage_prefabs(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            JObject work = args != null ? (JObject)args.DeepClone() : new JObject();
            if (!ToolHelpers.Has(work, "path") && ToolHelpers.Has(work, "prefab_path"))
            {
                work["path"] = work["prefab_path"];
            }
            if (!ToolHelpers.Has(work, "target") && ToolHelpers.Has(work, "prefab_path") && action != "create_from_gameobject")
            {
                work["target"] = work["prefab_path"];
            }
            if (!ToolHelpers.Has(work, "path") && ToolHelpers.Has(work, "prefabPath"))
            {
                work["path"] = work["prefabPath"];
            }
            switch (action)
            {
                case "create_from_gameobject":
                    work["action"] = "create";
                    if (!ToolHelpers.Has(work, "target") && ToolHelpers.Has(work, "game_object_path"))
                    {
                        work["target"] = work["game_object_path"];
                    }
                    return manage_prefab(work, ctx);
                case "get_info":
                    return GetInfo(work);
                case "get_hierarchy":
                    return GetHierarchy(work);
                case "modify_contents":
                    work["action"] = "modify";
                    if (!ToolHelpers.Has(work, "targetPath") && ToolHelpers.Has(work, "target_path"))
                    {
                        work["targetPath"] = work["target_path"];
                    }
                    if (!ToolHelpers.Has(work, "targetPath") && ToolHelpers.Has(work, "relativePath"))
                    {
                        work["targetPath"] = work["relativePath"];
                    }
                    return manage_prefab(work, ctx);
                case "open_prefab_stage":
                    work["action"] = "open";
                    return manage_prefab(work, ctx);
                case "save_prefab_stage":
                    work["action"] = "save";
                    return manage_prefab(work, ctx);
                case "close_prefab_stage":
                    work["action"] = "close";
                    return manage_prefab(work, ctx);
                case "open":
                    work["action"] = "open";
                    return manage_prefab(work, ctx);
                case "save":
                    work["action"] = "save";
                    return manage_prefab(work, ctx);
                case "close":
                    work["action"] = "close";
                    return manage_prefab(work, ctx);
                case "modify":
                    work["action"] = "modify";
                    return manage_prefab(work, ctx);
                case "create":
                    work["action"] = "create";
                    return manage_prefab(work, ctx);
                default:
                    return ToolResult.Error("Unknown action for manage_prefabs: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_prefabs_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Community-compatible prefab management.",
                new[] { "create_from_gameobject", "get_info", "get_hierarchy", "modify_contents", "open_prefab_stage", "save_prefab_stage", "close_prefab_stage" },
                ToolSchemaBuilder.Prop("prefab_path", ToolSchemaBuilder.String("Prefab asset path (Assets/.../*.prefab)")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Prefab asset path")),
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("Scene GameObject path/name or prefab path")),
                ToolSchemaBuilder.Prop("game_object_path", ToolSchemaBuilder.String("Scene GameObject path for create_from_gameobject")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Prefab or object name")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing prefab")),
                ToolSchemaBuilder.Prop("depth", ToolSchemaBuilder.Integer("Hierarchy depth for get_hierarchy (default 4)")),
                ToolSchemaBuilder.Prop("includeComponents", ToolSchemaBuilder.Boolean("Include component type names in get_hierarchy")),
                ToolSchemaBuilder.Prop("target_path", ToolSchemaBuilder.String("Relative child path for modify_contents")),
                ToolSchemaBuilder.Prop("component", ToolSchemaBuilder.String("Component type for modify_contents properties")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Component property values")),
                ToolSchemaBuilder.Prop("save", ToolSchemaBuilder.Boolean("Save before closing the prefab stage")),
                ToolSchemaBuilder.Prop("position", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "World position [x,y,z]")),
                ToolSchemaBuilder.Prop("localPosition", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Local position [x,y,z]")),
                ToolSchemaBuilder.Prop("localScale", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Local scale [x,y,z]")),
                ToolSchemaBuilder.Prop("active", ToolSchemaBuilder.Boolean("Active state of the target in modify_contents")));
        }

        private static JObject GetHierarchy(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "prefab_path", ToolArgs.GetString(args, "prefabPath", null))));
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid prefab path; expected Assets/.../*.prefab", null, "invalid_path");
            }
            GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null)
            {
                return ToolResult.Error("Prefab not found: " + path, new JObject { ["path"] = path }, "not_found");
            }
            int depth = Mathf.Clamp(ToolArgs.GetInt(args, "depth", 4), 1, 10);
            bool includeComponents = ToolArgs.GetBool(args, "includeComponents", ToolArgs.GetBool(args, "include_components", true));
            JObject root = BuildPrefabNode(asset.transform, 0, depth, includeComponents);
            return ToolResult.Success("Prefab hierarchy", new JObject
            {
                ["path"] = path,
                ["root"] = root
            });
        }

        private static JObject BuildPrefabNode(Transform transform, int level, int maxDepth, bool includeComponents)
        {
            var node = new JObject
            {
                ["name"] = transform.name,
                ["path"] = ToolHelpers.GetTransformPath(transform),
                ["active"] = transform.gameObject.activeSelf,
                ["childCount"] = transform.childCount
            };
            if (includeComponents)
            {
                var types = new JArray();
                Component[] components = transform.GetComponents<Component>();
                for (int i = 0; i < components.Length; i++)
                {
                    types.Add(components[i] != null ? components[i].GetType().Name : "MissingScript");
                }
                node["components"] = types;
            }
            if (level < maxDepth && transform.childCount > 0)
            {
                var children = new JArray();
                for (int i = 0; i < transform.childCount; i++)
                {
                    children.Add(BuildPrefabNode(transform.GetChild(i), level + 1, maxDepth, includeComponents));
                }
                node["children"] = children;
            }
            return node;
        }

        private static JObject GetInfo(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string assetPath = AssetDatabase.GetAssetPath(go);
            PrefabAssetType assetType = string.IsNullOrEmpty(assetPath) ? PrefabAssetType.NotAPrefab : PrefabUtility.GetPrefabAssetType(go);
            if (assetType == PrefabAssetType.NotAPrefab)
            {
                return ToolResult.Error("Target is not a prefab asset or prefab instance: " + go.name, new JObject
                {
                    ["gameObject"] = ToolHelpers.GameObjectSummary(go)
                }, "not_prefab");
            }
            bool isInstance = PrefabUtility.IsPartOfPrefabInstance(go);
            bool isAsset = PrefabUtility.IsPartOfPrefabAsset(go);
            string instanceRootPath = null;
            string outermostRootPath = null;
            int overridesCount = 0;
            if (isInstance)
            {
                GameObject instanceRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
                if (instanceRoot != null)
                {
                    instanceRootPath = ToolHelpers.GetTransformPath(instanceRoot.transform);
                    outermostRootPath = instanceRootPath;
                    overridesCount = PrefabUtility.GetObjectOverrides(instanceRoot, false).Count + PrefabUtility.GetPropertyModifications(instanceRoot).Length;
                }
            }
            var data = new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["prefabAssetPath"] = assetPath ?? string.Empty,
                ["guid"] = string.IsNullOrEmpty(assetPath) ? string.Empty : AssetDatabase.AssetPathToGUID(assetPath),
                ["prefabType"] = assetType.ToString(),
                ["isVariant"] = PrefabUtility.IsPartOfVariantPrefab(go),
                ["isPartOfPrefabInstance"] = isInstance,
                ["isPartOfPrefabAsset"] = isAsset,
                ["isInstanceRoot"] = PrefabUtility.IsAnyPrefabInstanceRoot(go),
                ["instanceRootPath"] = instanceRootPath,
                ["outermostRootPath"] = outermostRootPath,
                ["overridesCount"] = overridesCount,
                ["childCount"] = go.transform.childCount
            };
            if (isInstance)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(go);
                if (source != null)
                {
                    data["sourceAssetPath"] = AssetDatabase.GetAssetPath(source);
                }
            }
            return ToolResult.Success("Prefab info", data);
        }

        private static JObject Instantiate(JObject args)
        {
            string prefabPath = ToolArgs.GetString(args, "prefab", null);
            if (string.IsNullOrEmpty(prefabPath))
            {
                prefabPath = ToolArgs.GetString(args, "path", null);
            }
            if (string.IsNullOrEmpty(prefabPath))
            {
                prefabPath = ToolArgs.GetString(args, "target", null);
            }
            if (string.IsNullOrEmpty(prefabPath))
            {
                return ToolResult.Error("Missing prefab path (provide prefab or path)", null, "invalid_params");
            }
            string normalized = ToolHelpers.NormalizeAssetPath(prefabPath);
            GameObject prefabAsset = null;
            if (normalized != null)
            {
                prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(normalized);
            }
            else
            {
                GameObject sceneObject = ToolHelpers.FindGameObject(prefabPath);
                if (sceneObject != null)
                {
                    prefabAsset = PrefabUtility.GetCorrespondingObjectFromSource(sceneObject);
                    if (prefabAsset == null && AssetDatabase.GetAssetPath(sceneObject).Length > 0)
                    {
                        prefabAsset = sceneObject;
                    }
                }
            }
            if (prefabAsset == null)
            {
                return ToolResult.Error("Prefab not found: " + prefabPath, null, "not_found");
            }
            if (PrefabUtility.GetPrefabAssetType(prefabAsset) == PrefabAssetType.NotAPrefab)
            {
                return ToolResult.Error("Asset is not a prefab: " + prefabPath, null, "not_prefab");
            }

            Transform parent = null;
            string parentPath = ToolArgs.GetString(args, "parent", null);
            if (!string.IsNullOrEmpty(parentPath))
            {
                GameObject parentObject = ToolHelpers.FindGameObject(parentPath);
                if (parentObject == null)
                {
                    return ToolResult.Error("Parent GameObject not found: " + parentPath, null, "not_found");
                }
                parent = parentObject.transform;
            }
            GameObject instance = parent != null
                ? PrefabUtility.InstantiatePrefab(prefabAsset, parent) as GameObject
                : PrefabUtility.InstantiatePrefab(prefabAsset) as GameObject;
            if (instance == null)
            {
                return ToolResult.Error("Prefab instantiate failed", null, "exception");
            }
            Undo.RegisterCreatedObjectUndo(instance, "Instantiate Prefab");
            string name = ToolArgs.GetString(args, "name", null);
            if (!string.IsNullOrEmpty(name))
            {
                instance.name = name;
            }
            Vector3 v;
            if (args["position"] != null && ToolHelpers.TryVector3(args["position"], out v))
            {
                instance.transform.position = v;
            }
            if (args["eulerAngles"] != null && ToolHelpers.TryVector3(args["eulerAngles"], out v))
            {
                instance.transform.eulerAngles = v;
            }
            bool unpacked = false;
            if (ToolArgs.GetBool(args, "unpack", false))
            {
                GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(instance) ?? instance;
                PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                unpacked = true;
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Prefab instantiated", new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectDetails(instance),
                ["prefabAssetPath"] = AssetDatabase.GetAssetPath(prefabAsset),
                ["unpacked"] = unpacked
            });
        }

        private static JObject Create(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            if (PrefabUtility.IsPartOfPrefabAsset(go))
            {
                return ToolResult.Error("Cannot create a prefab from a prefab asset; pass a scene GameObject", null, "invalid_operation");
            }
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid prefab path; expected Assets/.../*.prefab", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            bool exists = File.Exists(ToolHelpers.AssetPathToFullPath(path));
            if (exists && !overwrite)
            {
                return ToolResult.Error("Prefab already exists: " + path, new JObject { ["path"] = path }, "already_exists");
            }
            ToolHelpers.EnsureAssetFolderForFile(path);
            GameObject asset = PrefabUtility.SaveAsPrefabAsset(go, path);
            if (asset == null)
            {
                return ToolResult.Error("Failed to save prefab: " + path, null, "exception");
            }
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Prefab saved", new JObject
            {
                ["path"] = path,
                ["guid"] = AssetDatabase.AssetPathToGUID(path),
                ["overwritten"] = exists,
                ["source"] = ToolHelpers.GameObjectSummary(go)
            });
        }

        private static JObject Unpack(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
            {
                return ToolResult.Error("GameObject is not a prefab instance: " + go.name, null, "not_prefab");
            }
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null)
            {
                return ToolResult.Error("Prefab instance root not found", null, "not_prefab");
            }
            if (go != root && !PrefabUtility.IsAnyPrefabInstanceRoot(go))
            {
                return ToolResult.Error("Target is inside a prefab instance; unpack the instance root '" + ToolHelpers.GetTransformPath(root.transform) + "' instead", null, "invalid_operation");
            }
            string mode = (ToolArgs.GetString(args, "mode", "complete") ?? "complete").ToLowerInvariant();
            PrefabUnpackMode unpackMode = mode == "outermost" ? PrefabUnpackMode.OutermostRoot : PrefabUnpackMode.Completely;
            if (mode != "outermost" && mode != "complete")
            {
                return ToolResult.Error("Invalid unpack mode: " + mode + " (use complete or outermost)", null, "invalid_params");
            }
            Undo.RegisterFullObjectHierarchyUndo(go, "Unpack Prefab");
            PrefabUtility.UnpackPrefabInstance(go, unpackMode, InteractionMode.AutomatedAction);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Prefab unpacked", new JObject
            {
                ["path"] = ToolHelpers.GetTransformPath(go.transform),
                ["mode"] = mode
            });
        }

        private static JObject ApplyOverrides(JObject args)
        {
            GameObject root;
            string error = ResolveInstanceRoot(args, out root);
            if (root == null)
            {
                return ToolResult.Error(error, null, "invalid_state");
            }
            string assetPath = GetNearestPrefabAssetPath(root);
            PrefabUtility.ApplyPrefabInstance(root, InteractionMode.AutomatedAction);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Prefab overrides applied", new JObject
            {
                ["instanceRoot"] = ToolHelpers.GetTransformPath(root.transform),
                ["prefabAssetPath"] = assetPath ?? string.Empty
            });
        }

        private static JObject RevertOverrides(JObject args)
        {
            GameObject root;
            string error = ResolveInstanceRoot(args, out root);
            if (root == null)
            {
                return ToolResult.Error(error, null, "invalid_state");
            }
            PrefabUtility.RevertPrefabInstance(root, InteractionMode.AutomatedAction);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Prefab overrides reverted", new JObject
            {
                ["instanceRoot"] = ToolHelpers.GetTransformPath(root.transform)
            });
        }

        private static JObject GetOverrides(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
            {
                return ToolResult.Error("GameObject is not a prefab instance", null, "not_prefab");
            }
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null)
            {
                return ToolResult.Error("Prefab instance root not found", null, "not_prefab");
            }
            var objectOverrides = new JArray();
            foreach (ObjectOverride entry in PrefabUtility.GetObjectOverrides(root, false))
            {
                var item = new JObject
                {
                    ["instanceObject"] = entry.instanceObject != null ? entry.instanceObject.GetType().Name + ":" + entry.instanceObject.name : null,
                    ["instanceObjectPath"] = entry.instanceObject != null ? AssetDatabase.GetAssetPath(entry.instanceObject) : null,
                    ["assetObject"] = entry.GetAssetObject() != null ? entry.GetAssetObject().GetType().Name + ":" + entry.GetAssetObject().name : null
                };
                GameObject instanceGo = entry.instanceObject as GameObject;
                Component instanceComp = entry.instanceObject as Component;
                if (instanceGo != null)
                {
                    item["gameObjectPath"] = ToolHelpers.GetTransformPath(instanceGo.transform);
                }
                else if (instanceComp != null)
                {
                    item["gameObjectPath"] = ToolHelpers.GetTransformPath(instanceComp.gameObject.transform);
                }
                objectOverrides.Add(item);
            }
            var modifications = new JArray();
            PropertyModification[] mods = PrefabUtility.GetPropertyModifications(root) ?? new PropertyModification[0];
            for (int i = 0; i < mods.Length; i++)
            {
                PropertyModification mod = mods[i];
                modifications.Add(new JObject
                {
                    ["target"] = mod.target != null ? mod.target.GetType().Name + ":" + mod.target.name : null,
                    ["targetPath"] = mod.target != null ? ToolHelpers.GetTransformPath(mod.target is Component ? ((Component)mod.target).gameObject.transform : mod.target is GameObject ? ((GameObject)mod.target).transform : root.transform) : null,
                    ["propertyPath"] = mod.propertyPath,
                    ["value"] = mod.value,
                    ["objectReference"] = mod.objectReference != null ? mod.objectReference.name : null
                });
            }
            var addedObjects = new JArray(PrefabUtility.GetAddedGameObjects(root).Select(g => ToolHelpers.GetTransformPath(g.instanceGameObject != null ? g.instanceGameObject.transform : null)));
            var removedObjects = new JArray(GetRemovedGameObjectsCompat(root).Select(g => ToolHelpers.GetTransformPath(g != null ? g.transform : null)));
            var addedComponents = new JArray(PrefabUtility.GetAddedComponents(root).Select(c => c.instanceComponent != null ? c.instanceComponent.GetType().Name : null));
            var removedComponents = new JArray(PrefabUtility.GetRemovedComponents(root).Select(c => c.assetComponent != null ? c.assetComponent.GetType().Name : null));
            return ToolResult.Success("Prefab overrides", new JObject
            {
                ["instanceRoot"] = ToolHelpers.GetTransformPath(root.transform),
                ["prefabAssetPath"] = GetNearestPrefabAssetPath(root) ?? string.Empty,
                ["propertyModificationCount"] = modifications.Count,
                ["objectOverrideCount"] = objectOverrides.Count,
                ["propertyModifications"] = modifications,
                ["objectOverrides"] = objectOverrides,
                ["addedGameObjects"] = addedObjects,
                ["removedGameObjects"] = removedObjects,
                ["addedComponents"] = addedComponents,
                ["removedComponents"] = removedComponents
            });
        }

        private static string GetNearestPrefabAssetPath(GameObject root)
        {
            if (root == null)
            {
                return null;
            }
            try
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root);
                if (source == null)
                {
                    source = PrefabUtility.GetCorrespondingObjectFromSource(root);
                }
                if (source != null)
                {
                    string path = AssetDatabase.GetAssetPath(source);
                    if (!string.IsNullOrEmpty(path))
                    {
                        return path;
                    }
                }
            }
            catch
            {
            }
            try
            {
                MethodInfo method = typeof(PrefabUtility).GetMethod("GetPrefabAssetPathOfNearestPrefabInstanceRoot", BindingFlags.Public | BindingFlags.Static);
                if (method != null)
                {
                    return method.Invoke(null, new object[] { root }) as string;
                }
            }
            catch
            {
            }
            return null;
        }

        private static GameObject[] GetRemovedGameObjectsCompat(GameObject root)
        {
            try
            {
                MethodInfo method = typeof(PrefabUtility).GetMethod("GetRemovedGameObjects", BindingFlags.Public | BindingFlags.Static);
                if (method == null)
                {
                    return new GameObject[0];
                }
                object result = method.Invoke(null, new object[] { root });
                System.Collections.IEnumerable enumerable = result as System.Collections.IEnumerable;
                if (enumerable == null)
                {
                    return new GameObject[0];
                }
                var list = new System.Collections.Generic.List<GameObject>();
                foreach (object item in enumerable)
                {
                    if (item == null)
                    {
                        continue;
                    }
                    PropertyInfo prop = item.GetType().GetProperty("assetGameObject");
                    if (prop != null)
                    {
                        GameObject go = prop.GetValue(item, null) as GameObject;
                        if (go != null)
                        {
                            list.Add(go);
                        }
                    }
                }
                return list.ToArray();
            }
            catch
            {
                return new GameObject[0];
            }
        }

        private static string ResolveInstanceRoot(JObject args, out GameObject root)
        {
            root = null;
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return error;
            }
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
            {
                return "GameObject is not a prefab instance";
            }
            root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null)
            {
                return "Prefab instance root not found";
            }
            return null;
        }

        private static JObject OpenPrefab(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "prefab", null)));
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid prefab path; expected Assets/.../*.prefab", null, "invalid_path");
            }
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
            {
                return ToolResult.Error("Prefab not found: " + path, null, "not_found");
            }
            PrefabStage stage;
            try
            {
                stage = PrefabStageUtility.OpenPrefab(path);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to open prefab stage: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            if (stage == null)
            {
                return ToolResult.Error("Prefab stage could not be opened (requires an interactive Editor, not available in batchmode): " + path, new JObject { ["path"] = path }, "not_supported");
            }
            GameObject root = stage.prefabContentsRoot;
            return ToolResult.Success("Prefab opened in isolation mode", new JObject
            {
                ["path"] = path,
                ["stagePath"] = stage.assetPath ?? path,
                ["root"] = root != null ? ToolHelpers.GameObjectSummary(root) : null
            });
        }

        private static bool SaveStageContents(PrefabStage stage, out string error)
        {
            error = null;
            if (stage == null || stage.prefabContentsRoot == null)
            {
                error = "Prefab stage has no contents root";
                return false;
            }
            string assetPath = stage.assetPath;
            if (string.IsNullOrEmpty(assetPath))
            {
                error = "Prefab stage has no asset path";
                return false;
            }
            try
            {
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(stage.prefabContentsRoot, assetPath);
                if (saved == null)
                {
                    error = "Failed to save prefab stage contents to " + assetPath;
                    return false;
                }
                AssetDatabase.SaveAssets();
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to save prefab stage: " + ex.Message;
                return false;
            }
        }

        private static JObject ClosePrefab(JObject args)
        {
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage == null)
            {
                return ToolResult.Error("No prefab stage is currently open", null, "invalid_state");
            }
            string assetPath = stage.assetPath ?? string.Empty;
            bool save = ToolArgs.GetBool(args, "save", false);
            bool saved = false;
            if (save)
            {
                string saveError;
                if (!SaveStageContents(stage, out saveError))
                {
                    return ToolResult.Error(saveError, new JObject { ["path"] = assetPath }, "exception");
                }
                saved = true;
            }
            StageUtility.GoToMainStage();
            return ToolResult.Success("Prefab stage closed", new JObject
            {
                ["path"] = assetPath,
                ["saved"] = saved,
                ["closed"] = true
            });
        }

        private static JObject SavePrefab(JObject args)
        {
            string pathArg = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && (pathArg == null || string.Equals(stage.assetPath, pathArg, StringComparison.OrdinalIgnoreCase)))
            {
                string saveError;
                if (!SaveStageContents(stage, out saveError))
                {
                    return ToolResult.Error(saveError, new JObject { ["path"] = stage.assetPath ?? string.Empty }, "exception");
                }
                return ToolResult.Success("Prefab stage saved", new JObject
                {
                    ["path"] = stage.assetPath ?? string.Empty,
                    ["saved"] = true,
                    ["stage"] = true
                });
            }
            if (!string.IsNullOrEmpty(ToolArgs.GetString(args, "target", null)))
            {
                GameObject root;
                string resolveError = ResolveInstanceRoot(args, out root);
                if (root == null)
                {
                    return ToolResult.Error(resolveError, null, "invalid_state");
                }
                return ApplyOverrides(args);
            }
            if (pathArg != null && pathArg.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(pathArg) == null)
                {
                    return ToolResult.Error("Prefab not found: " + pathArg, new JObject { ["path"] = pathArg }, "not_found");
                }
                AssetDatabase.SaveAssets();
                return ToolResult.Success("Prefab asset saved (no open prefab stage)", new JObject
                {
                    ["path"] = pathArg,
                    ["saved"] = true,
                    ["stage"] = false
                });
            }
            return ToolResult.Error("Nothing to save: open a prefab with action=open or pass a prefab path / instance target", null, "invalid_state");
        }

        private static JObject ModifyPrefab(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "prefab", null)));
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid prefab path; expected Assets/.../*.prefab", null, "invalid_path");
            }
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
            {
                return ToolResult.Error("Prefab not found: " + path, null, "not_found");
            }
            string targetPath = ToolArgs.GetString(args, "targetPath", ToolArgs.GetString(args, "relativePath", null));
            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                if (contents == null)
                {
                    return ToolResult.Error("Failed to load prefab contents: " + path, null, "exception");
                }
                GameObject target = ResolveContentsTarget(contents, targetPath);
                if (target == null)
                {
                    return ToolResult.Error("Target not found inside prefab: " + targetPath, new JObject { ["path"] = path, ["targetPath"] = targetPath }, "not_found");
                }
                Transform targetTransform = target.transform;
                Vector3 v;
                if (args["position"] != null && ToolHelpers.TryVector3(args["position"], out v))
                {
                    targetTransform.position = v;
                }
                if (args["localPosition"] != null && ToolHelpers.TryVector3(args["localPosition"], out v))
                {
                    targetTransform.localPosition = v;
                }
                if (args["eulerAngles"] != null && ToolHelpers.TryVector3(args["eulerAngles"], out v))
                {
                    targetTransform.eulerAngles = v;
                }
                if (args["localEulerAngles"] != null && ToolHelpers.TryVector3(args["localEulerAngles"], out v))
                {
                    targetTransform.localEulerAngles = v;
                }
                if (args["localScale"] != null && ToolHelpers.TryVector3(args["localScale"], out v))
                {
                    targetTransform.localScale = v;
                }
                if (args["name"] != null)
                {
                    string newName = ToolArgs.GetString(args, "name");
                    if (!string.IsNullOrEmpty(newName))
                    {
                        target.name = newName;
                    }
                }
                if (args["active"] != null)
                {
                    target.SetActive(ToolArgs.GetBool(args, "active", target.activeSelf));
                }
                JObject properties = args["properties"] as JObject;
                if (properties != null && properties.Count > 0)
                {
                    string componentName = ToolArgs.GetString(args, "component", null);
                    if (string.IsNullOrEmpty(componentName))
                    {
                        return ToolResult.Error("Missing required argument: component (required when properties are provided)", null, "invalid_params");
                    }
                    Component component = ResolveComponent(target, componentName);
                    if (component == null)
                    {
                        return ToolResult.Error("Component not found on prefab target '" + target.name + "': " + componentName, null, "not_found");
                    }
                    foreach (JProperty property in properties.Properties())
                    {
                        string setError = GameObjectTools.SetMemberPath(component, property.Name, property.Value);
                        if (setError != null)
                        {
                            return ToolResult.Error(setError, new JObject { ["property"] = property.Name, ["component"] = component.GetType().Name }, "invalid_property");
                        }
                    }
                }
                GameObject savedAsset = PrefabUtility.SaveAsPrefabAsset(contents, path);
                if (savedAsset == null)
                {
                    return ToolResult.Error("Failed to save prefab: " + path, null, "exception");
                }
                AssetDatabase.SaveAssets();
                return ToolResult.Success("Prefab modified", new JObject
                {
                    ["path"] = path,
                    ["targetPath"] = ToolHelpers.GetTransformPath(target.transform),
                    ["guid"] = AssetDatabase.AssetPathToGUID(path)
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to modify prefab: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            finally
            {
                if (contents != null)
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
        }

        private static GameObject ResolveContentsTarget(GameObject root, string targetPath)
        {
            if (root == null)
            {
                return null;
            }
            if (string.IsNullOrEmpty(targetPath))
            {
                return root;
            }
            string wanted = targetPath.Trim().Trim('/');
            if (wanted.Length == 0 || wanted == "." || string.Equals(wanted, root.name, StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }
            Transform direct = root.transform.Find(wanted);
            if (direct != null)
            {
                return direct.gameObject;
            }
            string rootPath = ToolHelpers.GetTransformPath(root.transform);
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == root.transform)
                {
                    continue;
                }
                string full = ToolHelpers.GetTransformPath(all[i]);
                string relative = full.StartsWith(rootPath + "/", StringComparison.Ordinal) ? full.Substring(rootPath.Length + 1) : full;
                if (string.Equals(relative, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(full, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i].gameObject;
                }
            }
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != root.transform && string.Equals(all[i].name, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i].gameObject;
                }
            }
            return null;
        }

        private static Component ResolveComponent(GameObject go, string componentName)
        {
            Type type = ToolHelpers.ResolveComponentType(componentName);
            if (type != null)
            {
                Component component = go.GetComponent(type);
                if (component != null)
                {
                    return component;
                }
            }
            return ToolHelpers.FindComponent(go, componentName);
        }

        private static JObject DeletePrefab(JObject args)
        {
            string path = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "prefab", null)));
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid prefab path; expected Assets/.../*.prefab", null, "invalid_path");
            }
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
            {
                return ToolResult.Error("Prefab not found: " + path, null, "not_found");
            }
            string guid = AssetDatabase.AssetPathToGUID(path);
            bool deleted = AssetDatabase.DeleteAsset(path);
            if (!deleted)
            {
                return ToolResult.Error("Failed to delete prefab: " + path, null, "exception");
            }
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Prefab deleted: " + path, new JObject
            {
                ["path"] = path,
                ["guid"] = guid,
                ["deleted"] = true
            });
        }
    }
}
