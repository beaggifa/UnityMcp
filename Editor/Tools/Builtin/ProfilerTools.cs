using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;

namespace UnityMcp.Editor
{
    public static class ProfilerTools
    {
        [McpTool("manage_profiler", Description = "Read memory/runtime statistics, measure GameObject memory, toggle the Profiler and list available profiler markers.", Groups = new[] { "profiling" })]
        public static JObject manage_profiler(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_memory":
                    return GetMemory();
                case "get_stats":
                    return GetStats();
                case "get_object_memory":
                    return GetObjectMemory(args);
                case "set_enabled":
                    return SetEnabled(args);
                case "list_markers":
                    return ListMarkers(args);
                case "get_counters":
                    return GetCounters(args);
                case "":
                case "get":
                    return GetStats();
                default:
                    return ToolResult.Error("Unknown action for manage_profiler: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_profiler_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Read profiler/memory statistics and configure the Profiler.",
                new[] { "get_stats", "get_memory", "get_object_memory", "set_enabled", "list_markers", "get_counters" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path for get_object_memory")),
                ToolSchemaBuilder.Prop("includeChildren", ToolSchemaBuilder.Boolean("Include children in get_object_memory (default false)")),
                ToolSchemaBuilder.Prop("enabled", ToolSchemaBuilder.Boolean("Enable or disable the Profiler for set_enabled")),
                ToolSchemaBuilder.Prop("area", ToolSchemaBuilder.String("Optional ProfilerArea name to toggle for set_enabled")),
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Optional substring filter for list_markers")),
                ToolSchemaBuilder.Prop("names", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Profiler counter/marker name"), "Counter names for get_counters (defaults to common GC/memory/frame counters)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum markers to return (default 100)")));
        }

        private static long SafeLong(Func<long> getter)
        {
            try
            {
                return getter();
            }
            catch
            {
                return 0L;
            }
        }

        private static JObject GetMemory()
        {
            return ToolResult.Success("Memory statistics", new JObject
            {
                ["monoUsedBytes"] = SafeLong(delegate { return Profiler.GetMonoUsedSizeLong(); }),
                ["monoHeapBytes"] = SafeLong(delegate { return Profiler.GetMonoHeapSizeLong(); }),
                ["totalAllocatedBytes"] = SafeLong(delegate { return Profiler.GetTotalAllocatedMemoryLong(); }),
                ["totalReservedBytes"] = SafeLong(delegate { return Profiler.GetTotalReservedMemoryLong(); }),
                ["totalUnusedReservedBytes"] = SafeLong(delegate { return Profiler.GetTotalUnusedReservedMemoryLong(); }),
                ["tempAllocatorBytes"] = SafeLong(delegate { return Convert.ToInt64(Profiler.GetTempAllocatorSize()); }),
                ["gcTotalMemory"] = SafeLong(delegate { return GC.GetTotalMemory(false); }),
                ["gcCollectionCountGen0"] = GC.CollectionCount(0),
                ["gcCollectionCountGen1"] = GC.CollectionCount(1),
                ["gcCollectionCountGen2"] = GC.CollectionCount(2)
            });
        }

        private static JObject GetStats()
        {
            bool supported = false;
            bool enabled = false;
            try
            {
                supported = Profiler.supported;
                enabled = Profiler.enabled;
            }
            catch
            {
            }
            return ToolResult.Success("Profiler statistics", new JObject
            {
                ["profilerSupported"] = supported,
                ["profilerEnabled"] = enabled,
                ["isPlaying"] = EditorApplication.isPlaying,
                ["isPaused"] = EditorApplication.isPaused,
                ["isCompiling"] = EditorApplication.isCompiling,
                ["unityVersion"] = Application.unityVersion,
                ["platform"] = Application.platform.ToString(),
                ["processorCount"] = SystemInfo.processorCount,
                ["systemMemorySizeMB"] = SystemInfo.systemMemorySize,
                ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName,
                ["graphicsDeviceVersion"] = SystemInfo.graphicsDeviceVersion,
                ["operatingSystem"] = SystemInfo.operatingSystem,
                ["screenWidth"] = Screen.width,
                ["screenHeight"] = Screen.height,
                ["monoUsedBytes"] = SafeLong(delegate { return Profiler.GetMonoUsedSizeLong(); }),
                ["monoHeapBytes"] = SafeLong(delegate { return Profiler.GetMonoHeapSizeLong(); }),
                ["totalAllocatedBytes"] = SafeLong(delegate { return Profiler.GetTotalAllocatedMemoryLong(); }),
                ["totalReservedBytes"] = SafeLong(delegate { return Profiler.GetTotalReservedMemoryLong(); }),
                ["tempAllocatorBytes"] = SafeLong(delegate { return Convert.ToInt64(Profiler.GetTempAllocatorSize()); }),
                ["gcTotalMemory"] = SafeLong(delegate { return GC.GetTotalMemory(false); }),
                ["gcCollectionCountGen0"] = GC.CollectionCount(0),
                ["gcCollectionCountGen1"] = GC.CollectionCount(1),
                ["gcCollectionCountGen2"] = GC.CollectionCount(2)
            });
        }

        private static JObject GetObjectMemory(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            bool includeChildren = ToolArgs.GetBool(args, "includeChildren", false);
            var seen = new HashSet<int>();
            var items = new JArray();
            long total = 0;
            int objectCount = 0;

            Action<UnityEngine.Object, string, string> measure = delegate(UnityEngine.Object obj, string name, string type)
            {
                if (obj == null)
                {
                    return;
                }
                int id = McpCompat.GetObjectId(obj);
                if (!seen.Add(id))
                {
                    return;
                }
                long bytes = 0;
                try
                {
                    bytes = Profiler.GetRuntimeMemorySizeLong(obj);
                }
                catch
                {
                    bytes = 0;
                }
                objectCount++;
                total += bytes;
                items.Add(new JObject
                {
                    ["name"] = name,
                    ["type"] = type,
                    ["bytes"] = bytes
                });
            };

            Action<GameObject> visit = delegate(GameObject current)
            {
                measure(current, ToolHelpers.GetTransformPath(current.transform), "GameObject");
                Component[] comps = current.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component comp = comps[i];
                    if (comp == null)
                    {
                        continue;
                    }
                    measure(comp, ToolHelpers.GetTransformPath(current.transform), comp.GetType().Name);
                    Renderer renderer = comp as Renderer;
                    if (renderer != null)
                    {
                        Material[] materials = renderer.sharedMaterials;
                        for (int m = 0; m < materials.Length; m++)
                        {
                            Material mat = materials[m];
                            if (mat == null)
                            {
                                continue;
                            }
                            measure(mat, mat.name, "Material");
                            if (mat.HasProperty("_MainTex"))
                            {
                                Texture tex = mat.mainTexture;
                                if (tex != null)
                                {
                                    measure(tex, tex.name, "Texture");
                                }
                            }
                        }
                    }
                    MeshFilter meshFilter = comp as MeshFilter;
                    if (meshFilter != null && meshFilter.sharedMesh != null)
                    {
                        measure(meshFilter.sharedMesh, meshFilter.sharedMesh.name, "Mesh");
                    }
                    SkinnedMeshRenderer skinned = comp as SkinnedMeshRenderer;
                    if (skinned != null && skinned.sharedMesh != null)
                    {
                        measure(skinned.sharedMesh, skinned.sharedMesh.name, "Mesh");
                    }
                }
            };

            if (includeChildren)
            {
                Transform[] transforms = go.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < transforms.Length; i++)
                {
                    visit(transforms[i].gameObject);
                }
            }
            else
            {
                visit(go);
            }

            return ToolResult.Success("Object memory measured", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["includeChildren"] = includeChildren,
                ["objectCount"] = objectCount,
                ["totalBytes"] = total,
                ["totalKB"] = Math.Round(total / 1024.0, 2),
                ["totalMB"] = Math.Round(total / (1024.0 * 1024.0), 3),
                ["breakdown"] = items
            });
        }

        private static JObject SetEnabled(JObject args)
        {
            bool previous;
            try
            {
                previous = Profiler.enabled;
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Profiler is not available: " + ex.Message, ToolHelpers.SerializeException(ex), "not_supported");
            }
            bool enabled = ToolArgs.GetBool(args, "enabled", !previous);
            Profiler.enabled = enabled;
            JObject areaData = null;
            string areaName = ToolArgs.GetString(args, "area", null);
            if (!string.IsNullOrEmpty(areaName))
            {
                ProfilerArea area;
                if (!Enum.TryParse(areaName, true, out area))
                {
                    return ToolResult.Error("Unknown ProfilerArea: " + areaName, new JObject { ["area"] = areaName }, "invalid_params");
                }
                bool areaEnabled = ToolArgs.GetBool(args, "areaEnabled", enabled);
                Profiler.SetAreaEnabled(area, areaEnabled);
                areaData = new JObject
                {
                    ["name"] = area.ToString(),
                    ["enabled"] = areaEnabled
                };
            }
            return ToolResult.Success("Profiler " + (enabled ? "enabled" : "disabled"), new JObject
            {
                ["previous"] = previous,
                ["enabled"] = Profiler.enabled,
                ["area"] = areaData
            });
        }

        private static JObject ListMarkers(JObject args)
        {
            Type handleType = FindProfilerRecorderHandleType();
            if (handleType == null)
            {
                return ToolResult.Error("ProfilerRecorderHandle is not available in this Unity version", null, "not_supported");
            }
            string query = ToolArgs.GetString(args, "query", null);
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            try
            {
                Type listType = typeof(List<>).MakeGenericType(handleType);
                object handleList = Activator.CreateInstance(listType);
                MethodInfo getAvailable = handleType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetAvailable" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == listType);
                if (getAvailable == null)
                {
                    return ToolResult.Error("ProfilerRecorderHandle.GetAvailable is not available in this Unity version", null, "not_supported");
                }
                getAvailable.Invoke(null, new[] { handleList });
                MethodInfo getDescription = handleType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetDescription" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == handleType);
                var markers = new JArray();
                int total = 0;
                int matched = 0;
                foreach (object handle in (IEnumerable)handleList)
                {
                    total++;
                    string name = null;
                    string category = null;
                    string unit = null;
                    if (getDescription != null)
                    {
                        object description = getDescription.Invoke(null, new[] { handle });
                        Type descType = description.GetType();
                        name = ReadStringProperty(descType, description, "name", "Name");
                        object categoryValue = ReadProperty(descType, description, "category", "Category");
                        if (categoryValue != null)
                        {
                            category = categoryValue.ToString();
                        }
                        object unitValue = ReadProperty(descType, description, "unitType", "UnitType");
                        if (unitValue != null)
                        {
                            unit = unitValue.ToString();
                        }
                    }
                    if (string.IsNullOrEmpty(name))
                    {
                        name = handle.ToString();
                    }
                    if (!string.IsNullOrEmpty(query) && name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        (category == null || category.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        continue;
                    }
                    matched++;
                    if (markers.Count < limit)
                    {
                        markers.Add(new JObject
                        {
                            ["name"] = name,
                            ["category"] = category,
                            ["unit"] = unit
                        });
                    }
                }
                return ToolResult.Success("Listed " + markers.Count + " profiler marker(s)", new JObject
                {
                    ["totalAvailable"] = total,
                    ["matched"] = matched,
                    ["count"] = markers.Count,
                    ["truncated"] = matched > markers.Count,
                    ["markers"] = markers
                });
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                return ToolResult.Error("Failed to enumerate profiler markers: " + inner.Message, ToolHelpers.SerializeException(inner), "not_supported");
            }
        }

        private static JObject GetCounters(JObject args)
        {
            Type handleType = FindProfilerRecorderHandleType();
            Type recorderType = ToolHelpers.FindTypeByFullName("Unity.Profiling.ProfilerRecorder");
            if (handleType == null || recorderType == null)
            {
                return ToolResult.Error("ProfilerRecorder is not available in this Unity version", null, "not_supported");
            }
            var requested = new List<string>();
            JArray namesArg = args != null ? args["names"] as JArray : null;
            if (namesArg != null && namesArg.Count > 0)
            {
                foreach (JToken token in namesArg)
                {
                    string name = token != null ? token.ToString().Trim() : null;
                    if (!string.IsNullOrEmpty(name))
                    {
                        requested.Add(name);
                    }
                }
            }
            if (requested.Count == 0)
            {
                requested.AddRange(new[]
                {
                    "GC Allocated In Frame",
                    "System Used Memory",
                    "Total Used Memory",
                    "Main Thread Frame Time"
                });
            }
            try
            {
                Type listType = typeof(List<>).MakeGenericType(handleType);
                object handleList = Activator.CreateInstance(listType);
                MethodInfo getAvailable = handleType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetAvailable" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == listType);
                if (getAvailable == null)
                {
                    return ToolResult.Error("ProfilerRecorderHandle.GetAvailable is not available in this Unity version", null, "not_supported");
                }
                getAvailable.Invoke(null, new[] { handleList });
                MethodInfo getDescription = handleType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetDescription" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == handleType);
                var handlesByName = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                var categoriesByName = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (object handle in (IEnumerable)handleList)
                {
                    if (getDescription == null)
                    {
                        break;
                    }
                    object description = getDescription.Invoke(null, new[] { handle });
                    string name = ReadStringProperty(description.GetType(), description, "name", "Name");
                    if (!string.IsNullOrEmpty(name) && !handlesByName.ContainsKey(name))
                    {
                        handlesByName[name] = handle;
                        object categoryValue = ReadProperty(description.GetType(), description, "category", "Category");
                        if (categoryValue != null)
                        {
                            categoriesByName[name] = categoryValue;
                        }
                    }
                }
                MethodInfo startNew = recorderType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "StartNew" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == handleType && m.GetParameters()[1].ParameterType == typeof(int));
                MethodInfo startNewByName = recorderType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "StartNew" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType.Name == "ProfilerCategory" && m.GetParameters()[1].ParameterType == typeof(string) && m.GetParameters()[2].ParameterType == typeof(int) && m.GetParameters()[3].ParameterType.IsEnum);
                object defaultOptions = startNewByName != null ? Enum.ToObject(startNewByName.GetParameters()[3].ParameterType, 0) : null;
                PropertyInfo currentValue = recorderType.GetProperty("CurrentValue", BindingFlags.Public | BindingFlags.Instance);
                PropertyInfo validProp = recorderType.GetProperty("Valid", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo disposeMethod = recorderType.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if ((startNew == null && startNewByName == null) || currentValue == null)
                {
                    return ToolResult.Error("ProfilerRecorder.StartNew is not available in this Unity version", null, "not_supported");
                }
                var counters = new JArray();
                foreach (string name in requested)
                {
                    object handle;
                    if (!handlesByName.TryGetValue(name, out handle))
                    {
                        counters.Add(new JObject { ["name"] = name, ["available"] = false, ["value"] = null });
                        continue;
                    }
                    object recorder = null;
                    try
                    {
                        if (startNew != null)
                        {
                            recorder = startNew.Invoke(null, new object[] { handle, 1 });
                        }
                        else
                        {
                            object categoryValue;
                            if (!categoriesByName.TryGetValue(name, out categoryValue))
                            {
                                counters.Add(new JObject { ["name"] = name, ["available"] = false, ["value"] = null });
                                continue;
                            }
                            recorder = startNewByName.Invoke(null, new object[] { categoryValue, name, 1, defaultOptions });
                        }
                        bool valid = true;
                        if (validProp != null)
                        {
                            object validValue = validProp.GetValue(recorder, null);
                            valid = validValue is bool && (bool)validValue;
                        }
                        object value = currentValue.GetValue(recorder, null);
                        counters.Add(new JObject
                        {
                            ["name"] = name,
                            ["available"] = true,
                            ["valid"] = valid,
                            ["value"] = value != null ? JToken.FromObject(value) : null
                        });
                    }
                    finally
                    {
                        if (recorder != null && disposeMethod != null)
                        {
                            try
                            {
                                disposeMethod.Invoke(recorder, null);
                            }
                            catch
                            {
                            }
                        }
                    }
                }
                return ToolResult.Success("Profiler counters read", new JObject
                {
                    ["knownCounterCount"] = handlesByName.Count,
                    ["count"] = counters.Count,
                    ["counters"] = counters
                });
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                return ToolResult.Error("Failed to read profiler counters: " + inner.Message, ToolHelpers.SerializeException(inner), "not_supported");
            }
        }

        private static object ReadProperty(Type type, object instance, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                PropertyInfo property = type.GetProperty(names[i], BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (property != null)
                {
                    try
                    {
                        return property.GetValue(instance, null);
                    }
                    catch
                    {
                    }
                }
                FieldInfo field = type.GetField(names[i], BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (field != null)
                {
                    try
                    {
                        return field.GetValue(instance);
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }

        private static Type FindProfilerRecorderHandleType()
        {
            Type type = ToolHelpers.FindTypeByFullName("Unity.Profiling.ProfilerRecorderHandle");
            if (type != null)
            {
                return type;
            }
            type = ToolHelpers.FindTypeByFullName("Unity.Profiling.LowLevel.Unsafe.ProfilerRecorderHandle");
            if (type != null)
            {
                return type;
            }
            return ToolHelpers.FindTypeByFullNameLoose("ProfilerRecorderHandle");
        }

        private static string ReadStringProperty(Type type, object instance, params string[] names)
        {
            object value = ReadProperty(type, instance, names);
            return value != null ? value.ToString() : null;
        }
    }
}
