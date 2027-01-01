using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class VfxTools
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        [McpTool("manage_shader", Description = "Inspect, list and create shader assets, including a built-in Unlit template.", Groups = new[] { "vfx" })]
        public static JObject manage_shader(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_info":
                    return ShaderGetInfo(args);
                case "list":
                    return ShaderList(args);
                case "create":
                    return ShaderCreate(args);
                default:
                    return ToolResult.Error("Unknown action for manage_shader: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_shader_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Inspect, list and create shader assets.",
                new[] { "get_info", "list", "create" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Shader asset path Assets/.../*.shader")),
                ToolSchemaBuilder.Prop("shaderName", ToolSchemaBuilder.String("Shader name inside the file, e.g. UnityMcp/Unlit")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder for list (default Assets)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for list")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing shader on create")));
        }

        private static JObject ShaderGetInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
            if (shader == null)
            {
                return ToolResult.Error("Shader not found: " + assetPath, null, "not_found");
            }
            return ToolResult.Success("Shader info", BuildShaderInfo(assetPath, shader));
        }

        private static JObject BuildShaderInfo(string assetPath, Shader shader)
        {
            var properties = new JArray();
            int count = shader.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                properties.Add(new JObject
                {
                    ["name"] = shader.GetPropertyName(i),
                    ["type"] = shader.GetPropertyType(i).ToString(),
                    ["description"] = shader.GetPropertyDescription(i)
                });
            }
            return new JObject
            {
                ["path"] = assetPath,
                ["name"] = shader.name,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["isSupported"] = shader.isSupported,
                ["renderQueue"] = shader.renderQueue,
                ["passCount"] = shader.passCount,
                ["propertyCount"] = properties.Count,
                ["properties"] = properties
            };
        }

        private static JObject ShaderList(JObject args)
        {
            string folder = ToolArgs.GetString(args, "folder", "Assets");
            string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets" : folder);
            if (normalizedFolder == null || !AssetDatabase.IsValidFolder(normalizedFolder))
            {
                return ToolResult.Error("Folder not found: " + folder, null, "not_found");
            }
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            string[] guids = AssetDatabase.FindAssets("t:Shader", new[] { normalizedFolder });
            List<string> paths = guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p) && p.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(paths[i]);
                items.Add(new JObject
                {
                    ["path"] = paths[i],
                    ["name"] = shader != null ? shader.name : Path.GetFileName(paths[i]),
                    ["guid"] = AssetDatabase.AssetPathToGUID(paths[i])
                });
            }
            return ToolResult.Success("Found " + paths.Count + " shader(s)", new JObject
            {
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["shaders"] = items
            });
        }

        private static JObject ShaderCreate(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid shader path; expected Assets/.../*.shader", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid shader path", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Shader already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            string shaderName = ToolArgs.GetString(args, "shaderName", null);
            if (string.IsNullOrEmpty(shaderName))
            {
                shaderName = "UnityMcp/" + Path.GetFileNameWithoutExtension(assetPath);
            }
            string source = "Shader \"" + shaderName.Replace("\"", string.Empty) + "\"\n{\n    Properties\n    {\n        _Color (\"Color\", Color) = (1,1,1,1)\n        _MainTex (\"Texture\", 2D) = \"white\" {}\n    }\n    SubShader\n    {\n        Tags { \"RenderType\"=\"Opaque\" \"Queue\"=\"Geometry\" }\n        LOD 100\n        Pass\n        {\n            CGPROGRAM\n            #pragma vertex vert\n            #pragma fragment frag\n            #include \"UnityCG.cginc\"\n            struct appdata\n            {\n                float4 vertex : POSITION;\n                float2 uv : TEXCOORD0;\n            };\n            struct v2f\n            {\n                float2 uv : TEXCOORD0;\n                float4 vertex : SV_POSITION;\n            };\n            sampler2D _MainTex;\n            float4 _MainTex_ST;\n            fixed4 _Color;\n            v2f vert (appdata v)\n            {\n                v2f o;\n                o.vertex = UnityObjectToClipPos(v.vertex);\n                o.uv = TRANSFORM_TEX(v.uv, _MainTex);\n                return o;\n            }\n            fixed4 frag (v2f i) : SV_Target\n            {\n                return tex2D(_MainTex, i.uv) * _Color;\n            }\n            ENDCG\n        }\n    }\n}\n";
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                File.WriteAllText(fullPath, source, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to create shader: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
            if (shader == null)
            {
                return ToolResult.Error("Shader file was written but failed to import: " + assetPath, null, "exception");
            }
            JObject data = BuildShaderInfo(assetPath, shader);
            data["template"] = "unlit";
            return ToolResult.Success("Shader created: " + assetPath, data);
        }

        [McpTool("manage_material", Description = "Create, inspect, modify, list and assign materials.", Groups = new[] { "vfx" })]
        public static JObject manage_material(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create":
                    return MaterialCreate(args);
                case "get_info":
                    return MaterialGetInfo(args);
                case "set_property":
                    return MaterialSetProperty(args);
                case "assign":
                    return MaterialAssign(args);
                case "list":
                    return MaterialList(args);
                default:
                    return ToolResult.Error("Unknown action for manage_material: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_material_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create, inspect, modify and assign materials.",
                new[] { "create", "get_info", "set_property", "assign", "list" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Material asset path Assets/.../*.mat")),
                ToolSchemaBuilder.Prop("shader", ToolSchemaBuilder.String("Shader name (e.g. Standard) or shader asset path")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Initial property values keyed by shader property name")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing material on create")),
                ToolSchemaBuilder.Prop("property", ToolSchemaBuilder.String("Shader property name for set_property")),
                ToolSchemaBuilder.Prop("value", ToolSchemaBuilder.Freeform("Property value token for set_property")),
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path for assign")),
                ToolSchemaBuilder.Prop("material", ToolSchemaBuilder.String("Material asset path for assign")),
                ToolSchemaBuilder.Prop("materialIndex", ToolSchemaBuilder.Integer("Optional material slot index for assign")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder for list (default Assets)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for list")));
        }

        private static JObject MaterialCreate(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid material path; expected Assets/.../*.mat", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid material path", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Material already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            string shaderSpec = ToolArgs.GetString(args, "shader", "Standard") ?? "Standard";
            Shader shader = ResolveShader(shaderSpec);
            if (shader == null)
            {
                return ToolResult.Error("Shader not found: " + shaderSpec, new JObject { ["shader"] = shaderSpec }, "shader_not_found");
            }
            var material = new Material(shader);
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null)
            {
                foreach (JProperty property in properties.Properties())
                {
                    string setError = ApplyMaterialProperty(material, property.Name, property.Value);
                    if (setError != null)
                    {
                        UnityEngine.Object.DestroyImmediate(material);
                        return ToolResult.Error(setError, new JObject { ["property"] = property.Name }, "invalid_property");
                    }
                }
            }
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                if (File.Exists(fullPath))
                {
                    AssetDatabase.DeleteAsset(assetPath);
                }
                AssetDatabase.CreateAsset(material, assetPath);
                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssets();
            }
            catch (Exception ex)
            {
                UnityEngine.Object.DestroyImmediate(material);
                return ToolResult.Error("Failed to save material: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            Material loaded = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            JObject data = BuildMaterialInfo(assetPath, loaded);
            data["overwritten"] = File.Exists(fullPath) && File.Exists(fullPath + ".meta") && overwrite;
            return ToolResult.Success("Material created: " + assetPath, data);
        }

        private static Shader ResolveShader(string spec)
        {
            if (string.IsNullOrEmpty(spec))
            {
                return null;
            }
            string trimmed = spec.Trim();
            string normalized = ToolHelpers.NormalizeAssetPath(trimmed);
            if (normalized != null && normalized.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            {
                return AssetDatabase.LoadAssetAtPath<Shader>(normalized);
            }
            Shader found = Shader.Find(trimmed);
            if (found != null)
            {
                return found;
            }
            return null;
        }

        private static JObject MaterialGetInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            Material material = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (material == null)
            {
                return ToolResult.Error("Material not found: " + assetPath, null, "not_found");
            }
            return ToolResult.Success("Material info", BuildMaterialInfo(assetPath, material));
        }

        private static JObject BuildMaterialInfo(string assetPath, Material material)
        {
            if (material == null)
            {
                return new JObject { ["path"] = assetPath };
            }
            var properties = new JObject();
            Shader shader = material.shader;
            if (shader != null)
            {
                int count = shader.GetPropertyCount();
                for (int i = 0; i < count; i++)
                {
                    string propertyName = shader.GetPropertyName(i);
                    UnityEngine.Rendering.ShaderPropertyType type = shader.GetPropertyType(i);
                    var entry = new JObject { ["type"] = type.ToString() };
                    switch (type)
                    {
                        case UnityEngine.Rendering.ShaderPropertyType.Color:
                            Color c = material.GetColor(propertyName);
                            entry["value"] = ToolHelpers.ToColorToken(c);
                            entry["hex"] = "#" + ColorUtility.ToHtmlStringRGBA(c);
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Vector:
                            Vector4 v = material.GetVector(propertyName);
                            entry["value"] = new JArray(v.x, v.y, v.z, v.w);
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Float:
                        case UnityEngine.Rendering.ShaderPropertyType.Range:
                            entry["value"] = material.GetFloat(propertyName);
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Texture:
                            Texture texture = material.GetTexture(propertyName);
                            entry["value"] = texture != null ? AssetDatabase.GetAssetPath(texture) : null;
                            break;
                        default:
                            entry["value"] = null;
                            break;
                    }
                    properties[propertyName] = entry;
                }
            }
            string shaderPath = shader != null ? AssetDatabase.GetAssetPath(shader) : string.Empty;
            return new JObject
            {
                ["path"] = assetPath,
                ["name"] = material.name,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["shader"] = shader != null ? shader.name : null,
                ["shaderAssetPath"] = string.IsNullOrEmpty(shaderPath) ? null : shaderPath,
                ["renderQueue"] = material.renderQueue,
                ["propertyCount"] = properties.Count,
                ["properties"] = properties
            };
        }

        private static JObject MaterialSetProperty(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            Material material = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (material == null)
            {
                return ToolResult.Error("Material not found: " + assetPath, null, "not_found");
            }
            string propertyName = ToolArgs.GetString(args, "property", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(propertyName))
            {
                return ToolResult.Error("Missing required argument: property", null, "invalid_params");
            }
            JToken value = args != null ? args["value"] : null;
            if (value == null)
            {
                return ToolResult.Error("Missing required argument: value", null, "invalid_params");
            }
            string error = ApplyMaterialProperty(material, propertyName, value);
            if (error != null)
            {
                return ToolResult.Error(error, new JObject { ["property"] = propertyName }, "invalid_property");
            }
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Material property updated", BuildMaterialInfo(assetPath, material));
        }

        private static string ApplyMaterialProperty(Material material, string propertyName, JToken value)
        {
            Shader shader = material.shader;
            if (shader == null)
            {
                return "Material has no shader";
            }
            int index = -1;
            int count = shader.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                if (shader.GetPropertyName(i) == propertyName)
                {
                    index = i;
                    break;
                }
            }
            if (index < 0)
            {
                return "Shader property not found: " + propertyName;
            }
            UnityEngine.Rendering.ShaderPropertyType type = shader.GetPropertyType(index);
            try
            {
                switch (type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        {
                            Color color;
                            if (!ToolHelpers.TryColor(value, out color))
                            {
                                return "Invalid color for " + propertyName;
                            }
                            material.SetColor(propertyName, color);
                            return null;
                        }
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        {
                            JArray array = value as JArray;
                            if (array != null && array.Count >= 3)
                            {
                                float w = array.Count >= 4 ? array[3].Value<float>() : 0f;
                                material.SetVector(propertyName, new Vector4(array[0].Value<float>(), array[1].Value<float>(), array[2].Value<float>(), w));
                                return null;
                            }
                            JObject obj = value as JObject;
                            if (obj != null && obj["x"] != null && obj["y"] != null)
                            {
                                float w = obj["w"] != null ? obj["w"].Value<float>() : 0f;
                                float z = obj["z"] != null ? obj["z"].Value<float>() : 0f;
                                material.SetVector(propertyName, new Vector4(obj["x"].Value<float>(), obj["y"].Value<float>(), z, w));
                                return null;
                            }
                            return "Invalid vector for " + propertyName;
                        }
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        material.SetFloat(propertyName, value.Value<float>());
                        return null;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        {
                            if (value.Type == JTokenType.Null)
                            {
                                material.SetTexture(propertyName, null);
                                return null;
                            }
                            string texturePath = ToolHelpers.NormalizeAssetPath(value.Value<string>());
                            Texture texture = texturePath != null ? AssetDatabase.LoadAssetAtPath<Texture>(texturePath) : null;
                            if (texture == null)
                            {
                                return "Texture asset not found: " + value;
                            }
                            material.SetTexture(propertyName, texture);
                            return null;
                        }
                    default:
                        return "Unsupported shader property type: " + type;
                }
            }
            catch (Exception ex)
            {
                return "Failed to set " + propertyName + ": " + ex.Message;
            }
        }

        private static JObject MaterialAssign(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer == null)
            {
                return ToolResult.Error("GameObject has no Renderer: " + go.name, new JObject { ["gameObject"] = ToolHelpers.GetTransformPath(go.transform) }, "not_found");
            }
            string materialPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "material", ToolArgs.GetString(args, "path", null)));
            if (materialPath == null)
            {
                return ToolResult.Error("Missing or invalid material path", null, "invalid_path");
            }
            Material material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                return ToolResult.Error("Material not found: " + materialPath, null, "not_found");
            }
            Undo.RecordObject(renderer, "Assign Material");
            Material[] existing = renderer.sharedMaterials;
            int materialIndex = ToolArgs.GetInt(args, "materialIndex", -1);
            if (materialIndex >= 0 && existing.Length > 0)
            {
                if (materialIndex >= existing.Length)
                {
                    return ToolResult.Error("materialIndex " + materialIndex + " out of range (Renderer has " + existing.Length + " slot(s))", null, "invalid_params");
                }
                existing[materialIndex] = material;
                renderer.sharedMaterials = existing;
            }
            else
            {
                renderer.sharedMaterial = material;
                materialIndex = 0;
            }
            EditorUtility.SetDirty(renderer);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Material assigned", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["renderer"] = renderer.GetType().Name,
                ["material"] = materialPath,
                ["materialIndex"] = materialIndex,
                ["slotCount"] = renderer.sharedMaterials.Length
            });
        }

        private static JObject MaterialList(JObject args)
        {
            string folder = ToolArgs.GetString(args, "folder", "Assets");
            string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets" : folder);
            if (normalizedFolder == null || !AssetDatabase.IsValidFolder(normalizedFolder))
            {
                return ToolResult.Error("Folder not found: " + folder, null, "not_found");
            }
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            string[] guids = AssetDatabase.FindAssets("t:Material", new[] { normalizedFolder });
            List<string> paths = guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                Material material = AssetDatabase.LoadAssetAtPath<Material>(paths[i]);
                items.Add(new JObject
                {
                    ["path"] = paths[i],
                    ["name"] = material != null ? material.name : Path.GetFileName(paths[i]),
                    ["shader"] = material != null && material.shader != null ? material.shader.name : null,
                    ["guid"] = AssetDatabase.AssetPathToGUID(paths[i])
                });
            }
            return ToolResult.Success("Found " + paths.Count + " material(s)", new JObject
            {
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["materials"] = items
            });
        }

        [McpTool("manage_texture", Description = "Inspect, create procedural PNG textures, list textures and change TextureImporter settings.", Groups = new[] { "vfx" })]
        public static JObject manage_texture(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_info":
                    return TextureGetInfo(args);
                case "create":
                    return TextureCreate(args);
                case "set_import_settings":
                    return TextureSetImportSettings(args);
                case "list":
                    return TextureList(args);
                default:
                    return ToolResult.Error("Unknown action for manage_texture: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_texture_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Inspect, create, configure and list textures.",
                new[] { "get_info", "create", "set_import_settings", "list" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Texture asset path Assets/.../*.png")),
                ToolSchemaBuilder.Prop("width", ToolSchemaBuilder.Integer("Texture width for create (default 64)")),
                ToolSchemaBuilder.Prop("height", ToolSchemaBuilder.Integer("Texture height for create (default 64)")),
                ToolSchemaBuilder.Prop("color", ToolSchemaBuilder.String("Primary color (hex or [r,g,b,a])")),
                ToolSchemaBuilder.Prop("color2", ToolSchemaBuilder.String("Optional second color for a vertical gradient")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing texture on create")),
                ToolSchemaBuilder.Prop("settings", ToolSchemaBuilder.AnyObject("TextureImporter settings for set_import_settings: textureType, sRGBTexture, mipmapEnabled, isReadable, maxTextureSize, filterMode, wrapMode, alphaIsTransparency, textureCompression")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder for list (default Assets)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for list")));
        }

        private static JObject TextureGetInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (texture == null)
            {
                return ToolResult.Error("Texture not found: " + assetPath, null, "not_found");
            }
            return ToolResult.Success("Texture info", BuildTextureInfo(assetPath, texture));
        }

        private static JObject BuildTextureInfo(string assetPath, Texture2D texture)
        {
            var data = new JObject
            {
                ["path"] = assetPath,
                ["name"] = texture.name,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["width"] = texture.width,
                ["height"] = texture.height,
                ["format"] = texture.format.ToString(),
                ["mipmapCount"] = texture.mipmapCount,
                ["filterMode"] = texture.filterMode.ToString(),
                ["wrapMode"] = texture.wrapMode.ToString(),
                ["anisoLevel"] = texture.anisoLevel
            };
            TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                data["importerSettings"] = new JObject
                {
                    ["textureType"] = importer.textureType.ToString(),
                    ["sRGBTexture"] = importer.sRGBTexture,
                    ["mipmapEnabled"] = importer.mipmapEnabled,
                    ["isReadable"] = importer.isReadable,
                    ["maxTextureSize"] = importer.maxTextureSize,
                    ["alphaIsTransparency"] = importer.alphaIsTransparency,
                    ["textureCompression"] = importer.textureCompression.ToString(),
                    ["filterMode"] = importer.filterMode.ToString(),
                    ["wrapMode"] = importer.wrapMode.ToString()
                };
            }
            return data;
        }

        private static JObject TextureCreate(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid texture path; expected Assets/.../*.png", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid texture path", null, "invalid_path");
            }
            int width = ToolArgs.GetInt(args, "width", 64);
            int height = ToolArgs.GetInt(args, "height", 64);
            if (width < 1 || height < 1 || width > 4096 || height > 4096)
            {
                return ToolResult.Error("Texture dimensions must be between 1 and 4096", new JObject { ["width"] = width, ["height"] = height }, "invalid_params");
            }
            Color primary = Color.white;
            Color secondary = primary;
            bool hasGradient = args != null && args["color2"] != null;
            bool hasColor = args != null && args["color"] != null && ToolHelpers.TryColor(args["color"], out primary);
            if (args != null && args["color"] != null && !hasColor)
            {
                return ToolResult.Error("Invalid color value", null, "invalid_params");
            }
            if (hasGradient)
            {
                if (!ToolHelpers.TryColor(args["color2"], out secondary))
                {
                    return ToolResult.Error("Invalid color2 value", null, "invalid_params");
                }
            }
            else
            {
                secondary = primary;
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Texture already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                var pixels = new Color[width * height];
                for (int y = 0; y < height; y++)
                {
                    Color rowColor = Color.Lerp(primary, secondary, height > 1 ? (float)y / (height - 1) : 0f);
                    for (int x = 0; x < width; x++)
                    {
                        pixels[y * width + x] = rowColor;
                    }
                }
                texture.SetPixels(pixels);
                texture.Apply();
                byte[] png = texture.EncodeToPNG();
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                File.WriteAllBytes(fullPath, png);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to create texture: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            Texture2D loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (loaded == null)
            {
                return ToolResult.Error("Texture written but failed to import: " + assetPath, null, "exception");
            }
            JObject data = BuildTextureInfo(assetPath, loaded);
            data["bytes"] = new FileInfo(fullPath).Length;
            return ToolResult.Success("Texture created: " + assetPath, data);
        }

        private static JObject TextureSetImportSettings(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
            {
                return ToolResult.Error("TextureImporter not found for: " + assetPath, null, "not_found");
            }
            JObject settings = args != null ? args["settings"] as JObject : null;
            if (settings == null && args != null)
            {
                settings = args;
            }
            if (settings == null || settings.Count == 0)
            {
                return ToolResult.Error("Missing required argument: settings", null, "invalid_params");
            }
            var applied = new JArray();
            foreach (JProperty property in settings.Properties())
            {
                if (property.Name == "action" || property.Name == "path")
                {
                    continue;
                }
                string error = ApplyImporterSetting(importer, property.Name, property.Value);
                if (error != null)
                {
                    return ToolResult.Error(error, new JObject { ["setting"] = property.Name }, "invalid_property");
                }
                applied.Add(property.Name);
            }
            importer.SaveAndReimport();
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            JObject data = texture != null ? BuildTextureInfo(assetPath, texture) : new JObject { ["path"] = assetPath };
            data["appliedSettings"] = applied;
            return ToolResult.Success("Texture import settings updated", data);
        }

        private static string ApplyImporterSetting(TextureImporter importer, string name, JToken value)
        {
            try
            {
                switch (name.ToLowerInvariant())
                {
                    case "texturetype":
                        {
                            TextureImporterType type;
                            if (!Enum.TryParse(value.Value<string>(), true, out type))
                            {
                                return "Invalid textureType: " + value;
                            }
                            importer.textureType = type;
                            return null;
                        }
                    case "srgbtexture":
                        importer.sRGBTexture = value.Value<bool>();
                        return null;
                    case "mipmapenabled":
                        importer.mipmapEnabled = value.Value<bool>();
                        return null;
                    case "isreadable":
                        importer.isReadable = value.Value<bool>();
                        return null;
                    case "maxtexturesize":
                        importer.maxTextureSize = value.Value<int>();
                        return null;
                    case "alphaisstransparency":
                    case "alphaisTransparency":
                        importer.alphaIsTransparency = value.Value<bool>();
                        return null;
                    case "filtermode":
                        {
                            FilterMode mode;
                            if (!Enum.TryParse(value.Value<string>(), true, out mode))
                            {
                                return "Invalid filterMode: " + value;
                            }
                            importer.filterMode = mode;
                            return null;
                        }
                    case "wrapmode":
                        {
                            TextureWrapMode mode;
                            if (!Enum.TryParse(value.Value<string>(), true, out mode))
                            {
                                return "Invalid wrapMode: " + value;
                            }
                            importer.wrapMode = mode;
                            return null;
                        }
                    case "texturecompression":
                        {
                            TextureImporterCompression compression;
                            if (!Enum.TryParse(value.Value<string>(), true, out compression))
                            {
                                return "Invalid textureCompression: " + value;
                            }
                            importer.textureCompression = compression;
                            return null;
                        }
                    case "anisolevel":
                        importer.anisoLevel = value.Value<int>();
                        return null;
                    case "npotscale":
                        {
                            TextureImporterNPOTScale scale;
                            if (!Enum.TryParse(value.Value<string>(), true, out scale))
                            {
                                return "Invalid npotScale: " + value;
                            }
                            importer.npotScale = scale;
                            return null;
                        }
                    default:
                        return "Unknown texture importer setting: " + name;
                }
            }
            catch (Exception ex)
            {
                return "Failed to set " + name + ": " + ex.Message;
            }
        }

        private static JObject TextureList(JObject args)
        {
            string folder = ToolArgs.GetString(args, "folder", "Assets");
            string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets" : folder);
            if (normalizedFolder == null || !AssetDatabase.IsValidFolder(normalizedFolder))
            {
                return ToolResult.Error("Folder not found: " + folder, null, "not_found");
            }
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { normalizedFolder });
            List<string> paths = guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                var info = new FileInfo(ToolHelpers.AssetPathToFullPath(paths[i]));
                items.Add(new JObject
                {
                    ["path"] = paths[i],
                    ["name"] = Path.GetFileName(paths[i]),
                    ["guid"] = AssetDatabase.AssetPathToGUID(paths[i]),
                    ["bytes"] = info.Exists ? info.Length : 0
                });
            }
            return ToolResult.Success("Found " + paths.Count + " texture(s)", new JObject
            {
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["textures"] = items
            });
        }

        [McpTool("manage_vfx", Description = "Create and control ParticleSystem, TrailRenderer, LineRenderer and VisualEffect effects on GameObjects.", Groups = new[] { "vfx" })]
        public static JObject manage_vfx(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create":
                    return VfxCreate(args);
                case "create_trail":
                    return VfxCreateTrail(args);
                case "create_line":
                    return VfxCreateLine(args);
                case "create_visual_effect":
                    return VfxCreateVisualEffect(args);
                case "capabilities":
                    return VfxCapabilities();
                case "get":
                    return VfxGet(args);
                case "set":
                    return VfxSet(args);
                case "play":
                    return VfxControl(args, "play");
                case "pause":
                    return VfxControl(args, "pause");
                case "stop":
                    return VfxControl(args, "stop");
                default:
                    return ToolResult.Error("Unknown action for manage_vfx: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_vfx_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create and control ParticleSystem, TrailRenderer, LineRenderer and VisualEffect effects.",
                new[] { "create", "create_trail", "create_line", "create_visual_effect", "capabilities", "get", "set", "play", "pause", "stop" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Effect settings: particle: duration, loop, playOnAwake, simulationSpace, startSpeed, startLifetime, startSize, startColor, maxParticles, gravityModifier, emissionRate, emissionEnabled, shapeType, shapeRadius; trail: time, startWidth, endWidth, startColor, endColor, minVertexDistance; line: positions [[x,y,z],...], loop, useWorldSpace, alignment, startWidth, endWidth")),
                ToolSchemaBuilder.Prop("withChildren", ToolSchemaBuilder.Boolean("Include child particle systems for play/pause/stop (default true)")));
        }

        private static JObject VfxCreate(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            ParticleSystem existing = go.GetComponent<ParticleSystem>();
            ParticleSystem ps = existing;
            if (ps == null)
            {
                ps = Undo.AddComponent<ParticleSystem>(go);
            }
            if (ps == null)
            {
                ps = go.AddComponent<ParticleSystem>();
            }
            if (ps == null)
            {
                return ToolResult.Error("Failed to add ParticleSystem to " + go.name, null, "exception");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null)
            {
                string setError = ApplyParticleProperties(ps, properties);
                if (setError != null)
                {
                    return ToolResult.Error(setError, null, "invalid_property");
                }
            }
            if (existing == null)
            {
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success(existing != null ? "ParticleSystem updated" : "ParticleSystem created", ParticleInfo(ps));
        }

        private static JObject VfxCreateTrail(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            TrailRenderer existing = go.GetComponent<TrailRenderer>();
            TrailRenderer trail = existing;
            if (trail == null)
            {
                trail = Undo.AddComponent<TrailRenderer>(go);
            }
            if (trail == null)
            {
                trail = go.AddComponent<TrailRenderer>();
            }
            if (trail == null)
            {
                return ToolResult.Error("Failed to add TrailRenderer to " + go.name, null, "exception");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null)
            {
                string setError = ApplyTrailProperties(trail, properties);
                if (setError != null)
                {
                    return ToolResult.Error(setError, null, "invalid_property");
                }
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success(existing != null ? "TrailRenderer updated" : "TrailRenderer created", TrailInfo(trail));
        }

        private static JObject VfxCreateLine(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            LineRenderer existing = go.GetComponent<LineRenderer>();
            LineRenderer line = existing;
            if (line == null)
            {
                line = Undo.AddComponent<LineRenderer>(go);
            }
            if (line == null)
            {
                line = go.AddComponent<LineRenderer>();
            }
            if (line == null)
            {
                return ToolResult.Error("Failed to add LineRenderer to " + go.name, null, "exception");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null)
            {
                string setError = ApplyLineProperties(line, properties);
                if (setError != null)
                {
                    return ToolResult.Error(setError, null, "invalid_property");
                }
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success(existing != null ? "LineRenderer updated" : "LineRenderer created", LineInfo(line));
        }

        private static JObject VfxCreateVisualEffect(JObject args)
        {
            Type vfxType = FindVfxType();
            if (vfxType == null)
            {
                return ToolResult.Error("VisualEffect is not available in this project (install com.unity.visualeffectgraph)", new JObject
                {
                    ["available"] = false,
                    ["package"] = "com.unity.visualeffectgraph"
                }, "visual_effect_unavailable");
            }
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            Component existing = go.GetComponent(vfxType);
            Component component = existing;
            if (component == null)
            {
                component = Undo.AddComponent(go, vfxType);
            }
            if (component == null)
            {
                component = go.AddComponent(vfxType);
            }
            if (component == null)
            {
                return ToolResult.Error("Failed to add VisualEffect to " + go.name, null, "exception");
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success(existing != null ? "VisualEffect already present" : "VisualEffect created", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["type"] = vfxType.FullName,
                ["added"] = existing == null
            });
        }

        private static JObject VfxCapabilities()
        {
            Type vfxType = FindVfxType();
            return ToolResult.Success("VFX capabilities", new JObject
            {
                ["particleSystem"] = true,
                ["trailRenderer"] = true,
                ["lineRenderer"] = true,
                ["visualEffect"] = vfxType != null,
                ["visualEffectType"] = vfxType != null ? vfxType.FullName : null,
                ["visualEffectPackage"] = "com.unity.visualeffectgraph"
            });
        }

        private static Type FindVfxType()
        {
            System.Reflection.Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type type = assemblies[i].GetType("UnityEngine.VFX.VisualEffect", false);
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

        private static JObject VfxGet(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            return ToolResult.Success("VFX info", VfxInfo(go));
        }

        private static JObject VfxInfo(GameObject go)
        {
            var data = new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go)
            };
            ParticleSystem ps = go.GetComponent<ParticleSystem>();
            if (ps != null)
            {
                data["particleSystem"] = ParticleInfo(ps);
            }
            TrailRenderer trail = go.GetComponent<TrailRenderer>();
            if (trail != null)
            {
                data["trailRenderer"] = TrailInfo(trail);
            }
            LineRenderer line = go.GetComponent<LineRenderer>();
            if (line != null)
            {
                data["lineRenderer"] = LineInfo(line);
            }
            if (ps == null && trail == null && line == null)
            {
                data["hasEffect"] = false;
            }
            else
            {
                data["hasEffect"] = true;
            }
            return data;
        }

        private static JObject LineInfo(LineRenderer line)
        {
            var positions = new JArray();
            for (int i = 0; i < line.positionCount && i < 100; i++)
            {
                Vector3 p = line.GetPosition(i);
                positions.Add(new JArray(p.x, p.y, p.z));
            }
            return new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(line.transform),
                ["enabled"] = line.enabled,
                ["positionCount"] = line.positionCount,
                ["positions"] = positions,
                ["loop"] = line.loop,
                ["useWorldSpace"] = line.useWorldSpace,
                ["startWidth"] = line.startWidth,
                ["endWidth"] = line.endWidth,
                ["widthMultiplier"] = line.widthMultiplier,
                ["alignment"] = line.alignment.ToString(),
                ["startColor"] = ToolHelpers.ToColorToken(line.startColor),
                ["endColor"] = ToolHelpers.ToColorToken(line.endColor)
            };
        }

        private static JObject ParticleInfo(ParticleSystem ps)
        {
            ParticleSystem.MainModule main = ps.main;
            ParticleSystem.EmissionModule emission = ps.emission;
            ParticleSystem.ShapeModule shape = ps.shape;
            return new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(ps.transform),
                ["isPlaying"] = ps.isPlaying,
                ["isPaused"] = ps.isPaused,
                ["isStopped"] = ps.isStopped,
                ["isEmitting"] = ps.isEmitting,
                ["particleCount"] = ps.particleCount,
                ["duration"] = main.duration,
                ["loop"] = main.loop,
                ["playOnAwake"] = main.playOnAwake,
                ["simulationSpace"] = main.simulationSpace.ToString(),
                ["maxParticles"] = main.maxParticles,
                ["startSpeed"] = CurveInfo(main.startSpeed),
                ["startLifetime"] = CurveInfo(main.startLifetime),
                ["startSize"] = CurveInfo(main.startSize),
                ["startColor"] = ColorInfo(main.startColor),
                ["gravityModifier"] = CurveInfo(main.gravityModifier),
                ["emissionEnabled"] = emission.enabled,
                ["emissionRate"] = CurveInfo(emission.rateOverTime),
                ["emissionRateOverDistance"] = CurveInfo(emission.rateOverDistance),
                ["shapeEnabled"] = shape.enabled,
                ["shapeType"] = shape.shapeType.ToString(),
                ["shapeRadius"] = shape.radius
            };
        }

        private static JToken CurveInfo(ParticleSystem.MinMaxCurve curve)
        {
            if (curve.mode == ParticleSystemCurveMode.TwoConstants)
            {
                return new JObject
                {
                    ["mode"] = curve.mode.ToString(),
                    ["min"] = curve.constantMin,
                    ["max"] = curve.constantMax
                };
            }
            if (curve.mode == ParticleSystemCurveMode.Constant)
            {
                return new JValue(curve.constant);
            }
            return new JObject
            {
                ["mode"] = curve.mode.ToString(),
                ["multiplier"] = curve.curveMultiplier
            };
        }

        private static JToken ColorInfo(ParticleSystem.MinMaxGradient gradient)
        {
            if (gradient.mode == ParticleSystemGradientMode.TwoColors)
            {
                return new JObject
                {
                    ["mode"] = gradient.mode.ToString(),
                    ["min"] = ToolHelpers.ToColorToken(gradient.colorMin),
                    ["max"] = ToolHelpers.ToColorToken(gradient.colorMax)
                };
            }
            return ToolHelpers.ToColorToken(gradient.color);
        }

        private static JObject TrailInfo(TrailRenderer trail)
        {
            return new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(trail.transform),
                ["enabled"] = trail.enabled,
                ["emitting"] = trail.emitting,
                ["time"] = trail.time,
                ["startWidth"] = trail.startWidth,
                ["endWidth"] = trail.endWidth,
                ["widthMultiplier"] = trail.widthMultiplier,
                ["minVertexDistance"] = trail.minVertexDistance,
                ["autodestruct"] = trail.autodestruct,
                ["alignment"] = trail.alignment.ToString(),
                ["startColor"] = ToolHelpers.ToColorToken(trail.startColor),
                ["endColor"] = ToolHelpers.ToColorToken(trail.endColor)
            };
        }

        private static JObject VfxSet(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties == null || properties.Count == 0)
            {
                return ToolResult.Error("Missing required argument: properties (non-empty object)", null, "invalid_params");
            }
            ParticleSystem ps = go.GetComponent<ParticleSystem>();
            TrailRenderer trail = go.GetComponent<TrailRenderer>();
            LineRenderer line = go.GetComponent<LineRenderer>();
            if (ps == null && trail == null && line == null)
            {
                return ToolResult.Error("GameObject has no ParticleSystem, TrailRenderer or LineRenderer: " + go.name, null, "not_found");
            }
            JObject particleProps = new JObject();
            JObject trailProps = new JObject();
            JObject lineProps = new JObject();
            foreach (JProperty property in properties.Properties())
            {
                if (trail != null && IsTrailProperty(property.Name))
                {
                    trailProps[property.Name] = property.Value;
                }
                else if (line != null && IsLineProperty(property.Name))
                {
                    lineProps[property.Name] = property.Value;
                }
                else
                {
                    particleProps[property.Name] = property.Value;
                }
            }
            if (particleProps.Count > 0)
            {
                if (ps == null)
                {
                    return ToolResult.Error("GameObject has no ParticleSystem for properties: " + string.Join(", ", particleProps.Properties().Select(p => p.Name)), null, "not_found");
                }
                string psError = ApplyParticleProperties(ps, particleProps);
                if (psError != null)
                {
                    return ToolResult.Error(psError, null, "invalid_property");
                }
                EditorUtility.SetDirty(ps);
            }
            if (trailProps.Count > 0)
            {
                string trailError = ApplyTrailProperties(trail, trailProps);
                if (trailError != null)
                {
                    return ToolResult.Error(trailError, null, "invalid_property");
                }
                EditorUtility.SetDirty(trail);
            }
            if (lineProps.Count > 0)
            {
                string lineError = ApplyLineProperties(line, lineProps);
                if (lineError != null)
                {
                    return ToolResult.Error(lineError, null, "invalid_property");
                }
                EditorUtility.SetDirty(line);
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("VFX updated", VfxInfo(go));
        }

        private static bool IsTrailProperty(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "time":
                case "startwidth":
                case "endwidth":
                case "widthmultiplier":
                case "minvertexdistance":
                case "autodestruct":
                case "emitting":
                case "startcolor":
                case "endcolor":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsLineProperty(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "positions":
                case "loop":
                case "useworldspace":
                case "alignment":
                case "startwidth":
                case "endwidth":
                case "widthmultiplier":
                case "startcolor":
                case "endcolor":
                    return true;
                default:
                    return false;
            }
        }

        private static string ApplyLineProperties(LineRenderer line, JObject properties)
        {
            foreach (JProperty property in properties.Properties())
            {
                try
                {
                    switch (property.Name.ToLowerInvariant())
                    {
                        case "positions":
                            {
                                JArray array = property.Value as JArray;
                                if (array == null)
                                {
                                    return "positions must be an array of [x,y,z] or {x,y,z}";
                                }
                                var points = new List<Vector3>(array.Count);
                                for (int i = 0; i < array.Count; i++)
                                {
                                    Vector3 point;
                                    if (!TryVector3(array[i], out point))
                                    {
                                        return "Invalid position at index " + i;
                                    }
                                    points.Add(point);
                                }
                                line.positionCount = points.Count;
                                line.SetPositions(points.ToArray());
                                break;
                            }
                        case "loop":
                            line.loop = property.Value.Value<bool>();
                            break;
                        case "useworldspace":
                            line.useWorldSpace = property.Value.Value<bool>();
                            break;
                        case "alignment":
                            {
                                LineAlignment alignment;
                                if (!Enum.TryParse(property.Value.Value<string>(), true, out alignment))
                                {
                                    return "Invalid alignment: " + property.Value;
                                }
                                line.alignment = alignment;
                                break;
                            }
                        case "startwidth":
                            line.startWidth = property.Value.Value<float>();
                            break;
                        case "endwidth":
                            line.endWidth = property.Value.Value<float>();
                            break;
                        case "widthmultiplier":
                            line.widthMultiplier = property.Value.Value<float>();
                            break;
                        case "startcolor":
                            {
                                Color color;
                                if (!ToolHelpers.TryColor(property.Value, out color))
                                {
                                    return "Invalid startColor";
                                }
                                line.startColor = color;
                                break;
                            }
                        case "endcolor":
                            {
                                Color color;
                                if (!ToolHelpers.TryColor(property.Value, out color))
                                {
                                    return "Invalid endColor";
                                }
                                line.endColor = color;
                                break;
                            }
                        default:
                            return "Unknown line property: " + property.Name;
                    }
                }
                catch (Exception ex)
                {
                    return "Failed to set " + property.Name + ": " + ex.Message;
                }
            }
            return null;
        }

        private static bool TryVector3(JToken token, out Vector3 value)
        {
            value = Vector3.zero;
            if (token == null)
            {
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

        private static string ApplyParticleProperties(ParticleSystem ps, JObject properties)
        {
            ParticleSystem.MainModule main = ps.main;
            ParticleSystem.EmissionModule emission = ps.emission;
            ParticleSystem.ShapeModule shape = ps.shape;
            foreach (JProperty property in properties.Properties())
            {
                string key = property.Name.ToLowerInvariant();
                JToken value = property.Value;
                try
                {
                    bool handled = true;
                    switch (key)
                    {
                        case "duration":
                            main.duration = value.Value<float>();
                            break;
                        case "loop":
                            main.loop = value.Value<bool>();
                            break;
                        case "playonawake":
                            main.playOnAwake = value.Value<bool>();
                            break;
                        case "simulationspace":
                            {
                                ParticleSystemSimulationSpace space;
                                if (!Enum.TryParse(value.Value<string>(), true, out space))
                                {
                                    return "Invalid simulationSpace: " + value;
                                }
                                main.simulationSpace = space;
                                break;
                            }
                        case "maxparticles":
                            main.maxParticles = value.Value<int>();
                            break;
                        case "startspeed":
                            {
                                ParticleSystem.MinMaxCurve curve;
                                string error = ParseCurve(value, out curve);
                                if (error != null)
                                {
                                    return "startSpeed: " + error;
                                }
                                main.startSpeed = curve;
                                break;
                            }
                        case "startlifetime":
                            {
                                ParticleSystem.MinMaxCurve curve;
                                string error = ParseCurve(value, out curve);
                                if (error != null)
                                {
                                    return "startLifetime: " + error;
                                }
                                main.startLifetime = curve;
                                break;
                            }
                        case "startsize":
                            {
                                ParticleSystem.MinMaxCurve curve;
                                string error = ParseCurve(value, out curve);
                                if (error != null)
                                {
                                    return "startSize: " + error;
                                }
                                main.startSize = curve;
                                break;
                            }
                        case "gravitymodifier":
                            {
                                ParticleSystem.MinMaxCurve curve;
                                string error = ParseCurve(value, out curve);
                                if (error != null)
                                {
                                    return "gravityModifier: " + error;
                                }
                                main.gravityModifier = curve;
                                break;
                            }
                        case "startcolor":
                            {
                                ParticleSystem.MinMaxGradient gradient;
                                string error = ParseGradient(value, out gradient);
                                if (error != null)
                                {
                                    return "startColor: " + error;
                                }
                                main.startColor = gradient;
                                break;
                            }
                        case "emissionenabled":
                            emission.enabled = value.Value<bool>();
                            break;
                        case "emissionrate":
                            {
                                ParticleSystem.MinMaxCurve curve;
                                string error = ParseCurve(value, out curve);
                                if (error != null)
                                {
                                    return "emissionRate: " + error;
                                }
                                emission.rateOverTime = curve;
                                break;
                            }
                        case "shapetype":
                            {
                                ParticleSystemShapeType shapeType;
                                if (!Enum.TryParse(value.Value<string>(), true, out shapeType))
                                {
                                    return "Invalid shapeType: " + value;
                                }
                                shape.shapeType = shapeType;
                                break;
                            }
                        case "shaperadius":
                            shape.radius = value.Value<float>();
                            break;
                        case "shapeenabled":
                            shape.enabled = value.Value<bool>();
                            break;
                        default:
                            handled = false;
                            break;
                    }
                    if (!handled)
                    {
                        return "Unknown particle property: " + property.Name;
                    }
                }
                catch (Exception ex)
                {
                    return "Failed to set " + property.Name + ": " + ex.Message;
                }
            }
            return null;
        }

        private static string ParseCurve(JToken value, out ParticleSystem.MinMaxCurve curve)
        {
            curve = new ParticleSystem.MinMaxCurve(1f);
            if (value.Type == JTokenType.Float || value.Type == JTokenType.Integer)
            {
                curve = new ParticleSystem.MinMaxCurve(value.Value<float>());
                return null;
            }
            if (value.Type == JTokenType.Array)
            {
                JArray array = (JArray)value;
                if (array.Count >= 2)
                {
                    curve = new ParticleSystem.MinMaxCurve(array[0].Value<float>(), array[1].Value<float>());
                    return null;
                }
                return "array must contain [min, max]";
            }
            if (value.Type == JTokenType.Object)
            {
                JObject obj = (JObject)value;
                if (obj["min"] != null && obj["max"] != null)
                {
                    curve = new ParticleSystem.MinMaxCurve(obj["min"].Value<float>(), obj["max"].Value<float>());
                    return null;
                }
                if (obj["constant"] != null)
                {
                    curve = new ParticleSystem.MinMaxCurve(obj["constant"].Value<float>());
                    return null;
                }
                return "expected {min, max} or a number";
            }
            return "expected a number, [min, max] or {min, max}";
        }

        private static string ParseGradient(JToken value, out ParticleSystem.MinMaxGradient gradient)
        {
            gradient = new ParticleSystem.MinMaxGradient(Color.white);
            Color color;
            if (value.Type == JTokenType.Object && ((JObject)value)["min"] != null && ((JObject)value)["max"] != null)
            {
                Color minColor, maxColor;
                if (!ToolHelpers.TryColor(value["min"], out minColor) || !ToolHelpers.TryColor(value["max"], out maxColor))
                {
                    return "expected min/max colors";
                }
                gradient = new ParticleSystem.MinMaxGradient(minColor, maxColor);
                return null;
            }
            if (!ToolHelpers.TryColor(value, out color))
            {
                return "invalid color value";
            }
            gradient = new ParticleSystem.MinMaxGradient(color);
            return null;
        }

        private static string ApplyTrailProperties(TrailRenderer trail, JObject properties)
        {
            foreach (JProperty property in properties.Properties())
            {
                try
                {
                    switch (property.Name.ToLowerInvariant())
                    {
                        case "time":
                            trail.time = property.Value.Value<float>();
                            break;
                        case "startwidth":
                            trail.startWidth = property.Value.Value<float>();
                            break;
                        case "endwidth":
                            trail.endWidth = property.Value.Value<float>();
                            break;
                        case "widthmultiplier":
                            trail.widthMultiplier = property.Value.Value<float>();
                            break;
                        case "minvertexdistance":
                            trail.minVertexDistance = property.Value.Value<float>();
                            break;
                        case "autodestruct":
                            trail.autodestruct = property.Value.Value<bool>();
                            break;
                        case "emitting":
                            trail.emitting = property.Value.Value<bool>();
                            break;
                        case "startcolor":
                            {
                                Color color;
                                if (!ToolHelpers.TryColor(property.Value, out color))
                                {
                                    return "Invalid startColor";
                                }
                                trail.startColor = color;
                                break;
                            }
                        case "endcolor":
                            {
                                Color color;
                                if (!ToolHelpers.TryColor(property.Value, out color))
                                {
                                    return "Invalid endColor";
                                }
                                trail.endColor = color;
                                break;
                            }
                        default:
                            return "Unknown trail property: " + property.Name;
                    }
                }
                catch (Exception ex)
                {
                    return "Failed to set " + property.Name + ": " + ex.Message;
                }
            }
            return null;
        }

        private static JObject VfxControl(JObject args, string command)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            bool withChildren = ToolArgs.GetBool(args, "withChildren", true);
            ParticleSystem[] systems = withChildren ? go.GetComponentsInChildren<ParticleSystem>(true) : new[] { go.GetComponent<ParticleSystem>() }.Where(p => p != null).ToArray();
            if (systems.Length == 0)
            {
                return ToolResult.Error("No ParticleSystem found on '" + go.name + "'" + (withChildren ? " or its children" : string.Empty), null, "not_found");
            }
            for (int i = 0; i < systems.Length; i++)
            {
                switch (command)
                {
                    case "play":
                        systems[i].Play(withChildren);
                        break;
                    case "pause":
                        systems[i].Pause(withChildren);
                        break;
                    case "stop":
                        systems[i].Stop(withChildren, ParticleSystemStopBehavior.StopEmittingAndClear);
                        break;
                }
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("ParticleSystem " + command + " executed on " + systems.Length + " system(s)", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["command"] = command,
                ["systemCount"] = systems.Length,
                ["isPlaying"] = systems[0].isPlaying,
                ["isPaused"] = systems[0].isPaused
            });
        }
    }
}
