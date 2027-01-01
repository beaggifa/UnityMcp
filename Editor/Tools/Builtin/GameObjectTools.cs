using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class GameObjectTools
    {
        private static readonly string[] TransformPropertyKeys = { "position", "localPosition", "eulerAngles", "localEulerAngles", "localScale" };

        [McpTool("manage_gameobject", Description = "Create, inspect, modify, duplicate and delete GameObjects and their components in the open scene.", Groups = new[] { "core" })]
        public static JObject manage_gameobject(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create":
                    return Create(args);
                case "get":
                    return Get(args);
                case "find":
                    return FindGameObjects(args);
                case "set_transform":
                    return SetTransform(args);
                case "set_active":
                    return SetActive(args);
                case "set_properties":
                    return SetProperties(args);
                case "modify":
                    return Modify(args);
                case "set_component_property":
                    return SetComponentProperty(args);
                case "set_component_properties":
                    return SetComponentProperties(args);
                case "get_component":
                    return GetComponentDetails(args);
                case "delete":
                    return Delete(args);
                case "add_component":
                    return AddComponent(args);
                case "remove_component":
                    return RemoveComponent(args);
                case "get_components":
                    return GetComponents(args);
                case "duplicate":
                    return Duplicate(args);
                case "set_parent":
                    return SetParent(args);
                default:
                    return ToolResult.Error("Unknown action for manage_gameobject: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_gameobject_Schema()
        {
            JObject vector = ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Vector3 as [x, y, z] or {x, y, z}");
            return ToolSchemaBuilder.Tool(
                "Manage GameObjects and components in the active scene.",
                new[] { "create", "get", "find", "set_transform", "set_active", "set_properties", "modify", "set_component_property", "set_component_properties", "get_component", "delete", "add_component", "remove_component", "get_components", "duplicate", "set_parent" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject transform path, name or asset path")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Name for create or rename")),
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Search text for find")),
                ToolSchemaBuilder.Prop("search_method", ToolSchemaBuilder.String("Find matching mode", "by_name", "by_id", "by_path")),
                ToolSchemaBuilder.Prop("id", ToolSchemaBuilder.Integer("GameObject id (instance id) for find with search_method=by_id")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Exact transform path for find with search_method=by_path")),
                ToolSchemaBuilder.Prop("property", ToolSchemaBuilder.String("Component member name or dotted path (e.g. sharedMaterial.color) for set_component_property")),
                ToolSchemaBuilder.Prop("value", ToolSchemaBuilder.Freeform("Value for set_component_property")),
                ToolSchemaBuilder.Prop("componentIndex", ToolSchemaBuilder.Integer("Optional index among components of the GameObject")),
                ToolSchemaBuilder.Prop("primitive", ToolSchemaBuilder.String("Primitive type for create", "cube", "sphere", "capsule", "cylinder", "plane", "quad")),
                ToolSchemaBuilder.Prop("parent", ToolSchemaBuilder.String("Parent transform path; empty string unparents")),
                ToolSchemaBuilder.Prop("position", vector),
                ToolSchemaBuilder.Prop("localPosition", vector),
                ToolSchemaBuilder.Prop("eulerAngles", vector),
                ToolSchemaBuilder.Prop("localEulerAngles", vector),
                ToolSchemaBuilder.Prop("localScale", vector),
                ToolSchemaBuilder.Prop("active", ToolSchemaBuilder.Boolean("Active state")),
                ToolSchemaBuilder.Prop("tag", ToolSchemaBuilder.String("GameObject tag")),
                ToolSchemaBuilder.Prop("layer", ToolSchemaBuilder.Integer("Layer index 0-31")),
                ToolSchemaBuilder.Prop("component", ToolSchemaBuilder.String("Component type name for add_component/remove_component")),
                ToolSchemaBuilder.Prop("components", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Component type name"), "Components to add on create")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Component member values for add_component")),
                ToolSchemaBuilder.Prop("worldPositionStays", ToolSchemaBuilder.Boolean("Keep world transform when parenting (default true)")),
                ToolSchemaBuilder.Prop("includeInactive", ToolSchemaBuilder.Boolean("Include inactive objects in find (default true)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Max results for find (default 50)")),
                ToolSchemaBuilder.Prop("new_name", ToolSchemaBuilder.String("Name for duplicate")),
                ToolSchemaBuilder.Prop("root", ToolSchemaBuilder.String("Optional subtree root path for find")));
        }

        private static JObject Create(JObject args)
        {
            string name = ToolArgs.GetString(args, "name", null);
            string primitive = ToolArgs.GetString(args, "primitive", null);
            PrimitiveType primitiveType = PrimitiveType.Cube;
            bool hasPrimitive = false;
            if (!string.IsNullOrEmpty(primitive))
            {
                switch (primitive.Trim().ToLowerInvariant())
                {
                    case "cube": primitiveType = PrimitiveType.Cube; hasPrimitive = true; break;
                    case "sphere": primitiveType = PrimitiveType.Sphere; hasPrimitive = true; break;
                    case "capsule": primitiveType = PrimitiveType.Capsule; hasPrimitive = true; break;
                    case "cylinder": primitiveType = PrimitiveType.Cylinder; hasPrimitive = true; break;
                    case "plane": primitiveType = PrimitiveType.Plane; hasPrimitive = true; break;
                    case "quad": primitiveType = PrimitiveType.Quad; hasPrimitive = true; break;
                    default:
                        return ToolResult.Error("Unknown primitive type: " + primitive + " (use cube, sphere, capsule, cylinder, plane or quad)", null, "invalid_params");
                }
            }

            Transform parentTransform = null;
            string parentPath = ToolArgs.GetString(args, "parent", null);
            if (!string.IsNullOrEmpty(parentPath))
            {
                GameObject parentObject = ToolHelpers.FindGameObject(parentPath);
                if (parentObject == null)
                {
                    return ToolResult.Error("Parent GameObject not found: " + parentPath, null, "not_found");
                }
                parentTransform = parentObject.transform;
            }

            string tag = ToolArgs.GetString(args, "tag", null);
            if (!string.IsNullOrEmpty(tag))
            {
                string[] tags = UnityEditorInternal.InternalEditorUtility.tags;
                if (Array.IndexOf(tags, tag) < 0)
                {
                    return ToolResult.Error("Unknown tag: " + tag, new JObject { ["availableTags"] = new JArray(tags) }, "invalid_params");
                }
            }
            int layer = ToolArgs.GetInt(args, "layer", 0);
            if (layer < 0 || layer > 31)
            {
                return ToolResult.Error("Layer must be between 0 and 31", null, "invalid_params");
            }

            string[] componentNames = ToolHelpers.GetStringArray(args, "components") ?? new string[0];
            var componentTypes = new List<Type>();
            for (int i = 0; i < componentNames.Length; i++)
            {
                Type type = ToolHelpers.ResolveComponentType(componentNames[i]);
                if (type == null)
                {
                    return ToolResult.Error("Unknown component type: " + componentNames[i], null, "invalid_params");
                }
                componentTypes.Add(type);
            }

            GameObject go = hasPrimitive ? GameObject.CreatePrimitive(primitiveType) : new GameObject();
            if (!string.IsNullOrEmpty(name))
            {
                go.name = name;
            }
            else if (hasPrimitive)
            {
                go.name = primitiveType.ToString();
            }
            else
            {
                go.name = "GameObject";
            }
            Undo.RegisterCreatedObjectUndo(go, "Create " + go.name);
            if (parentTransform != null)
            {
                go.transform.SetParent(parentTransform, true);
            }
            if (!string.IsNullOrEmpty(tag))
            {
                go.tag = tag;
            }
            if (layer != 0)
            {
                go.layer = layer;
            }
            try
            {
                ApplyTransform(go.transform, args);
                for (int i = 0; i < componentTypes.Count; i++)
                {
                    Undo.AddComponent(go, componentTypes[i]);
                }
                if (args["active"] != null)
                {
                    go.SetActive(ToolArgs.GetBool(args, "active", true));
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to configure GameObject: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Created GameObject '" + go.name + "'", ToolHelpers.GameObjectDetails(go));
        }

        private static JObject Get(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            return ToolResult.Success("GameObject details", ToolHelpers.GameObjectDetails(go));
        }

        private static JObject SetTransform(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            Transform transform = go.transform;
            Undo.RecordObject(transform, "Set Transform");
            ApplyTransform(transform, args);
            if (PrefabUtility.IsPartOfPrefabInstance(go))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(transform);
            }
            EditorUtility.SetDirty(transform);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Transform updated", ToolHelpers.GameObjectDetails(go));
        }

        private static void ApplyTransform(Transform transform, JObject args)
        {
            Vector3 value;
            if (args["position"] != null && ToolHelpers.TryVector3(args["position"], out value))
            {
                transform.position = value;
            }
            if (args["localPosition"] != null && ToolHelpers.TryVector3(args["localPosition"], out value))
            {
                transform.localPosition = value;
            }
            if (args["eulerAngles"] != null && ToolHelpers.TryVector3(args["eulerAngles"], out value))
            {
                transform.eulerAngles = value;
            }
            if (args["localEulerAngles"] != null && ToolHelpers.TryVector3(args["localEulerAngles"], out value))
            {
                transform.localEulerAngles = value;
            }
            if (args["localScale"] != null && ToolHelpers.TryVector3(args["localScale"], out value))
            {
                transform.localScale = value;
            }
        }

        private static JObject SetActive(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            bool active = ToolArgs.GetBool(args, "active", true);
            Undo.RecordObject(go, "Set Active");
            go.SetActive(active);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("GameObject active state set to " + active, ToolHelpers.GameObjectSummary(go));
        }

        private static JObject SetProperties(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            if (ToolHelpers.Has(args, "tag"))
            {
                string tag = ToolArgs.GetString(args, "tag");
                if (Array.IndexOf(UnityEditorInternal.InternalEditorUtility.tags, tag) < 0)
                {
                    return ToolResult.Error("Unknown tag: " + tag, null, "invalid_params");
                }
            }
            if (ToolHelpers.Has(args, "layer"))
            {
                int layer = ToolArgs.GetInt(args, "layer", go.layer);
                if (layer < 0 || layer > 31)
                {
                    return ToolResult.Error("Layer must be between 0 and 31", null, "invalid_params");
                }
            }
            Undo.RecordObject(go, "Set GameObject Properties");
            if (ToolHelpers.Has(args, "name"))
            {
                string newName = ToolArgs.GetString(args, "name");
                if (!string.IsNullOrEmpty(newName))
                {
                    go.name = newName;
                }
            }
            if (ToolHelpers.Has(args, "tag"))
            {
                go.tag = ToolArgs.GetString(args, "tag");
            }
            if (ToolHelpers.Has(args, "layer"))
            {
                go.layer = ToolArgs.GetInt(args, "layer", go.layer);
            }
            if (ToolHelpers.Has(args, "active"))
            {
                go.SetActive(ToolArgs.GetBool(args, "active", go.activeSelf));
            }
            if (PrefabUtility.IsPartOfPrefabInstance(go))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("GameObject properties updated", ToolHelpers.GameObjectDetails(go));
        }

        private static JObject Modify(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            bool hasTransform = false;
            for (int i = 0; i < TransformPropertyKeys.Length; i++)
            {
                if (args != null && args[TransformPropertyKeys[i]] != null)
                {
                    hasTransform = true;
                    break;
                }
            }
            if (hasTransform)
            {
                Undo.RecordObject(go.transform, "Modify Transform");
                ApplyTransform(go.transform, args);
                if (PrefabUtility.IsPartOfPrefabInstance(go))
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
                }
                EditorUtility.SetDirty(go.transform);
            }
            bool hasProperties = args != null && (args["name"] != null || args["tag"] != null || args["layer"] != null || args["active"] != null);
            if (hasProperties)
            {
                if (ToolHelpers.Has(args, "tag"))
                {
                    string tag = ToolArgs.GetString(args, "tag");
                    if (Array.IndexOf(UnityEditorInternal.InternalEditorUtility.tags, tag) < 0)
                    {
                        return ToolResult.Error("Unknown tag: " + tag, null, "invalid_params");
                    }
                }
                if (ToolHelpers.Has(args, "layer"))
                {
                    int layer = ToolArgs.GetInt(args, "layer", go.layer);
                    if (layer < 0 || layer > 31)
                    {
                        return ToolResult.Error("Layer must be between 0 and 31", null, "invalid_params");
                    }
                }
                Undo.RecordObject(go, "Modify GameObject");
                if (ToolHelpers.Has(args, "name"))
                {
                    string newName = ToolArgs.GetString(args, "name");
                    if (!string.IsNullOrEmpty(newName))
                    {
                        go.name = newName;
                    }
                }
                if (ToolHelpers.Has(args, "tag"))
                {
                    go.tag = ToolArgs.GetString(args, "tag");
                }
                if (ToolHelpers.Has(args, "layer"))
                {
                    go.layer = ToolArgs.GetInt(args, "layer", go.layer);
                }
                if (ToolHelpers.Has(args, "active"))
                {
                    go.SetActive(ToolArgs.GetBool(args, "active", go.activeSelf));
                }
                if (PrefabUtility.IsPartOfPrefabInstance(go))
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(go);
                }
                EditorUtility.SetDirty(go);
            }
            bool hasComponentEdit = args != null && !string.IsNullOrEmpty(ToolArgs.GetString(args, "component", null)) && (args["properties"] != null || args["property"] != null);
            if (hasComponentEdit)
            {
                JObject componentResult = args["properties"] != null ? SetComponentProperties(args) : SetComponentProperty(args);
                if (componentResult.Value<bool?>("success") != true)
                {
                    return componentResult;
                }
                JObject combined = ToolHelpers.GameObjectDetails(go);
                combined["componentResult"] = componentResult["data"];
                return ToolResult.Success("GameObject modified", combined);
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("GameObject modified", ToolHelpers.GameObjectDetails(go));
        }

        private static JObject ResolveTargetComponent(JObject args, out GameObject go, out Component component)
        {
            go = null;
            component = null;
            string error;
            go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string componentName = ToolArgs.GetString(args, "component", ToolArgs.GetString(args, "componentType", null));
            if (string.IsNullOrEmpty(componentName))
            {
                return ToolResult.Error("Missing required argument: component", null, "invalid_params");
            }
            int index = ToolArgs.GetInt(args, "componentIndex", -1);
            if (index >= 0)
            {
                Component[] all = go.GetComponents<Component>();
                if (index >= all.Length)
                {
                    return ToolResult.Error("componentIndex " + index + " out of range (" + all.Length + " component(s))", null, "invalid_params");
                }
                component = all[index];
            }
            else
            {
                Type type = ToolHelpers.ResolveComponentType(componentName);
                if (type != null)
                {
                    component = go.GetComponent(type);
                }
                if (component == null)
                {
                    component = ToolHelpers.FindComponent(go, componentName);
                }
            }
            if (component == null)
            {
                return ToolResult.Error("Component not found on '" + go.name + "': " + componentName, new JObject { ["gameObject"] = ToolHelpers.GetTransformPath(go.transform) }, "not_found");
            }
            return null;
        }

        private static JObject SetComponentProperty(JObject args)
        {
            GameObject go;
            Component component;
            JObject error = ResolveTargetComponent(args, out go, out component);
            if (error != null)
            {
                return error;
            }
            string property = ToolArgs.GetString(args, "property", ToolArgs.GetString(args, "propertyPath", null));
            if (string.IsNullOrEmpty(property))
            {
                return ToolResult.Error("Missing required argument: property", null, "invalid_params");
            }
            if (args == null || args["value"] == null)
            {
                return ToolResult.Error("Missing required argument: value", null, "invalid_params");
            }
            Undo.RecordObject(component, "Set Component Property");
            string setError = SetMemberPath(component, property, args["value"]);
            if (setError != null)
            {
                return ToolResult.Error(setError, new JObject { ["property"] = property, ["component"] = component.GetType().Name }, "invalid_property");
            }
            if (PrefabUtility.IsPartOfPrefabInstance(go))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
            EditorUtility.SetDirty(component);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Component property updated", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["component"] = component.GetType().Name,
                ["property"] = property
            });
        }

        private static JObject SetComponentProperties(JObject args)
        {
            GameObject go;
            Component component;
            JObject error = ResolveTargetComponent(args, out go, out component);
            if (error != null)
            {
                return error;
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties == null || properties.Count == 0)
            {
                return ToolResult.Error("Missing required argument: properties (non-empty object)", null, "invalid_params");
            }
            Undo.RecordObject(component, "Set Component Properties");
            var applied = new JArray();
            foreach (JProperty property in properties.Properties())
            {
                string setError = SetMemberPath(component, property.Name, property.Value);
                if (setError != null)
                {
                    return ToolResult.Error(setError, new JObject
                    {
                        ["property"] = property.Name,
                        ["component"] = component.GetType().Name,
                        ["applied"] = applied
                    }, "invalid_property");
                }
                applied.Add(property.Name);
            }
            if (PrefabUtility.IsPartOfPrefabInstance(go))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
            EditorUtility.SetDirty(component);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Component properties updated", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["component"] = component.GetType().Name,
                ["applied"] = applied
            });
        }

        private static JObject GetComponentDetails(JObject args)
        {
            GameObject go;
            Component component;
            JObject error = ResolveTargetComponent(args, out go, out component);
            if (error != null)
            {
                return error;
            }
            var data = new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["component"] = component.GetType().Name,
                ["fullType"] = component.GetType().FullName
            };
            Behaviour behaviour = component as Behaviour;
            if (behaviour != null)
            {
                data["enabled"] = behaviour.enabled;
            }
            var values = new JObject();
            PropertyInfo[] properties = component.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            int count = 0;
            for (int i = 0; i < properties.Length && count < 100; i++)
            {
                PropertyInfo property = properties[i];
                if (!property.CanRead || property.GetIndexParameters().Length > 0)
                {
                    continue;
                }
                try
                {
                    object value = property.GetValue(component, null);
                    JToken token;
                    if (TrySerializeValue(value, out token))
                    {
                        values[property.Name] = token;
                        count++;
                    }
                }
                catch
                {
                }
            }
            data["properties"] = values;
            data["propertyCount"] = values.Count;
            return ToolResult.Success("Component details", data);
        }

        private static bool TrySerializeValue(object value, out JToken token)
        {
            token = null;
            if (value == null)
            {
                token = JValue.CreateNull();
                return true;
            }
            Type type = value.GetType();
            if (value is string || value is bool || type.IsEnum)
            {
                token = new JValue(value.ToString());
                return true;
            }
            if (value is int || value is long || value is float || value is double || value is decimal || value is uint || value is short || value is byte || value is sbyte || value is ushort || value is ulong)
            {
                token = JToken.FromObject(value);
                return true;
            }
            if (value is Vector2)
            {
                Vector2 v2 = (Vector2)value;
                token = new JArray(v2.x, v2.y);
                return true;
            }
            if (value is Vector3)
            {
                token = ToolHelpers.ToVector3Token((Vector3)value);
                return true;
            }
            if (value is Vector4)
            {
                Vector4 v4 = (Vector4)value;
                token = new JArray(v4.x, v4.y, v4.z, v4.w);
                return true;
            }
            if (value is Color)
            {
                token = ToolHelpers.ToColorToken((Color)value);
                return true;
            }
            UnityEngine.Object unityObject = value as UnityEngine.Object;
            if (unityObject != null)
            {
                string assetPath = AssetDatabase.GetAssetPath(unityObject);
                if (!string.IsNullOrEmpty(assetPath))
                {
                    token = new JValue(assetPath);
                }
                else
                {
                    GameObject objGo = unityObject as GameObject;
                    Component objComp = unityObject as Component;
                    var obj = new JObject
                    {
                        ["type"] = unityObject.GetType().Name,
                        ["name"] = unityObject.name
                    };
                    if (objGo != null)
                    {
                        obj["path"] = ToolHelpers.GetTransformPath(objGo.transform);
                    }
                    else if (objComp != null)
                    {
                        obj["path"] = ToolHelpers.GetTransformPath(objComp.gameObject.transform);
                    }
                    token = obj;
                }
                return true;
            }
            return false;
        }

        private static JObject Delete(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string removedName = go.name;
            string removedPath = ToolHelpers.GetTransformPath(go.transform);
            Undo.DestroyObjectImmediate(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Deleted GameObject '" + removedName + "'", new JObject
            {
                ["deleted"] = removedName,
                ["path"] = removedPath
            });
        }

        private static JObject AddComponent(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string componentName = ToolArgs.GetString(args, "component");
            if (string.IsNullOrEmpty(componentName))
            {
                return ToolResult.Error("Missing required argument: component", null, "invalid_params");
            }
            Type type = ToolHelpers.ResolveComponentType(componentName);
            if (type == null)
            {
                return ToolResult.Error("Unknown component type: " + componentName, null, "invalid_params");
            }
            Component existing = null;
            if (go.GetComponents(type).Length > 0)
            {
                existing = go.GetComponent(type);
            }
            Component added;
            try
            {
                added = existing ?? Undo.AddComponent(go, type);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Could not add component " + componentName + ": " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            JObject properties = args["properties"] as JObject;
            if (properties != null)
            {
                Undo.RecordObject(added, "Set Component Properties");
                foreach (JProperty property in properties.Properties())
                {
                    string setError = SetMember(added, property.Name, property.Value);
                    if (setError != null)
                    {
                        return ToolResult.Error(setError, new JObject { ["property"] = property.Name, ["component"] = added.GetType().Name }, "invalid_property");
                    }
                }
                if (PrefabUtility.IsPartOfPrefabInstance(go))
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(added);
                }
                EditorUtility.SetDirty(added);
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success(existing != null ? "Component already present: " + added.GetType().Name : "Added component " + added.GetType().Name, new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["component"] = added.GetType().Name,
                ["fullType"] = added.GetType().FullName,
                ["alreadyPresent"] = existing != null
            });
        }

        private static JObject RemoveComponent(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string componentName = ToolArgs.GetString(args, "component");
            if (string.IsNullOrEmpty(componentName))
            {
                return ToolResult.Error("Missing required argument: component", null, "invalid_params");
            }
            Component component = ToolHelpers.FindComponent(go, componentName);
            if (component == null)
            {
                return ToolResult.Error("Component not found on '" + go.name + "': " + componentName, null, "not_found");
            }
            if (component is Transform)
            {
                return ToolResult.Error("Transform cannot be removed", null, "invalid_operation");
            }
            string typeName = component.GetType().Name;
            Undo.DestroyObjectImmediate(component);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Removed component " + typeName, new JObject { ["component"] = typeName });
        }

        private static JObject GetComponents(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            var list = new JArray();
            Component[] components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] == null)
                {
                    continue;
                }
                var item = new JObject
                {
                    ["type"] = components[i].GetType().Name,
                    ["fullType"] = components[i].GetType().FullName
                };
                Behaviour behaviour = components[i] as Behaviour;
                if (behaviour != null)
                {
                    item["enabled"] = behaviour.enabled;
                }
                list.Add(item);
            }
            return ToolResult.Success("Components on '" + go.name + "'", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["count"] = list.Count,
                ["components"] = list
            });
        }

        private static JObject Duplicate(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            GameObject clone = UnityEngine.Object.Instantiate(go, go.transform.position, go.transform.rotation, go.transform.parent);
            string newName = ToolArgs.GetString(args, "new_name");
            clone.name = string.IsNullOrEmpty(newName) ? go.name + " (Copy)" : newName;
            Undo.RegisterCreatedObjectUndo(clone, "Duplicate " + go.name);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Duplicated GameObject", ToolHelpers.GameObjectDetails(clone));
        }

        private static JObject SetParent(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string parentPath = ToolArgs.GetString(args, "parent", string.Empty);
            Transform newParent = null;
            if (!string.IsNullOrEmpty(parentPath))
            {
                GameObject parentObject = ToolHelpers.FindGameObject(parentPath);
                if (parentObject == null)
                {
                    return ToolResult.Error("Parent GameObject not found: " + parentPath, null, "not_found");
                }
                newParent = parentObject.transform;
            }
            bool worldPositionStays = ToolArgs.GetBool(args, "worldPositionStays", true);
            Undo.SetTransformParent(go.transform, newParent, worldPositionStays, "Set Parent");
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Parent updated", ToolHelpers.GameObjectSummary(go));
        }

        public static string SetMember(object target, string name, JToken value)
        {
            if (target == null)
            {
                return "Target is null";
            }
            MemberInfo member = FindMember(target.GetType(), name);
            if (member == null)
            {
                return "Property or field not found on " + target.GetType().Name + ": " + name;
            }
            Type memberType = GetMemberType(member);
            object converted;
            string conversionError;
            if (!TryConvertToken(value, memberType, out converted, out conversionError))
            {
                return conversionError;
            }
            try
            {
                SetMemberValue(target, member, converted);
            }
            catch (Exception ex)
            {
                return "Failed to set " + name + ": " + ex.Message;
            }
            return null;
        }

        public static string SetMemberPath(object target, string path, JToken value)
        {
            if (target == null)
            {
                return "Target is null";
            }
            if (string.IsNullOrEmpty(path))
            {
                return "Property path is empty";
            }
            string[] segments = path.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return "Property path is empty";
            }
            object current = target;
            var containers = new List<KeyValuePair<object, MemberInfo>>();
            for (int i = 0; i < segments.Length - 1; i++)
            {
                MemberInfo member = FindMember(current.GetType(), segments[i]);
                if (member == null)
                {
                    return "Property or field not found on " + current.GetType().Name + ": " + segments[i];
                }
                object next;
                try
                {
                    next = GetMemberValue(current, member);
                }
                catch (Exception ex)
                {
                    return "Failed to read " + segments[i] + ": " + ex.Message;
                }
                if (next == null)
                {
                    return "Cannot traverse null member: " + segments[i];
                }
                containers.Add(new KeyValuePair<object, MemberInfo>(current, member));
                current = next;
            }
            string leafError = SetMember(current, segments[segments.Length - 1], value);
            if (leafError != null)
            {
                return leafError;
            }
            for (int i = containers.Count - 1; i >= 0; i--)
            {
                MemberInfo member = containers[i].Value;
                if (!GetMemberType(member).IsValueType)
                {
                    continue;
                }
                try
                {
                    SetMemberValue(containers[i].Key, member, current);
                }
                catch (Exception ex)
                {
                    return "Failed to write back " + member.Name + ": " + ex.Message;
                }
                current = containers[i].Key;
            }
            return null;
        }

        private static MemberInfo FindMember(Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property != null && property.CanWrite)
            {
                return property;
            }
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field != null)
            {
                return field;
            }
            if (property != null)
            {
                return property;
            }
            return null;
        }

        private static Type GetMemberType(MemberInfo member)
        {
            PropertyInfo property = member as PropertyInfo;
            if (property != null)
            {
                return property.PropertyType;
            }
            return ((FieldInfo)member).FieldType;
        }

        private static object GetMemberValue(object target, MemberInfo member)
        {
            PropertyInfo property = member as PropertyInfo;
            if (property != null)
            {
                return property.GetValue(target, null);
            }
            return ((FieldInfo)member).GetValue(target);
        }

        private static void SetMemberValue(object target, MemberInfo member, object value)
        {
            PropertyInfo property = member as PropertyInfo;
            if (property != null)
            {
                property.SetValue(target, value, null);
            }
            else
            {
                ((FieldInfo)member).SetValue(target, value);
            }
        }

        public static bool TryConvertToken(JToken value, Type targetType, out object converted, out string error)
        {
            converted = null;
            error = null;
            Type underlying = Nullable.GetUnderlyingType(targetType);
            if (underlying != null)
            {
                targetType = underlying;
            }
            if (value == null || value.Type == JTokenType.Null)
            {
                if (!targetType.IsValueType || underlying != null)
                {
                    converted = null;
                    return true;
                }
                error = "Null value for " + targetType.Name;
                return false;
            }
            try
            {
                if (targetType == typeof(string))
                {
                    converted = value.Type == JTokenType.String ? value.Value<string>() : value.ToString();
                    return true;
                }
                if (targetType == typeof(bool))
                {
                    converted = value.Type == JTokenType.Boolean ? value.Value<bool>() : bool.Parse(value.ToString());
                    return true;
                }
                if (targetType.IsEnum)
                {
                    if (value.Type == JTokenType.Integer)
                    {
                        converted = Enum.ToObject(targetType, value.Value<int>());
                        return true;
                    }
                    converted = Enum.Parse(targetType, value.Value<string>(), true);
                    return true;
                }
                if (targetType == typeof(int))
                {
                    converted = value.Value<int>();
                    return true;
                }
                if (targetType == typeof(float))
                {
                    converted = value.Value<float>();
                    return true;
                }
                if (targetType == typeof(double))
                {
                    converted = value.Value<double>();
                    return true;
                }
                if (targetType == typeof(long))
                {
                    converted = value.Value<long>();
                    return true;
                }
                if (targetType == typeof(Vector3))
                {
                    Vector3 v;
                    if (!ToolHelpers.TryVector3(value, out v))
                    {
                        error = "Expected Vector3 as [x,y,z]";
                        return false;
                    }
                    converted = v;
                    return true;
                }
                if (targetType == typeof(Color))
                {
                    Color c;
                    if (!ToolHelpers.TryColor(value, out c))
                    {
                        error = "Expected Color as [r,g,b,a] or hex string";
                        return false;
                    }
                    converted = c;
                    return true;
                }
                if (typeof(UnityEngine.Object).IsAssignableFrom(targetType))
                {
                    if (value.Type == JTokenType.Integer)
                    {
                        int instanceId = value.Value<int>();
                        UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(targetType);
                        for (int i = 0; i < all.Length; i++)
                        {
                            if (McpCompat.GetObjectId(all[i]) == instanceId || McpCompat.GetLegacyInstanceId(all[i]) == instanceId)
                            {
                                converted = all[i];
                                return true;
                            }
                        }
                        error = "Object not found for instanceId " + instanceId;
                        return false;
                    }
                    string assetPath = value.Type == JTokenType.String ? value.Value<string>() : null;
                    if (!string.IsNullOrEmpty(assetPath))
                    {
                        UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath(assetPath, targetType);
                        if (asset != null)
                        {
                            converted = asset;
                            return true;
                        }
                        error = "Asset not found or wrong type: " + assetPath;
                        return false;
                    }
                    error = "Expected asset path or instanceId for " + targetType.Name;
                    return false;
                }
                converted = Convert.ChangeType(value.ToString(), targetType, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex)
            {
                error = "Cannot convert value for " + targetType.Name + ": " + ex.Message;
                return false;
            }
        }

        [McpTool("find_gameobjects", Description = "Find GameObjects in open scenes by name, tag, layer, component or subtree root.", Groups = new[] { "core" })]
        public static JObject find_gameobjects(JObject args, McpToolContext ctx)
        {
            return FindGameObjects(args);
        }

        public static JObject find_gameobjects_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Find GameObjects in the open scene",
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Case-insensitive substring to match against GameObject name or path")),
                ToolSchemaBuilder.Prop("search_method", ToolSchemaBuilder.String("Matching mode", "by_name", "by_id", "by_path")),
                ToolSchemaBuilder.Prop("id", ToolSchemaBuilder.Integer("GameObject instance id for search_method=by_id")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Exact transform path for search_method=by_path")),
                ToolSchemaBuilder.Prop("tag", ToolSchemaBuilder.String("Exact tag to match")),
                ToolSchemaBuilder.Prop("layer", ToolSchemaBuilder.Integer("Exact layer index to match")),
                ToolSchemaBuilder.Prop("component", ToolSchemaBuilder.String("Component type name that must exist on the object")),
                ToolSchemaBuilder.Prop("root", ToolSchemaBuilder.String("Optional subtree root path")),
                ToolSchemaBuilder.Prop("includeInactive", ToolSchemaBuilder.Boolean("Include inactive objects (default true)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results (default 50, max 500)")));
        }

        private static JObject FindGameObjects(JObject args)
        {
            string searchMethod = (ToolArgs.GetString(args, "search_method", "by_name") ?? "by_name").Trim().ToLowerInvariant();
            if (searchMethod == "" || searchMethod == "name")
            {
                searchMethod = "by_name";
            }
            if (searchMethod == "id" || searchMethod == "instance_id" || searchMethod == "instanceid")
            {
                searchMethod = "by_id";
            }
            if (searchMethod == "path")
            {
                searchMethod = "by_path";
            }
            string name = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "query", null));
            int targetId = ToolArgs.GetInt(args, "id", ToolArgs.GetInt(args, "instanceId", ToolArgs.GetInt(args, "instance_id", -1)));
            string exactPath = ToolArgs.GetString(args, "path", null);
            if (searchMethod != "by_name" && searchMethod != "by_id" && searchMethod != "by_path")
            {
                return ToolResult.Error("Invalid search_method: " + searchMethod + " (use by_name, by_id or by_path)", null, "invalid_params");
            }
            if (searchMethod == "by_id" && targetId < 0)
            {
                return ToolResult.Error("search_method=by_id requires id", null, "invalid_params");
            }
            if (searchMethod == "by_path" && string.IsNullOrWhiteSpace(exactPath))
            {
                return ToolResult.Error("search_method=by_path requires path", null, "invalid_params");
            }
            if (searchMethod == "by_path")
            {
                exactPath = exactPath.Trim().Trim('/');
            }
            string tag = ToolArgs.GetString(args, "tag", null);
            bool hasLayer = ToolHelpers.Has(args, "layer");
            int layer = ToolArgs.GetInt(args, "layer", 0);
            string component = ToolArgs.GetString(args, "component", null);
            string root = ToolArgs.GetString(args, "root", null);
            bool includeInactive = ToolArgs.GetBool(args, "includeInactive", true);
            int limit = ToolArgs.GetInt(args, "limit", 50);
            if (limit < 1)
            {
                limit = 50;
            }
            if (limit > 500)
            {
                limit = 500;
            }
            Type componentType = null;
            if (!string.IsNullOrEmpty(component))
            {
                componentType = ToolHelpers.ResolveComponentType(component);
                if (componentType == null)
                {
                    return ToolResult.Error("Unknown component type: " + component, null, "invalid_params");
                }
            }
            string rootPath = null;
            if (!string.IsNullOrEmpty(root))
            {
                GameObject rootObject = ToolHelpers.FindGameObject(root);
                if (rootObject == null)
                {
                    return ToolResult.Error("Root GameObject not found: " + root, null, "not_found");
                }
                rootPath = ToolHelpers.GetTransformPath(rootObject.transform);
            }
            List<GameObject> all = ToolHelpers.FindSceneGameObjects(includeInactive);
            var matches = new JArray();
            int total = 0;
            for (int i = 0; i < all.Count; i++)
            {
                GameObject go = all[i];
                string path = ToolHelpers.GetTransformPath(go.transform);
                if (rootPath != null && !(path == rootPath || path.StartsWith(rootPath + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (searchMethod == "by_id")
                {
                    if (McpCompat.GetObjectId(go) != targetId && McpCompat.GetLegacyInstanceId(go) != targetId)
                    {
                        continue;
                    }
                }
                else if (searchMethod == "by_path")
                {
                    if (!string.Equals(path, exactPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                else if (!string.IsNullOrEmpty(name) &&
                    go.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0 &&
                    path.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(tag) && !string.Equals(go.tag, tag, StringComparison.Ordinal))
                {
                    continue;
                }
                if (hasLayer && go.layer != layer)
                {
                    continue;
                }
                if (componentType != null && go.GetComponent(componentType) == null)
                {
                    continue;
                }
                total++;
                if (matches.Count < limit)
                {
                    matches.Add(ToolHelpers.GameObjectSummary(go));
                }
            }
            return ToolResult.Success("Found " + total + " GameObject(s)", new JObject
            {
                ["searchMethod"] = searchMethod,
                ["count"] = matches.Count,
                ["total"] = total,
                ["truncated"] = total > matches.Count,
                ["objects"] = matches
            });
        }
    }
}
