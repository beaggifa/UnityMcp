using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Focused component lifecycle operations compatible with community manage_components.</summary>
    public static class ComponentTools
    {
        [McpTool("manage_components", Description = "Add, remove and set properties on components by instance ID/name/path, with component_index for duplicate component types.", Groups = new[] { "core" })]
        public static JObject manage_components(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                return ToolResult.Error("Missing required argument: action (add, remove, set_property)", null, "invalid_params");
            }
            try
            {
                switch (action)
                {
                    case "add":
                        return Add(args);
                    case "remove":
                        return Remove(args);
                    case "set_property":
                        return SetProperty(args);
                    default:
                        return ToolResult.Error("Unknown action for manage_components: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("manage_components '" + action + "' failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject manage_components_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Manage component lifecycle operations on a GameObject.",
                new[] { "add", "remove", "set_property" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.Freeform("GameObject instance ID, name, path, or {instance_id|name|path}")),
                ToolSchemaBuilder.Prop("search_method", ToolSchemaBuilder.String("Target lookup method", "by_id", "by_name", "by_path")),
                ToolSchemaBuilder.Prop("component_type", ToolSchemaBuilder.String("Component type name, e.g. BoxCollider or UnityEngine.BoxCollider")),
                ToolSchemaBuilder.Prop("component_index", ToolSchemaBuilder.Integer("Zero-based index when multiple components of the same type exist")),
                ToolSchemaBuilder.Prop("property", ToolSchemaBuilder.String("Property or field name for set_property")),
                ToolSchemaBuilder.Prop("value", ToolSchemaBuilder.Freeform("Property value for set_property")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.Freeform("Object of property names to values, or a JSON string of one")));
        }

        private static JObject Add(JObject args)
        {
            GameObject go = ResolveTarget(args, out string error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string typeName = GetComponentTypeName(args);
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: component_type", null, "invalid_params");
            }
            Type type = ToolHelpers.ResolveComponentType(typeName);
            if (type == null)
            {
                return ToolResult.Error("Component type not found: " + typeName, new JObject { ["component_type"] = typeName }, "not_found");
            }
            if (type == typeof(Transform) || type == typeof(RectTransform))
            {
                return ToolResult.Error("Cannot add Transform or RectTransform; use manage_gameobject set_transform instead.", null, "invalid_params");
            }
            if (PrefabUtility.IsPartOfPrefabAsset(go))
            {
                return ToolResult.Error("Target is a prefab asset, not a scene instance: " + go.name, null, "invalid_state");
            }
            Component component = Undo.AddComponent(go, type);
            if (component == null)
            {
                return ToolResult.Error("Failed to add component '" + typeName + "' to '" + go.name + "'.", null, "operation_failed");
            }
            var errors = new List<string>();
            JObject properties = ParseProperties(args, errors);
            if (properties != null)
            {
                foreach (JProperty property in properties.Properties())
                {
                    string setError = GameObjectTools.SetMemberPath(component, property.Name, property.Value);
                    if (!string.IsNullOrEmpty(setError))
                    {
                        errors.Add(property.Name + ": " + setError);
                    }
                }
            }
            EditorUtility.SetDirty(component);
            RecordAndDirty(go, component);
            if (errors.Count > 0)
            {
                return ToolResult.Error("Component added but some properties failed: " + string.Join("; ", errors), new JObject
                {
                    ["instanceID"] = McpCompat.GetObjectId(go),
                    ["componentType"] = type.FullName,
                    ["componentInstanceID"] = McpCompat.GetObjectId(component),
                    ["errors"] = new JArray(errors)
                }, "property_failed");
            }
            return ToolResult.Success("Component '" + type.Name + "' added to '" + go.name + "'", new JObject
            {
                ["instanceID"] = McpCompat.GetObjectId(go),
                ["componentType"] = type.FullName,
                ["componentInstanceID"] = McpCompat.GetObjectId(component),
                ["gameObject"] = go.name
            });
        }

        private static JObject Remove(JObject args)
        {
            GameObject go = ResolveTarget(args, out string error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string typeName = GetComponentTypeName(args);
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: component_type", null, "invalid_params");
            }
            Type type = ToolHelpers.ResolveComponentType(typeName);
            if (type == null)
            {
                return ToolResult.Error("Component type not found: " + typeName, new JObject { ["component_type"] = typeName }, "not_found");
            }
            if (type == typeof(Transform) || type == typeof(RectTransform))
            {
                return ToolResult.Error("Cannot remove Transform or RectTransform components.", null, "invalid_params");
            }
            if (PrefabUtility.IsPartOfPrefabAsset(go))
            {
                return ToolResult.Error("Target is a prefab asset, not a scene instance: " + go.name, null, "invalid_state");
            }
            int? index = GetOptionalInt(args, "component_index", "componentIndex");
            Component[] components = go.GetComponents(type);
            Component target;
            if (index.HasValue)
            {
                if (index.Value < 0 || index.Value >= components.Length)
                {
                    return ToolResult.Error("component_index " + index.Value + " out of range. Found " + components.Length + " '" + typeName + "' component(s).", new JObject
                    {
                        ["component_index"] = index.Value,
                        ["found"] = components.Length
                    }, "invalid_params");
                }
                target = components[index.Value];
            }
            else
            {
                target = components.Length > 0 ? components[0] : null;
            }
            if (target == null)
            {
                return ToolResult.Error("Component '" + typeName + "' not found on '" + go.name + "'.", null, "not_found");
            }
            Undo.DestroyObjectImmediate(target);
            EditorUtility.SetDirty(go);
            if (go != null && go.scene.IsValid())
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(go.scene);
            }
            var data = new JObject
            {
                ["instanceID"] = McpCompat.GetObjectId(go),
                ["componentType"] = type.FullName,
                ["gameObject"] = go.name
            };
            if (index.HasValue)
            {
                data["componentIndex"] = index.Value;
            }
            return ToolResult.Success("Component '" + type.Name + "' removed from '" + go.name + "'", data);
        }

        private static JObject SetProperty(JObject args)
        {
            GameObject go = ResolveTarget(args, out string error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string typeName = GetComponentTypeName(args);
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: component_type", null, "invalid_params");
            }
            Component component = ResolveTargetComponent(go, typeName, args, out error);
            if (component == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string propertyName = ToolArgs.GetString(args, "property", ToolArgs.GetString(args, "property_name", ToolArgs.GetString(args, "propertyName", null)));
            JToken valueToken = args["value"];
            var errors = new List<string>();
            JObject properties = ParseProperties(args, errors);
            if (string.IsNullOrEmpty(propertyName) && properties == null)
            {
                return ToolResult.Error("Either 'property'+'value' or 'properties' object is required for set_property", null, "invalid_params");
            }
            Undo.RecordObject(component, "Set property on " + typeName);
            if (!string.IsNullOrEmpty(propertyName))
            {
                if (valueToken == null || valueToken.Type == JTokenType.Null)
                {
                    errors.Add(propertyName + ": missing value");
                }
                else
                {
                    string setError = GameObjectTools.SetMemberPath(component, propertyName, valueToken);
                    if (!string.IsNullOrEmpty(setError))
                    {
                        errors.Add(propertyName + ": " + setError);
                    }
                }
            }
            if (properties != null)
            {
                foreach (JProperty property in properties.Properties())
                {
                    string setError = GameObjectTools.SetMemberPath(component, property.Name, property.Value);
                    if (!string.IsNullOrEmpty(setError))
                    {
                        errors.Add(property.Name + ": " + setError);
                    }
                }
            }
            EditorUtility.SetDirty(component);
            RecordAndDirty(go, component);
            if (errors.Count > 0)
            {
                return ToolResult.Error("Some properties failed to set on '" + typeName + "'", new JObject
                {
                    ["instanceID"] = McpCompat.GetObjectId(go),
                    ["componentType"] = component.GetType().FullName,
                    ["errors"] = new JArray(errors)
                }, "property_failed");
            }
            return ToolResult.Success("Properties set on component '" + component.GetType().Name + "' on '" + go.name + "'", new JObject
            {
                ["instanceID"] = McpCompat.GetObjectId(go),
                ["componentType"] = component.GetType().FullName,
                ["componentInstanceID"] = McpCompat.GetObjectId(component),
                ["gameObject"] = go.name
            });
        }

        private static Component ResolveTargetComponent(GameObject go, string typeName, JObject args, out string error)
        {
            error = null;
            Type type = ToolHelpers.ResolveComponentType(typeName);
            if (type == null)
            {
                error = "Component type not found: " + typeName;
                return null;
            }
            int? index = GetOptionalInt(args, "component_index", "componentIndex");
            Component[] components = go.GetComponents(type);
            if (index.HasValue)
            {
                if (index.Value < 0 || index.Value >= components.Length)
                {
                    error = "component_index " + index.Value + " out of range. Found " + components.Length + " '" + typeName + "' component(s).";
                    return null;
                }
                return components[index.Value];
            }
            if (components.Length == 0)
            {
                error = "Component '" + typeName + "' not found on '" + go.name + "'.";
                return null;
            }
            return components[0];
        }

        private static GameObject ResolveTarget(JObject args, out string error)
        {
            error = null;
            JToken token = args != null ? args["target"] : null;
            if (token == null || token.Type == JTokenType.Null)
            {
                error = "Missing required argument: target";
                return null;
            }
            string searchMethod = ToolArgs.GetString(args, "search_method", ToolArgs.GetString(args, "searchMethod", null));
            if (token.Type == JTokenType.Integer)
            {
                GameObject byId = FindGameObjectById(token.Value<int>());
                if (byId == null)
                {
                    error = "GameObject not found for instance ID " + token;
                }
                return byId;
            }
            if (token.Type == JTokenType.Object)
            {
                JObject obj = (JObject)token;
                if (obj["instance_id"] != null || obj["instanceId"] != null)
                {
                    JToken idToken = obj["instance_id"] ?? obj["instanceId"];
                    int parsed;
                    if (int.TryParse(idToken.ToString(), out parsed))
                    {
                        GameObject byId = FindGameObjectById(parsed);
                        if (byId != null)
                        {
                            return byId;
                        }
                    }
                }
                string path = obj.Value<string>("path");
                if (!string.IsNullOrEmpty(path))
                {
                    GameObject byPath = ToolHelpers.FindGameObject(path);
                    if (byPath != null)
                    {
                        return byPath;
                    }
                }
                string name = obj.Value<string>("name");
                if (!string.IsNullOrEmpty(name))
                {
                    token = name;
                }
                else if (!string.IsNullOrEmpty(path))
                {
                    token = path;
                }
            }
            string target = token != null ? token.ToString() : null;
            if (string.IsNullOrWhiteSpace(target))
            {
                error = "Missing required argument: target";
                return null;
            }
            int instanceId;
            if (int.TryParse(target.Trim(), out instanceId))
            {
                GameObject byId = FindGameObjectById(instanceId);
                if (byId != null)
                {
                    return byId;
                }
                if (string.Equals(searchMethod, "by_id", StringComparison.OrdinalIgnoreCase))
                {
                    error = "GameObject not found for instance ID " + instanceId;
                    return null;
                }
            }
            GameObject go = ToolHelpers.FindGameObject(target);
            if (go == null)
            {
                error = "Target GameObject '" + target + "' not found";
            }
            return go;
        }

        private static GameObject FindGameObjectById(int instanceId)
        {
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

        private static string GetComponentTypeName(JObject args)
        {
            return ToolArgs.GetString(args, "component_type", ToolArgs.GetString(args, "componentType", ToolArgs.GetString(args, "component", null)));
        }

        private static int? GetOptionalInt(JObject args, params string[] keys)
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
                            return null;
                        }
                    }
                }
            }
            return null;
        }

        private static JObject ParseProperties(JObject args, List<string> errors)
        {
            JToken token = args != null ? (args["properties"] ?? args["componentProperties"]) : null;
            if (token == null || token.Type == JTokenType.Null)
            {
                return null;
            }
            if (token.Type == JTokenType.Object)
            {
                return (JObject)token;
            }
            if (token.Type == JTokenType.String)
            {
                try
                {
                    JObject parsed = JObject.Parse(token.Value<string>());
                    return parsed;
                }
                catch (Exception ex)
                {
                    if (errors != null)
                    {
                        errors.Add("Invalid properties JSON: " + ex.Message);
                    }
                    return new JObject();
                }
            }
            return null;
        }

        private static void RecordAndDirty(GameObject go, Component component)
        {
            if (component != null && PrefabUtility.IsPartOfPrefabInstance(component))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
            if (go != null && go.scene.IsValid())
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(go.scene);
            }
        }
    }
}
