using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class ProBuilderTools
    {
        private static bool _resolved;
        private static Type _shapeFactoryType;
        private static Type _shapeTypeEnum;
        private static Type _proBuilderMeshType;

        private static void ResolveTypes()
        {
            if (_resolved)
            {
                return;
            }
            _resolved = true;
            _shapeFactoryType = ToolHelpers.FindTypeByFullName("UnityEngine.ProBuilder.ShapeFactory");
            _shapeTypeEnum = ToolHelpers.FindTypeByFullName("UnityEngine.ProBuilder.ShapeType");
            _proBuilderMeshType = ToolHelpers.FindTypeByFullName("UnityEngine.ProBuilder.ProBuilderMesh");
            if (_shapeFactoryType == null || _shapeTypeEnum == null || _proBuilderMeshType == null)
            {
                Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    Assembly asm = assemblies[i];
                    if (asm.GetName().Name.IndexOf("ProBuilder", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException ex)
                    {
                        types = ex.Types.Where(t => t != null).ToArray();
                    }
                    catch
                    {
                        continue;
                    }
                    for (int j = 0; j < types.Length; j++)
                    {
                        Type type = types[j];
                        if (_shapeFactoryType == null && type.FullName == "UnityEngine.ProBuilder.ShapeFactory")
                        {
                            _shapeFactoryType = type;
                        }
                        else if (_shapeTypeEnum == null && type.FullName == "UnityEngine.ProBuilder.ShapeType")
                        {
                            _shapeTypeEnum = type;
                        }
                        else if (_proBuilderMeshType == null && type.FullName == "UnityEngine.ProBuilder.ProBuilderMesh")
                        {
                            _proBuilderMeshType = type;
                        }
                    }
                }
            }
        }

        private static bool EnsureAvailable()
        {
            ResolveTypes();
            return _shapeFactoryType != null && _shapeTypeEnum != null && _proBuilderMeshType != null;
        }

        private static JObject UnavailableError()
        {
            return ToolResult.Error("ProBuilder is not available (missing package com.unity.probuilder)", null, "probuilder_unavailable");
        }

        [McpTool("manage_probuilder", Description = "Inspect and create ProBuilder meshes when com.unity.probuilder is installed.", Groups = new[] { "probuilder" }, RequiresPackage = "com.unity.probuilder")]
        public static JObject manage_probuilder(JObject args, McpToolContext ctx)
        {
            if (!EnsureAvailable())
            {
                return UnavailableError();
            }
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "list_shapes":
                    return ListShapes();
                case "create_shape":
                    return CreateShape(args);
                case "get_info":
                    return GetInfo(args);
                case "get_mesh_info":
                    return GetMeshInfoAction(args);
                case "refresh_mesh":
                    return RefreshMesh(args);
                default:
                    return ToolResult.Error("Unknown action for manage_probuilder: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_probuilder_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create and inspect ProBuilder meshes.",
                new[] { "list_shapes", "create_shape", "get_info", "get_mesh_info", "refresh_mesh" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path")),
                ToolSchemaBuilder.Prop("shape", ToolSchemaBuilder.String("ShapeType name (see list_shapes)")),
                ToolSchemaBuilder.Prop("position", ToolSchemaBuilder.AnyObject("World position [x,y,z]")),
                ToolSchemaBuilder.Prop("eulerAngles", ToolSchemaBuilder.AnyObject("Rotation as euler angles [x,y,z]")),
                ToolSchemaBuilder.Prop("size", ToolSchemaBuilder.AnyObject("Shape size [x,y,z] (default [1,1,1])")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Optional GameObject name")),
                ToolSchemaBuilder.Prop("includePositions", ToolSchemaBuilder.Boolean("Include vertex positions in mesh info")));
        }

        private static JObject ListShapes()
        {
            var names = new JArray();
            foreach (string name in Enum.GetNames(_shapeTypeEnum))
            {
                names.Add(name);
            }
            return ToolResult.Success("Available ProBuilder shapes", new JObject
            {
                ["count"] = names.Count,
                ["shapes"] = names
            });
        }

        private static JObject CreateShape(JObject args)
        {
            string shapeName = ToolArgs.GetString(args, "shape", null);
            if (string.IsNullOrEmpty(shapeName))
            {
                return ToolResult.Error("Missing required argument: shape", null, "invalid_params");
            }
            object shapeValue;
            try
            {
                shapeValue = Enum.Parse(_shapeTypeEnum, shapeName, true);
            }
            catch
            {
                return ToolResult.Error("Unknown shape: " + shapeName, new JObject
                {
                    ["shape"] = shapeName,
                    ["available"] = new JArray(Enum.GetNames(_shapeTypeEnum).Cast<object>().ToArray())
                }, "invalid_params");
            }
            Vector3 position = Vector3.zero;
            ToolHelpers.TryVector3(args != null ? args["position"] : null, out position);
            Vector3 euler = Vector3.zero;
            ToolHelpers.TryVector3(args != null ? args["eulerAngles"] : null, out euler);
            Vector3 size = Vector3.one;
            if (args != null && args["size"] != null && !ToolHelpers.TryVector3(args["size"], out size))
            {
                return ToolResult.Error("Invalid size value", null, "invalid_params");
            }
            bool recursive = ToolArgs.GetBool(args, "recursive", false);
            MethodInfo instantiate = _shapeFactoryType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "Instantiate")
                .OrderByDescending(m => m.GetParameters().Length)
                .FirstOrDefault();
            if (instantiate == null)
            {
                return ToolResult.Error("ShapeFactory.Instantiate was not found", null, "probuilder_unavailable");
            }
            try
            {
                ParameterInfo[] parameters = instantiate.GetParameters();
                var callArgs = new object[parameters.Length];
                callArgs[0] = shapeValue;
                callArgs[1] = position;
                callArgs[2] = Quaternion.Euler(euler);
                callArgs[3] = size;
                for (int i = 4; i < parameters.Length; i++)
                {
                    if (parameters[i].ParameterType == typeof(bool))
                    {
                        callArgs[i] = recursive;
                    }
                    else if (parameters[i].HasDefaultValue)
                    {
                        callArgs[i] = parameters[i].DefaultValue;
                    }
                    else
                    {
                        callArgs[i] = parameters[i].ParameterType.IsValueType ? Activator.CreateInstance(parameters[i].ParameterType) : null;
                    }
                }
                GameObject go = instantiate.Invoke(null, callArgs) as GameObject;
                if (go == null)
                {
                    return ToolResult.Error("ShapeFactory.Instantiate returned null", new JObject { ["shape"] = shapeName }, "shape_create_failed");
                }
                string name = ToolArgs.GetString(args, "name", null);
                if (!string.IsNullOrEmpty(name))
                {
                    go.name = name;
                }
                Undo.RegisterCreatedObjectUndo(go, "Create ProBuilder Shape");
                ToolHelpers.MarkSceneDirty();
                JObject data = ToolHelpers.GameObjectSummary(go);
                data["shape"] = shapeValue.ToString();
                data["proBuilder"] = CollectMeshInfos(go, false);
                return ToolResult.Success("ProBuilder shape created", data);
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                return ToolResult.Error("Failed to create ProBuilder shape: " + inner.Message, ToolHelpers.SerializeException(inner), "exception");
            }
        }

        private static JObject GetInfo(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            JArray meshes = CollectMeshInfos(go, ToolArgs.GetBool(args, "includePositions", false));
            if (meshes.Count == 0)
            {
                return ToolResult.Error("No ProBuilderMesh found on: " + go.name, new JObject { ["gameObject"] = ToolHelpers.GameObjectSummary(go) }, "not_found");
            }
            return ToolResult.Success("ProBuilder info", new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["meshCount"] = meshes.Count,
                ["meshes"] = meshes
            });
        }

        private static JObject GetMeshInfoAction(JObject args)
        {
            return GetInfo(args);
        }

        private static JObject RefreshMesh(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            Component[] components = go.GetComponents<Component>();
            int refreshed = 0;
            for (int i = 0; i < components.Length; i++)
            {
                Component comp = components[i];
                if (comp == null || !_proBuilderMeshType.IsInstanceOfType(comp))
                {
                    continue;
                }
                try
                {
                    MethodInfo method = _proBuilderMeshType.GetMethod("Refresh", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)
                        ?? _proBuilderMeshType.GetMethod("ToMesh", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (method != null)
                    {
                        method.Invoke(comp, null);
                    }
                    EditorUtility.SetDirty(comp);
                    refreshed++;
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    return ToolResult.Error("Failed to refresh ProBuilder mesh: " + inner.Message, ToolHelpers.SerializeException(inner), "exception");
                }
            }
            if (refreshed == 0)
            {
                return ToolResult.Error("No ProBuilderMesh found on: " + go.name, null, "not_found");
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("ProBuilder mesh refreshed", new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["refreshedCount"] = refreshed,
                ["meshes"] = CollectMeshInfos(go, false)
            });
        }

        private static JArray CollectMeshInfos(GameObject go, bool includePositions)
        {
            var list = new JArray();
            Component[] components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                Component comp = components[i];
                if (comp == null || !_proBuilderMeshType.IsInstanceOfType(comp))
                {
                    continue;
                }
                list.Add(DescribeMesh(comp, includePositions));
            }
            return list;
        }

        private static JObject DescribeMesh(Component comp, bool includePositions)
        {
            var info = new JObject
            {
                ["type"] = comp.GetType().Name,
                ["enabled"] = comp is Behaviour ? ((Behaviour)comp).enabled : true
            };
            Mesh mesh = ReadMember(comp, "mesh") as Mesh;
            info["vertexCount"] = ReadInt(comp, "vertexCount", mesh != null ? mesh.vertexCount : -1);
            info["faceCount"] = ReadInt(comp, "faceCount", -1);
            info["edgeCount"] = ReadInt(comp, "edgeCount", -1);
            info["triangleCount"] = ReadInt(comp, "triangleCount", mesh != null ? mesh.triangles.Length / 3 : -1);
            info["sharedVertexCount"] = CountCollection(comp, "sharedVertices");
            info["sharedTextureCount"] = CountCollection(comp, "sharedTextures");
            if (mesh != null)
            {
                info["meshBounds"] = new JObject
                {
                    ["center"] = ToolHelpers.ToVector3Token(mesh.bounds.center),
                    ["size"] = ToolHelpers.ToVector3Token(mesh.bounds.size)
                };
            }
            if (includePositions)
            {
                var positions = new JArray();
                object raw = ReadMember(comp, "positions");
                System.Collections.IEnumerable enumerable = raw as System.Collections.IEnumerable;
                if (enumerable != null)
                {
                    int count = 0;
                    foreach (object item in enumerable)
                    {
                        if (count >= 200)
                        {
                            break;
                        }
                        if (item is Vector3)
                        {
                            positions.Add(ToolHelpers.ToVector3Token((Vector3)item));
                            count++;
                        }
                    }
                }
                info["positions"] = positions;
            }
            return info;
        }

        private static object ReadMember(object instance, string name)
        {
            if (instance == null)
            {
                return null;
            }
            Type type = instance.GetType();
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property != null)
            {
                try
                {
                    return property.GetValue(instance, null);
                }
                catch
                {
                    return null;
                }
            }
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field != null)
            {
                try
                {
                    return field.GetValue(instance);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        private static int ReadInt(object instance, string name, int defaultValue)
        {
            object value = ReadMember(instance, name);
            if (value == null)
            {
                return defaultValue;
            }
            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return defaultValue;
            }
        }

        private static int CountCollection(object instance, string name)
        {
            object value = ReadMember(instance, name);
            System.Collections.ICollection collection = value as System.Collections.ICollection;
            if (collection != null)
            {
                return collection.Count;
            }
            System.Collections.IEnumerable enumerable = value as System.Collections.IEnumerable;
            if (enumerable == null)
            {
                return -1;
            }
            int count = 0;
            foreach (object item in enumerable)
            {
                count++;
            }
            return count;
        }
    }
}
