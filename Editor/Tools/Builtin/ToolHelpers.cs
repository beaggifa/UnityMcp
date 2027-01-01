using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Shared helpers for built-in tools: argument parsing, GameObject lookup, path validation.</summary>
    public static class ToolHelpers
    {
        public static string Action(JObject args)
        {
            return (ToolArgs.GetString(args, "action", string.Empty) ?? string.Empty).Trim().ToLowerInvariant();
        }

        public static double GetDouble(JObject args, string name, double defaultValue)
        {
            JToken token = args == null ? null : args[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }
            try
            {
                return token.Value<double>();
            }
            catch
            {
                return defaultValue;
            }
        }

        public static float GetFloat(JObject args, string name, float defaultValue)
        {
            return (float)GetDouble(args, name, defaultValue);
        }

        public static bool Has(JObject args, string name)
        {
            return args != null && args[name] != null && args[name].Type != JTokenType.Null && args[name].Type != JTokenType.Undefined;
        }

        public static bool TryVector3(JToken token, out Vector3 value)
        {
            value = Vector3.zero;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return false;
            }
            if (token.Type == JTokenType.String)
            {
                string[] parts = token.Value<string>().Trim('(', ')').Split(',');
                if (parts.Length >= 3)
                {
                    float x, y, z;
                    if (float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x) &&
                        float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y) &&
                        float.TryParse(parts[2].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z))
                    {
                        value = new Vector3(x, y, z);
                        return true;
                    }
                }
                return false;
            }
            if (token.Type == JTokenType.Array)
            {
                JArray array = (JArray)token;
                if (array.Count >= 3)
                {
                    value = new Vector3(array[0].Value<float>(), array[1].Value<float>(), array[2].Value<float>());
                    return true;
                }
                return false;
            }
            if (token.Type == JTokenType.Object)
            {
                JObject obj = (JObject)token;
                if (obj["x"] != null && obj["y"] != null && obj["z"] != null)
                {
                    value = new Vector3(obj["x"].Value<float>(), obj["y"].Value<float>(), obj["z"].Value<float>());
                    return true;
                }
            }
            return false;
        }

        public static JArray ToVector3Token(Vector3 value)
        {
            return new JArray(value.x, value.y, value.z);
        }

        public static bool TryColor(JToken token, out Color value)
        {
            value = Color.white;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return false;
            }
            if (token.Type == JTokenType.String)
            {
                string text = token.Value<string>().Trim();
                Color parsed;
                if (ColorUtility.TryParseHtmlString(text.StartsWith("#", StringComparison.Ordinal) ? text : "#" + text, out parsed))
                {
                    value = parsed;
                    return true;
                }
                string[] parts = text.Trim('(', ')').Split(',');
                if (parts.Length >= 3)
                {
                    float r, g, b;
                    float a = 1f;
                    if (float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r) &&
                        float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out g) &&
                        float.TryParse(parts[2].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out b))
                    {
                        if (parts.Length >= 4)
                        {
                            float.TryParse(parts[3].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out a);
                        }
                        value = new Color(r, g, b, a);
                        return true;
                    }
                }
                return false;
            }
            if (token.Type == JTokenType.Array)
            {
                JArray array = (JArray)token;
                if (array.Count >= 3)
                {
                    float a = array.Count >= 4 ? array[3].Value<float>() : 1f;
                    value = new Color(array[0].Value<float>(), array[1].Value<float>(), array[2].Value<float>(), a);
                    return true;
                }
                return false;
            }
            if (token.Type == JTokenType.Object)
            {
                JObject obj = (JObject)token;
                if (obj["r"] != null && obj["g"] != null && obj["b"] != null)
                {
                    float a = obj["a"] != null ? obj["a"].Value<float>() : 1f;
                    value = new Color(obj["r"].Value<float>(), obj["g"].Value<float>(), obj["b"].Value<float>(), a);
                    return true;
                }
            }
            return false;
        }

        public static JObject ToColorToken(Color value)
        {
            return new JObject
            {
                ["r"] = value.r,
                ["g"] = value.g,
                ["b"] = value.b,
                ["a"] = value.a
            };
        }

        public static string[] GetStringArray(JObject args, string name)
        {
            JToken token = args == null ? null : args[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return null;
            }
            if (token.Type == JTokenType.Array)
            {
                return ((JArray)token).Select(t => t.Type == JTokenType.Null ? null : t.ToString()).Where(s => s != null).ToArray();
            }
            if (token.Type == JTokenType.String)
            {
                return new[] { token.Value<string>() };
            }
            return null;
        }

        public static string NormalizeAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            string trimmed = path.Trim().Replace('\\', '/');
            string dataPath = Application.dataPath.Replace('\\', '/');
            string projectRoot = dataPath.Substring(0, Math.Max(0, dataPath.Length - "/Assets".Length));
            if (trimmed.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "Assets/" + trimmed.Substring(dataPath.Length + 1);
            }
            else if (trimmed.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(projectRoot.Length + 1);
            }
            trimmed = trimmed.TrimStart('/');
            if (trimmed.Length == 0)
            {
                return null;
            }
            if (!trimmed.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !string.Equals(trimmed, "Assets", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (trimmed.Contains(".."))
            {
                return null;
            }
            return trimmed;
        }

        public static string AssetPathToFullPath(string assetPath)
        {
            string normalized = NormalizeAssetPath(assetPath);
            if (normalized == null)
            {
                return null;
            }
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string full = Path.GetFullPath(Path.Combine(projectRoot, normalized));
            string assetsRoot = Path.GetFullPath(Application.dataPath);
            if (!full.Equals(assetsRoot, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(assetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return full;
        }

        public static string EnsureAssetFolderForFile(string assetPath)
        {
            string normalized = NormalizeAssetPath(assetPath);
            if (normalized == null)
            {
                throw new ArgumentException("Invalid asset path: " + assetPath);
            }
            string fullPath = AssetPathToFullPath(normalized);
            if (fullPath == null)
            {
                throw new ArgumentException("Asset path must be under Assets: " + assetPath);
            }
            string dir = Path.GetDirectoryName(normalized).Replace('\\', '/');
            string fullDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(fullDir) && !Directory.Exists(fullDir))
            {
                Directory.CreateDirectory(fullDir);
            }
            EnsureAssetFolder(dir);
            return fullPath;
        }

        public static void EnsureAssetFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }
            string normalized = NormalizeAssetPath(folder);
            if (normalized == null || normalized == "Assets")
            {
                return;
            }
            string[] parts = normalized.Split('/');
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

        public static string GetTransformPath(Transform transform)
        {
            if (transform == null)
            {
                return string.Empty;
            }
            var parts = new List<string>();
            Transform current = transform;
            while (current != null)
            {
                parts.Add(current.name);
                current = current.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        public static List<GameObject> FindSceneGameObjects(bool includeInactive = true)
        {
            var result = new List<GameObject>();
            UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(GameObject));
            for (int i = 0; i < all.Length; i++)
            {
                GameObject go = all[i] as GameObject;
                if (go == null)
                {
                    continue;
                }
                if (!go.scene.IsValid())
                {
                    continue;
                }
                if (!includeInactive && !go.activeInHierarchy)
                {
                    continue;
                }
                if ((go.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    continue;
                }
                result.Add(go);
            }
            result.Sort(delegate(GameObject a, GameObject b)
            {
                return string.CompareOrdinal(GetTransformPath(a.transform), GetTransformPath(b.transform));
            });
            return result;
        }

        public static GameObject FindGameObject(string query)
        {
            if (string.IsNullOrEmpty(query))
            {
                return null;
            }
            string normalized = query.Trim().TrimStart('/');
            List<GameObject> all = FindSceneGameObjects(true);
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(GetTransformPath(all[i].transform), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].name, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            return null;
        }

        public static GameObject ResolveGameObject(JObject args, out string error, bool required = true)
        {
            error = null;
            if (args == null)
            {
                if (required)
                {
                    error = "Missing GameObject target";
                }
                return null;
            }
            JToken instanceToken = args["instance_id"];
            if (instanceToken != null && instanceToken.Type != JTokenType.Null && instanceToken.Type != JTokenType.Undefined)
            {
                int instanceId;
                try
                {
                    instanceId = instanceToken.Value<int>();
                }
                catch
                {
                    error = "Invalid instance_id";
                    return null;
                }
                List<GameObject> all = FindSceneGameObjects(true);
                for (int i = 0; i < all.Count; i++)
                {
                    if (McpCompat.GetObjectId(all[i]) == instanceId || McpCompat.GetLegacyInstanceId(all[i]) == instanceId)
                    {
                        return all[i];
                    }
                }
                error = "GameObject not found for instance_id " + instanceId;
                return null;
            }
            string[] keys = { "target", "path", "gameObjectPath", "object_path", "name", "query" };
            for (int k = 0; k < keys.Length; k++)
            {
                string value = ToolArgs.GetString(args, keys[k]);
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }
                if (value.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(value);
                    if (prefab != null)
                    {
                        return prefab;
                    }
                }
                GameObject found = FindGameObject(value);
                if (found == null)
                {
                    error = "GameObject not found: " + value;
                    return null;
                }
                return found;
            }
            if (required)
            {
                error = "Missing GameObject target (provide target, path, name or instance_id)";
            }
            return null;
        }

        public static JObject GameObjectSummary(GameObject go)
        {
            var obj = new JObject
            {
                ["instanceId"] = McpCompat.GetObjectId(go),
                ["name"] = go.name,
                ["path"] = GetTransformPath(go.transform),
                ["activeSelf"] = go.activeSelf,
                ["activeInHierarchy"] = go.activeInHierarchy,
                ["tag"] = go.tag,
                ["layer"] = go.layer
            };
            if (go.scene.IsValid())
            {
                obj["scene"] = go.scene.name;
            }
            return obj;
        }

        public static JObject GameObjectDetails(GameObject go)
        {
            JObject obj = GameObjectSummary(go);
            Transform t = go.transform;
            obj["transform"] = new JObject
            {
                ["position"] = ToVector3Token(t.position),
                ["localPosition"] = ToVector3Token(t.localPosition),
                ["eulerAngles"] = ToVector3Token(t.eulerAngles),
                ["localEulerAngles"] = ToVector3Token(t.localEulerAngles),
                ["localScale"] = ToVector3Token(t.localScale),
                ["parent"] = t.parent != null ? GetTransformPath(t.parent) : null,
                ["childCount"] = t.childCount
            };
            var components = new JArray();
            Component[] comps = go.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                if (comps[i] == null)
                {
                    continue;
                }
                var compObj = new JObject
                {
                    ["type"] = comps[i].GetType().Name,
                    ["fullType"] = comps[i].GetType().FullName
                };
                Behaviour behaviour = comps[i] as Behaviour;
                if (behaviour != null)
                {
                    compObj["enabled"] = behaviour.enabled;
                }
                components.Add(compObj);
            }
            obj["components"] = components;
            return obj;
        }

        public static List<Component> FindComponentsByTypeName(GameObject go, string typeName)
        {
            var list = new List<Component>();
            if (go == null || string.IsNullOrEmpty(typeName))
            {
                return list;
            }
            string target = typeName.Trim();
            Component[] comps = go.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                if (comps[i] == null)
                {
                    continue;
                }
                Type type = comps[i].GetType();
                if (string.Equals(type.Name, target, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(type.FullName, target, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(comps[i]);
                }
            }
            if (list.Count == 0)
            {
                for (int i = 0; i < comps.Length; i++)
                {
                    if (comps[i] != null && string.Equals(comps[i].GetType().Name, target, StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(comps[i]);
                    }
                }
            }
            return list;
        }

        public static Component FindComponent(GameObject go, string typeName)
        {
            List<Component> list = FindComponentsByTypeName(go, typeName);
            return list.Count > 0 ? list[0] : null;
        }

        public static Type ResolveComponentType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
            {
                return null;
            }
            string target = typeName.Trim();
            Type exact = Type.GetType(target);
            if (exact != null && typeof(Component).IsAssignableFrom(exact))
            {
                return exact;
            }
            IEnumerable<Type> types = TypeCache.GetTypesDerivedFrom<Component>();
            Type caseInsensitiveMatch = null;
            foreach (Type type in types)
            {
                if (string.Equals(type.FullName, target, StringComparison.OrdinalIgnoreCase) || string.Equals(type.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(type.Name, target, StringComparison.Ordinal))
                    {
                        return type;
                    }
                    if (caseInsensitiveMatch == null || type.Namespace == "UnityEngine" || (type.Namespace != null && type.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal)))
                    {
                        caseInsensitiveMatch = type;
                    }
                }
            }
            return caseInsensitiveMatch;
        }

        public static Type FindTypeByFullName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return null;
            }
            string target = fullName.Trim();
            Type direct = Type.GetType(target);
            if (direct != null)
            {
                return direct;
            }
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type type = assemblies[i].GetType(target, false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        public static Type FindTypeByFullNameLoose(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            string target = name.Trim();
            Type exact = FindTypeByFullName(target);
            if (exact != null)
            {
                return exact;
            }
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type[] types;
                try
                {
                    types = assemblies[i].GetTypes();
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
                    if (string.Equals(types[j].Name, target, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(types[j].FullName, target, StringComparison.OrdinalIgnoreCase))
                    {
                        return types[j];
                    }
                }
            }
            return null;
        }

        public static JObject SerializeException(Exception ex)
        {
            var obj = new JObject
            {
                ["exception"] = ex.GetType().FullName,
                ["message"] = ex.Message
            };
            if (ex.InnerException != null)
            {
                obj["innerMessage"] = ex.InnerException.Message;
            }
            return obj;
        }

        public static string Sha256File(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max) + "...";
        }

        public static void MarkSceneDirty()
        {
            McpCompat.MarkSceneDirty();
        }

        public static string GetActionError(string action, string toolName)
        {
            return ToolResult.Error("Unknown action '" + action + "' for " + toolName,
                new JObject { ["tool"] = toolName, ["action"] = action }, "invalid_action").ToString();
        }
    }
}
