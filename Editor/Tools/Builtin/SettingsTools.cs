using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor
{
    public static class SettingsTools
    {
        private static bool TryGetStaticProperty(Type type, string name, out PropertyInfo property)
        {
            property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            return property != null;
        }

        private static JToken ReadGraphicsStatic(string name)
        {
            PropertyInfo property;
            if (!TryGetStaticProperty(typeof(GraphicsSettings), name, out property))
            {
                return JValue.CreateNull();
            }
            try
            {
                return ToToken(property.GetValue(null, null));
            }
            catch
            {
                return JValue.CreateNull();
            }
        }

        private static bool WriteGraphicsStatic(string name, object value)
        {
            PropertyInfo property;
            if (!TryGetStaticProperty(typeof(GraphicsSettings), name, out property) || !property.CanWrite)
            {
                return false;
            }
            try
            {
                property.SetValue(null, value, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static JToken ToToken(object value)
        {
            if (value == null)
            {
                return JValue.CreateNull();
            }
            if (value is UnityEngine.Object)
            {
                UnityEngine.Object obj = (UnityEngine.Object)value;
                return new JObject
                {
                    ["name"] = obj.name,
                    ["assetPath"] = AssetDatabase.GetAssetPath(obj),
                    ["type"] = obj.GetType().Name
                };
            }
            if (value is bool)
            {
                return new JValue((bool)value);
            }
            if (value is int)
            {
                return new JValue((int)value);
            }
            if (value is float)
            {
                return new JValue((float)value);
            }
            if (value is string)
            {
                return new JValue((string)value);
            }
            return new JValue(value.ToString());
        }

        private static JToken PipelineToken(object pipeline)
        {
            if (pipeline == null)
            {
                return JValue.CreateNull();
            }
            UnityEngine.Object obj = pipeline as UnityEngine.Object;
            if (obj == null)
            {
                return new JValue(pipeline.ToString());
            }
            return new JObject
            {
                ["name"] = obj.name,
                ["assetPath"] = AssetDatabase.GetAssetPath(obj),
                ["type"] = obj.GetType().Name
            };
        }

        [McpTool("manage_graphics", Description = "Read and modify GraphicsSettings, QualitySettings and RenderSettings.", Groups = new[] { "render" })]
        public static JObject manage_graphics(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_settings":
                case "":
                    return GetGraphicsSettings();
                case "set_settings":
                    return SetGraphicsSettings(args);
                case "get_quality":
                    return GetQuality(args);
                case "set_quality":
                    return SetQuality(args);
                case "get_lighting":
                    return GetLighting();
                case "set_lighting":
                    return SetLighting(args);
                default:
                    return ToolResult.Error("Unknown action for manage_graphics: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_graphics_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Read and modify graphics, quality and lighting settings.",
                new[] { "get_settings", "set_settings", "get_quality", "set_quality", "get_lighting", "set_lighting" },
                ToolSchemaBuilder.Prop("renderPipelineAsset", ToolSchemaBuilder.String("RenderPipelineAsset asset path (empty string clears)")),
                ToolSchemaBuilder.Prop("lightsUseLinearIntensity", ToolSchemaBuilder.Boolean("GraphicsSettings.lightsUseLinearIntensity")),
                ToolSchemaBuilder.Prop("lightsUseColorTemperature", ToolSchemaBuilder.Boolean("GraphicsSettings.lightsUseColorTemperature")),
                ToolSchemaBuilder.Prop("transparencySortMode", ToolSchemaBuilder.String("TransparencySortMode name")),
                ToolSchemaBuilder.Prop("level", ToolSchemaBuilder.Integer("Quality level index")),
                ToolSchemaBuilder.Prop("qualityName", ToolSchemaBuilder.String("Quality level name")),
                ToolSchemaBuilder.Prop("vSyncCount", ToolSchemaBuilder.Integer("QualitySettings.vSyncCount")),
                ToolSchemaBuilder.Prop("antiAliasing", ToolSchemaBuilder.Integer("QualitySettings.antiAliasing")),
                ToolSchemaBuilder.Prop("anisotropicFiltering", ToolSchemaBuilder.String("AnisotropicFiltering name")),
                ToolSchemaBuilder.Prop("textureQuality", ToolSchemaBuilder.Integer("QualitySettings.textureQuality (0-3)")),
                ToolSchemaBuilder.Prop("shadows", ToolSchemaBuilder.String("ShadowQuality name")),
                ToolSchemaBuilder.Prop("shadowResolution", ToolSchemaBuilder.String("ShadowResolution name")),
                ToolSchemaBuilder.Prop("shadowDistance", ToolSchemaBuilder.Number("QualitySettings.shadowDistance")),
                ToolSchemaBuilder.Prop("pixelLightCount", ToolSchemaBuilder.Integer("QualitySettings.pixelLightCount")),
                ToolSchemaBuilder.Prop("lodBias", ToolSchemaBuilder.Number("QualitySettings.lodBias")),
                ToolSchemaBuilder.Prop("maximumLODLevel", ToolSchemaBuilder.Integer("QualitySettings.maximumLODLevel")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Lighting or quality property map")),
                ToolSchemaBuilder.Prop("ambientLight", ToolSchemaBuilder.String("RenderSettings.ambientLight color")),
                ToolSchemaBuilder.Prop("ambientIntensity", ToolSchemaBuilder.Number("RenderSettings.ambientIntensity")),
                ToolSchemaBuilder.Prop("fog", ToolSchemaBuilder.Boolean("RenderSettings.fog")),
                ToolSchemaBuilder.Prop("fogColor", ToolSchemaBuilder.String("RenderSettings.fogColor")),
                ToolSchemaBuilder.Prop("fogMode", ToolSchemaBuilder.String("FogMode name")),
                ToolSchemaBuilder.Prop("fogDensity", ToolSchemaBuilder.Number("RenderSettings.fogDensity")),
                ToolSchemaBuilder.Prop("skybox", ToolSchemaBuilder.String("Skybox material asset path (empty clears)")),
                ToolSchemaBuilder.Prop("reflectionIntensity", ToolSchemaBuilder.Number("RenderSettings.reflectionIntensity")));
        }

        private static JObject GetGraphicsSettings()
        {
            object defaultPipeline = null;
            PropertyInfo pipelineProperty;
            if (TryGetStaticProperty(typeof(GraphicsSettings), "defaultRenderPipeline", out pipelineProperty))
            {
                try
                {
                    defaultPipeline = pipelineProperty.GetValue(null, null);
                }
                catch
                {
                    defaultPipeline = null;
                }
            }
            PropertyInfo currentProperty;
            object currentPipeline = null;
            if (TryGetStaticProperty(typeof(GraphicsSettings), "currentRenderPipeline", out currentProperty))
            {
                try
                {
                    currentPipeline = currentProperty.GetValue(null, null);
                }
                catch
                {
                    currentPipeline = null;
                }
            }
            return ToolResult.Success("Graphics settings", new JObject
            {
                ["defaultRenderPipeline"] = PipelineToken(defaultPipeline),
                ["currentRenderPipeline"] = PipelineToken(currentPipeline),
                ["renderPipelineAsset"] = PipelineToken(defaultPipeline),
                ["lightsUseLinearIntensity"] = ReadGraphicsStatic("lightsUseLinearIntensity"),
                ["lightsUseColorTemperature"] = ReadGraphicsStatic("lightsUseColorTemperature"),
                ["transparencySortMode"] = ReadGraphicsStatic("transparencySortMode"),
                ["colorSpace"] = QualitySettings.activeColorSpace.ToString(),
                ["qualityLevel"] = QualitySettings.GetQualityLevel(),
                ["qualityLevelName"] = SafeQualityName(QualitySettings.GetQualityLevel()),
                ["qualityNames"] = new JArray(QualitySettings.names.Cast<object>().ToArray())
            });
        }

        private static string SafeQualityName(int level)
        {
            try
            {
                string[] names = QualitySettings.names;
                return level >= 0 && level < names.Length ? names[level] : null;
            }
            catch
            {
                return null;
            }
        }

        private static JObject SetGraphicsSettings(JObject args)
        {
            var changed = new JArray();
            if (args != null && args["renderPipelineAsset"] != null)
            {
                string path = ToolArgs.GetString(args, "renderPipelineAsset", string.Empty) ?? string.Empty;
                RenderPipelineAsset asset = null;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    string normalized = ToolHelpers.NormalizeAssetPath(path);
                    if (normalized == null)
                    {
                        return ToolResult.Error("Invalid renderPipelineAsset path", new JObject { ["path"] = path }, "invalid_path");
                    }
                    asset = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(normalized);
                    if (asset == null)
                    {
                        return ToolResult.Error("RenderPipelineAsset not found: " + normalized, new JObject { ["path"] = normalized }, "not_found");
                    }
                }
                if (!WriteGraphicsStatic("defaultRenderPipeline", asset))
                {
                    return ToolResult.Error("GraphicsSettings.defaultRenderPipeline is not writable in this Unity version", null, "not_supported");
                }
                changed.Add("renderPipelineAsset");
            }
            if (args != null && args["lightsUseLinearIntensity"] != null)
            {
                if (!WriteGraphicsStatic("lightsUseLinearIntensity", args["lightsUseLinearIntensity"].Value<bool>()))
                {
                    return ToolResult.Error("lightsUseLinearIntensity is not available", null, "not_supported");
                }
                changed.Add("lightsUseLinearIntensity");
            }
            if (args != null && args["lightsUseColorTemperature"] != null)
            {
                if (!WriteGraphicsStatic("lightsUseColorTemperature", args["lightsUseColorTemperature"].Value<bool>()))
                {
                    return ToolResult.Error("lightsUseColorTemperature is not available", null, "not_supported");
                }
                changed.Add("lightsUseColorTemperature");
            }
            if (args != null && args["transparencySortMode"] != null)
            {
                TransparencySortMode mode;
                if (!Enum.TryParse(ToolArgs.GetString(args, "transparencySortMode", null), true, out mode))
                {
                    return ToolResult.Error("Invalid transparencySortMode", null, "invalid_params");
                }
                if (!WriteGraphicsStatic("transparencySortMode", mode))
                {
                    return ToolResult.Error("transparencySortMode is not available", null, "not_supported");
                }
                changed.Add("transparencySortMode");
            }
            AssetDatabase.SaveAssets();
            JObject result = GetGraphicsSettings();
            ((JObject)result["data"])["changed"] = changed;
            result["message"] = "Graphics settings updated";
            return result;
        }

        private static int ResolveQualityLevel(JObject args, out string error)
        {
            error = null;
            string[] names = QualitySettings.names;
            string name = ToolArgs.GetString(args, "qualityName", ToolArgs.GetString(args, "name", null));
            if (!string.IsNullOrEmpty(name))
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
                error = "Quality level name not found: " + name;
                return -1;
            }
            int level = ToolArgs.GetInt(args, "level", QualitySettings.GetQualityLevel());
            if (level < 0 || level >= names.Length)
            {
                error = "Quality level out of range: " + level + " (0-" + (names.Length - 1) + ")";
                return -1;
            }
            return level;
        }

        private static JObject ReadQuality()
        {
            object pipeline = null;
            try
            {
                pipeline = QualitySettings.renderPipeline;
            }
            catch
            {
            }
            return new JObject
            {
                ["vSyncCount"] = QualitySettings.vSyncCount,
                ["antiAliasing"] = QualitySettings.antiAliasing,
                ["anisotropicFiltering"] = QualitySettings.anisotropicFiltering.ToString(),
                ["textureQuality"] = McpCompat.GetMasterTextureLimit(),
                ["shadows"] = ReadQualityPropertyText("shadows"),
                ["shadowResolution"] = ReadQualityPropertyText("shadowResolution"),
                ["shadowDistance"] = ReadQualityPropertyValue("shadowDistance"),
                ["shadowCascades"] = ReadQualityPropertyValue("shadowCascades"),
                ["pixelLightCount"] = ReadQualityPropertyValue("pixelLightCount"),
                ["realtimeReflectionProbes"] = QualitySettings.realtimeReflectionProbes,
                ["softParticles"] = ReadQualityPropertyValue("softParticles"),
                ["lodBias"] = QualitySettings.lodBias,
                ["maximumLODLevel"] = QualitySettings.maximumLODLevel,
                ["renderPipelineAsset"] = PipelineToken(pipeline),
                ["targetFrameRate"] = Application.targetFrameRate
            };
        }

        private static JObject GetQuality(JObject args)
        {
            int level = ResolveQualityLevel(args, out string error);
            if (level < 0)
            {
                return ToolResult.Error(error, null, "invalid_params");
            }
            int previous = QualitySettings.GetQualityLevel();
            bool restored = false;
            try
            {
                if (level != previous)
                {
                    QualitySettings.SetQualityLevel(level, false);
                    restored = true;
                }
                JObject data = ReadQuality();
                data["level"] = level;
                data["name"] = SafeQualityName(level);
                data["levelCount"] = QualitySettings.names.Length;
                data["switchedTemporarily"] = restored;
                return ToolResult.Success("Quality level " + level + " (" + SafeQualityName(level) + ")", data);
            }
            finally
            {
                if (restored)
                {
                    QualitySettings.SetQualityLevel(previous, false);
                }
            }
        }

        private static JObject SetQuality(JObject args)
        {
            int level = ResolveQualityLevel(args, out string error);
            if (level < 0)
            {
                return ToolResult.Error(error, null, "invalid_params");
            }
            int previous = QualitySettings.GetQualityLevel();
            bool switched = false;
            var changed = new JArray();
            try
            {
                if (level != previous)
                {
                    QualitySettings.SetQualityLevel(level, false);
                    switched = true;
                }
                if (args != null)
                {
                    if (args["vSyncCount"] != null)
                    {
                        QualitySettings.vSyncCount = args["vSyncCount"].Value<int>();
                        changed.Add("vSyncCount");
                    }
                    if (args["antiAliasing"] != null)
                    {
                        QualitySettings.antiAliasing = args["antiAliasing"].Value<int>();
                        changed.Add("antiAliasing");
                    }
                    if (args["anisotropicFiltering"] != null)
                    {
                        AnisotropicFiltering filtering;
                        if (!Enum.TryParse(ToolArgs.GetString(args, "anisotropicFiltering", null), true, out filtering))
                        {
                            return ToolResult.Error("Invalid anisotropicFiltering", null, "invalid_params");
                        }
                        QualitySettings.anisotropicFiltering = filtering;
                        changed.Add("anisotropicFiltering");
                    }
                    if (args["textureQuality"] != null)
                    {
                        int value = args["textureQuality"].Value<int>();
                        if (value < 0 || value > 3)
                        {
                            return ToolResult.Error("textureQuality must be 0-3", null, "invalid_params");
                        }
                        if (!McpCompat.SetMasterTextureLimit(value))
                        {
                            return ToolResult.Error("textureQuality is not supported on this Unity version", null, "not_supported");
                        }
                        changed.Add("textureQuality");
                    }
                    if (args["shadows"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("shadows", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("shadows is not supported on this Unity version", null, "not_supported");
                        }
                        object shadows;
                        if (!TryParseEnumValue(property.PropertyType, ToolArgs.GetString(args, "shadows", null), out shadows))
                        {
                            return ToolResult.Error("Invalid shadows quality", null, "invalid_params");
                        }
                        if (!TrySetQualityProperty(property, shadows))
                        {
                            return ToolResult.Error("Failed to set shadows quality", null, "not_supported");
                        }
                        changed.Add("shadows");
                    }
                    if (args["shadowResolution"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("shadowResolution", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("shadowResolution is not supported on this Unity version", null, "not_supported");
                        }
                        object resolution;
                        if (!TryParseEnumValue(property.PropertyType, ToolArgs.GetString(args, "shadowResolution", null), out resolution))
                        {
                            return ToolResult.Error("Invalid shadowResolution", null, "invalid_params");
                        }
                        if (!TrySetQualityProperty(property, resolution))
                        {
                            return ToolResult.Error("Failed to set shadowResolution", null, "not_supported");
                        }
                        changed.Add("shadowResolution");
                    }
                    if (args["shadowDistance"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("shadowDistance", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("shadowDistance is not supported on this Unity version", null, "not_supported");
                        }
                        if (!TrySetQualityProperty(property, args["shadowDistance"].Value<float>()))
                        {
                            return ToolResult.Error("Failed to set shadowDistance", null, "not_supported");
                        }
                        changed.Add("shadowDistance");
                    }
                    if (args["shadowCascades"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("shadowCascades", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("shadowCascades is not supported on this Unity version", null, "not_supported");
                        }
                        if (!TrySetQualityProperty(property, args["shadowCascades"].Value<int>()))
                        {
                            return ToolResult.Error("Failed to set shadowCascades", null, "not_supported");
                        }
                        changed.Add("shadowCascades");
                    }
                    if (args["pixelLightCount"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("pixelLightCount", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("pixelLightCount is not supported on this Unity version", null, "not_supported");
                        }
                        if (!TrySetQualityProperty(property, args["pixelLightCount"].Value<int>()))
                        {
                            return ToolResult.Error("Failed to set pixelLightCount", null, "not_supported");
                        }
                        changed.Add("pixelLightCount");
                    }
                    if (args["realtimeReflectionProbes"] != null)
                    {
                        QualitySettings.realtimeReflectionProbes = args["realtimeReflectionProbes"].Value<bool>();
                        changed.Add("realtimeReflectionProbes");
                    }
                    if (args["softParticles"] != null)
                    {
                        PropertyInfo property = typeof(QualitySettings).GetProperty("softParticles", BindingFlags.Public | BindingFlags.Static);
                        if (property == null || !property.CanWrite)
                        {
                            return ToolResult.Error("softParticles is not supported on this Unity version", null, "not_supported");
                        }
                        if (!TrySetQualityProperty(property, args["softParticles"].Value<bool>()))
                        {
                            return ToolResult.Error("Failed to set softParticles", null, "not_supported");
                        }
                        changed.Add("softParticles");
                    }
                    if (args["lodBias"] != null)
                    {
                        QualitySettings.lodBias = args["lodBias"].Value<float>();
                        changed.Add("lodBias");
                    }
                    if (args["maximumLODLevel"] != null)
                    {
                        QualitySettings.maximumLODLevel = args["maximumLODLevel"].Value<int>();
                        changed.Add("maximumLODLevel");
                    }
                    if (args["renderPipelineAsset"] != null)
                    {
                        string path = ToolArgs.GetString(args, "renderPipelineAsset", string.Empty) ?? string.Empty;
                        RenderPipelineAsset asset = null;
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            string normalized = ToolHelpers.NormalizeAssetPath(path);
                            asset = normalized != null ? AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(normalized) : null;
                            if (asset == null)
                            {
                                return ToolResult.Error("RenderPipelineAsset not found: " + path, new JObject { ["path"] = path }, "not_found");
                            }
                        }
                        QualitySettings.renderPipeline = asset;
                        changed.Add("renderPipelineAsset");
                    }
                }
                JObject data = ReadQuality();
                data["level"] = level;
                data["name"] = SafeQualityName(level);
                data["switchedTemporarily"] = switched;
                data["changed"] = changed;
                return ToolResult.Success("Quality level updated", data);
            }
            finally
            {
                if (switched)
                {
                    QualitySettings.SetQualityLevel(previous, false);
                }
            }
        }

        private static JObject GetLighting()
        {
            Material skybox = RenderSettings.skybox;
            return ToolResult.Success("Lighting settings", new JObject
            {
                ["ambientMode"] = RenderSettings.ambientMode.ToString(),
                ["ambientLight"] = ToolHelpers.ToColorToken(RenderSettings.ambientLight),
                ["ambientSkyColor"] = ToolHelpers.ToColorToken(RenderSettings.ambientSkyColor),
                ["ambientEquatorColor"] = ToolHelpers.ToColorToken(RenderSettings.ambientEquatorColor),
                ["ambientGroundColor"] = ToolHelpers.ToColorToken(RenderSettings.ambientGroundColor),
                ["ambientIntensity"] = RenderSettings.ambientIntensity,
                ["skybox"] = skybox != null ? AssetDatabase.GetAssetPath(skybox) : null,
                ["sun"] = RenderSettings.sun != null ? ToolHelpers.GetTransformPath(RenderSettings.sun.transform) : null,
                ["fog"] = RenderSettings.fog,
                ["fogColor"] = ToolHelpers.ToColorToken(RenderSettings.fogColor),
                ["fogMode"] = RenderSettings.fogMode.ToString(),
                ["fogDensity"] = RenderSettings.fogDensity,
                ["fogStartDistance"] = RenderSettings.fogStartDistance,
                ["fogEndDistance"] = RenderSettings.fogEndDistance,
                ["reflectionIntensity"] = RenderSettings.reflectionIntensity,
                ["reflectionBounces"] = RenderSettings.reflectionBounces,
                ["defaultReflectionMode"] = RenderSettings.defaultReflectionMode.ToString(),
                ["haloStrength"] = RenderSettings.haloStrength,
                ["flareStrength"] = RenderSettings.flareStrength,
                ["flareFadeSpeed"] = RenderSettings.flareFadeSpeed
            });
        }

        private static JObject SetLighting(JObject args)
        {
            var changed = new JArray();
            Action<string> mark = delegate(string name) { changed.Add(name); };
            if (args != null)
            {
                if (args["ambientMode"] != null)
                {
                    AmbientMode mode;
                    if (!Enum.TryParse(ToolArgs.GetString(args, "ambientMode", null), true, out mode))
                    {
                        return ToolResult.Error("Invalid ambientMode", null, "invalid_params");
                    }
                    RenderSettings.ambientMode = mode;
                    mark("ambientMode");
                }
                if (args["ambientLight"] != null)
                {
                    Color color;
                    if (!ToolHelpers.TryColor(args["ambientLight"], out color))
                    {
                        return ToolResult.Error("Invalid ambientLight", null, "invalid_params");
                    }
                    RenderSettings.ambientLight = color;
                    mark("ambientLight");
                }
                if (args["ambientSkyColor"] != null)
                {
                    Color color;
                    if (!ToolHelpers.TryColor(args["ambientSkyColor"], out color))
                    {
                        return ToolResult.Error("Invalid ambientSkyColor", null, "invalid_params");
                    }
                    RenderSettings.ambientSkyColor = color;
                    mark("ambientSkyColor");
                }
                if (args["ambientEquatorColor"] != null)
                {
                    Color color;
                    if (!ToolHelpers.TryColor(args["ambientEquatorColor"], out color))
                    {
                        return ToolResult.Error("Invalid ambientEquatorColor", null, "invalid_params");
                    }
                    RenderSettings.ambientEquatorColor = color;
                    mark("ambientEquatorColor");
                }
                if (args["ambientGroundColor"] != null)
                {
                    Color color;
                    if (!ToolHelpers.TryColor(args["ambientGroundColor"], out color))
                    {
                        return ToolResult.Error("Invalid ambientGroundColor", null, "invalid_params");
                    }
                    RenderSettings.ambientGroundColor = color;
                    mark("ambientGroundColor");
                }
                if (args["ambientIntensity"] != null)
                {
                    RenderSettings.ambientIntensity = args["ambientIntensity"].Value<float>();
                    mark("ambientIntensity");
                }
                if (args["skybox"] != null)
                {
                    string path = ToolArgs.GetString(args, "skybox", string.Empty) ?? string.Empty;
                    Material material = null;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        string normalized = ToolHelpers.NormalizeAssetPath(path);
                        material = normalized != null ? AssetDatabase.LoadAssetAtPath<Material>(normalized) : null;
                        if (material == null)
                        {
                            return ToolResult.Error("Skybox material not found: " + path, new JObject { ["path"] = path }, "not_found");
                        }
                    }
                    RenderSettings.skybox = material;
                    mark("skybox");
                }
                if (args["fog"] != null)
                {
                    RenderSettings.fog = args["fog"].Value<bool>();
                    mark("fog");
                }
                if (args["fogColor"] != null)
                {
                    Color color;
                    if (!ToolHelpers.TryColor(args["fogColor"], out color))
                    {
                        return ToolResult.Error("Invalid fogColor", null, "invalid_params");
                    }
                    RenderSettings.fogColor = color;
                    mark("fogColor");
                }
                if (args["fogMode"] != null)
                {
                    FogMode mode;
                    if (!Enum.TryParse(ToolArgs.GetString(args, "fogMode", null), true, out mode))
                    {
                        return ToolResult.Error("Invalid fogMode", null, "invalid_params");
                    }
                    RenderSettings.fogMode = mode;
                    mark("fogMode");
                }
                if (args["fogDensity"] != null)
                {
                    RenderSettings.fogDensity = args["fogDensity"].Value<float>();
                    mark("fogDensity");
                }
                if (args["fogStartDistance"] != null)
                {
                    RenderSettings.fogStartDistance = args["fogStartDistance"].Value<float>();
                    mark("fogStartDistance");
                }
                if (args["fogEndDistance"] != null)
                {
                    RenderSettings.fogEndDistance = args["fogEndDistance"].Value<float>();
                    mark("fogEndDistance");
                }
                if (args["reflectionIntensity"] != null)
                {
                    RenderSettings.reflectionIntensity = args["reflectionIntensity"].Value<float>();
                    mark("reflectionIntensity");
                }
                if (args["haloStrength"] != null)
                {
                    RenderSettings.haloStrength = args["haloStrength"].Value<float>();
                    mark("haloStrength");
                }
                if (args["flareStrength"] != null)
                {
                    RenderSettings.flareStrength = args["flareStrength"].Value<float>();
                    mark("flareStrength");
                }
            }
            ToolHelpers.MarkSceneDirty();
            JObject result = GetLighting();
            ((JObject)result["data"])["changed"] = changed;
            result["message"] = "Lighting settings updated";
            return result;
        }

        [McpTool("manage_physics", Description = "Read and modify Physics/Physics2D settings, layer collision matrix, raycast queries and physics materials.", Groups = new[] { "render" })]
        public static JObject manage_physics(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_settings":
                case "":
                    return GetPhysicsSettings();
                case "set_settings":
                    return SetPhysicsSettings(args);
                case "get_layers":
                    return GetPhysicsLayers();
                case "set_layer_collision":
                    return SetLayerCollision(args);
                case "raycast":
                    return PhysicsRaycast(args);
                case "create_material":
                    return CreatePhysicsMaterial(args);
                case "get_material":
                    return GetPhysicsMaterial(args);
                default:
                    return ToolResult.Error("Unknown action for manage_physics: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_physics_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Physics settings, layer collisions, raycasts and physics materials.",
                new[] { "get_settings", "set_settings", "get_layers", "set_layer_collision", "raycast", "create_material", "get_material" },
                ToolSchemaBuilder.Prop("gravity", ToolSchemaBuilder.AnyObject("3D gravity [x,y,z]")),
                ToolSchemaBuilder.Prop("gravity2D", ToolSchemaBuilder.AnyObject("2D gravity [x,y]")),
                ToolSchemaBuilder.Prop("solverIterations", ToolSchemaBuilder.Integer("Physics.defaultSolverIterations")),
                ToolSchemaBuilder.Prop("solverVelocityIterations", ToolSchemaBuilder.Integer("Physics.defaultSolverVelocityIterations")),
                ToolSchemaBuilder.Prop("bounceThreshold", ToolSchemaBuilder.Number("Physics.bounceThreshold")),
                ToolSchemaBuilder.Prop("sleepThreshold", ToolSchemaBuilder.Number("Physics.sleepThreshold")),
                ToolSchemaBuilder.Prop("defaultContactOffset", ToolSchemaBuilder.Number("Physics.defaultContactOffset")),
                ToolSchemaBuilder.Prop("queriesHitTriggers", ToolSchemaBuilder.Boolean("Physics.queriesHitTriggers")),
                ToolSchemaBuilder.Prop("queriesHitBackfaces", ToolSchemaBuilder.Boolean("Physics.queriesHitBackfaces")),
                ToolSchemaBuilder.Prop("autoSyncTransforms", ToolSchemaBuilder.Boolean("Physics.autoSyncTransforms")),
                ToolSchemaBuilder.Prop("velocityIterations", ToolSchemaBuilder.Integer("Physics2D.velocityIterations")),
                ToolSchemaBuilder.Prop("positionIterations", ToolSchemaBuilder.Integer("Physics2D.positionIterations")),
                ToolSchemaBuilder.Prop("layerA", ToolSchemaBuilder.AnyObject("Layer index or name")),
                ToolSchemaBuilder.Prop("layerB", ToolSchemaBuilder.AnyObject("Layer index or name")),
                ToolSchemaBuilder.Prop("collide", ToolSchemaBuilder.Boolean("Whether the two layers collide")),
                ToolSchemaBuilder.Prop("dimension", ToolSchemaBuilder.String("3d (default) or 2d")),
                ToolSchemaBuilder.Prop("origin", ToolSchemaBuilder.AnyObject("Ray origin [x,y,z]")),
                ToolSchemaBuilder.Prop("direction", ToolSchemaBuilder.AnyObject("Ray direction [x,y,z]")),
                ToolSchemaBuilder.Prop("distance", ToolSchemaBuilder.Number("Max ray distance (default 1000)")),
                ToolSchemaBuilder.Prop("layerMask", ToolSchemaBuilder.AnyObject("Layer mask int or layer name")),
                ToolSchemaBuilder.Prop("all", ToolSchemaBuilder.Boolean("Return all hits (RaycastAll)")),
                ToolSchemaBuilder.Prop("includeTriggers", ToolSchemaBuilder.Boolean("Include trigger colliders")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("PhysicsMaterial asset path")),
                ToolSchemaBuilder.Prop("friction", ToolSchemaBuilder.Number("Dynamic friction")),
                ToolSchemaBuilder.Prop("dynamicFriction", ToolSchemaBuilder.Number("Dynamic friction")),
                ToolSchemaBuilder.Prop("staticFriction", ToolSchemaBuilder.Number("Static friction")),
                ToolSchemaBuilder.Prop("bounciness", ToolSchemaBuilder.Number("Bounciness")),
                ToolSchemaBuilder.Prop("frictionCombine", ToolSchemaBuilder.String("PhysicsMaterialCombine name")),
                ToolSchemaBuilder.Prop("bounceCombine", ToolSchemaBuilder.String("PhysicsMaterialCombine name")));
        }

        private static JObject GetPhysicsSettings()
        {
            return ToolResult.Success("Physics settings", new JObject
            {
                ["gravity"] = ToolHelpers.ToVector3Token(Physics.gravity),
                ["solverIterations"] = Physics.defaultSolverIterations,
                ["solverVelocityIterations"] = Physics.defaultSolverVelocityIterations,
                ["bounceThreshold"] = Physics.bounceThreshold,
                ["sleepThreshold"] = Physics.sleepThreshold,
                ["defaultContactOffset"] = Physics.defaultContactOffset,
                ["defaultMaxDepenetrationVelocity"] = Physics.defaultMaxDepenetrationVelocity,
                ["queriesHitTriggers"] = Physics.queriesHitTriggers,
                ["queriesHitBackfaces"] = Physics.queriesHitBackfaces,
                ["autoSyncTransforms"] = GetAutoSyncTransforms(),
                ["gravity2D"] = new JArray(Physics2D.gravity.x, Physics2D.gravity.y),
                ["velocityIterations"] = Physics2D.velocityIterations,
                ["positionIterations"] = Physics2D.positionIterations,
                ["velocityThreshold"] = GetPhysics2DThreshold(),
                ["linearSleepTolerance"] = Physics2D.linearSleepTolerance,
                ["angularSleepTolerance"] = Physics2D.angularSleepTolerance,
                ["queriesHitTriggers2D"] = Physics2D.queriesHitTriggers
            });
        }

        private static JObject SetPhysicsSettings(JObject args)
        {
            var changed = new JArray();
            if (args != null)
            {
                if (args["gravity"] != null)
                {
                    Vector3 gravity;
                    if (!ToolHelpers.TryVector3(args["gravity"], out gravity))
                    {
                        return ToolResult.Error("Invalid gravity", null, "invalid_params");
                    }
                    Physics.gravity = gravity;
                    changed.Add("gravity");
                }
                if (args["gravity2D"] != null)
                {
                    JToken token = args["gravity2D"];
                    if (token.Type == JTokenType.Array && ((JArray)token).Count >= 2)
                    {
                        Physics2D.gravity = new Vector2(token[0].Value<float>(), token[1].Value<float>());
                    }
                    else
                    {
                        Vector3 g;
                        if (!ToolHelpers.TryVector3(token, out g))
                        {
                            return ToolResult.Error("Invalid gravity2D", null, "invalid_params");
                        }
                        Physics2D.gravity = new Vector2(g.x, g.y);
                    }
                    changed.Add("gravity2D");
                }
                if (args["solverIterations"] != null)
                {
                    Physics.defaultSolverIterations = args["solverIterations"].Value<int>();
                    changed.Add("solverIterations");
                }
                if (args["solverVelocityIterations"] != null)
                {
                    Physics.defaultSolverVelocityIterations = args["solverVelocityIterations"].Value<int>();
                    changed.Add("solverVelocityIterations");
                }
                if (args["bounceThreshold"] != null)
                {
                    Physics.bounceThreshold = args["bounceThreshold"].Value<float>();
                    changed.Add("bounceThreshold");
                }
                if (args["sleepThreshold"] != null)
                {
                    Physics.sleepThreshold = args["sleepThreshold"].Value<float>();
                    changed.Add("sleepThreshold");
                }
                if (args["defaultContactOffset"] != null)
                {
                    Physics.defaultContactOffset = args["defaultContactOffset"].Value<float>();
                    changed.Add("defaultContactOffset");
                }
                if (args["defaultMaxDepenetrationVelocity"] != null)
                {
                    Physics.defaultMaxDepenetrationVelocity = args["defaultMaxDepenetrationVelocity"].Value<float>();
                    changed.Add("defaultMaxDepenetrationVelocity");
                }
                if (args["queriesHitTriggers"] != null)
                {
                    Physics.queriesHitTriggers = args["queriesHitTriggers"].Value<bool>();
                    changed.Add("queriesHitTriggers");
                }
                if (args["queriesHitBackfaces"] != null)
                {
                    Physics.queriesHitBackfaces = args["queriesHitBackfaces"].Value<bool>();
                    changed.Add("queriesHitBackfaces");
                }
                if (args["autoSyncTransforms"] != null)
                {
                    if (TrySetAutoSyncTransforms(args["autoSyncTransforms"].Value<bool>()))
                    {
                        changed.Add("autoSyncTransforms");
                    }
                }
                if (args["velocityIterations"] != null)
                {
                    Physics2D.velocityIterations = args["velocityIterations"].Value<int>();
                    changed.Add("velocityIterations");
                }
                if (args["positionIterations"] != null)
                {
                    Physics2D.positionIterations = args["positionIterations"].Value<int>();
                    changed.Add("positionIterations");
                }
                if (args["velocityThreshold"] != null)
                {
                    if (TrySetPhysics2DThreshold(args["velocityThreshold"].Value<float>()))
                    {
                        changed.Add("velocityThreshold");
                    }
                }
                if (args["queriesHitTriggers2D"] != null)
                {
                    Physics2D.queriesHitTriggers = args["queriesHitTriggers2D"].Value<bool>();
                    changed.Add("queriesHitTriggers2D");
                }
            }
            AssetDatabase.SaveAssets();
            JObject result = GetPhysicsSettings();
            ((JObject)result["data"])["changed"] = changed;
            result["message"] = "Physics settings updated";
            return result;
        }

        private static JObject GetPhysicsLayers()
        {
            var layers = new JArray();
            for (int i = 0; i < 32; i++)
            {
                string name = LayerMask.LayerToName(i);
                layers.Add(new JObject
                {
                    ["index"] = i,
                    ["name"] = string.IsNullOrEmpty(name) ? null : name
                });
            }
            var matrix = new JArray();
            for (int a = 0; a < 32; a++)
            {
                var collides = new JArray();
                for (int b = 0; b < 32; b++)
                {
                    bool ignore = Physics.GetIgnoreLayerCollision(a, b);
                    if (!ignore)
                    {
                        collides.Add(b);
                    }
                }
                matrix.Add(new JObject
                {
                    ["layer"] = a,
                    ["name"] = string.IsNullOrEmpty(LayerMask.LayerToName(a)) ? null : LayerMask.LayerToName(a),
                    ["collidesWith"] = collides
                });
            }
            return ToolResult.Success("Physics layers and collision matrix", new JObject
            {
                ["layers"] = layers,
                ["collisionMatrix"] = matrix
            });
        }

        private static bool TryResolveLayer(JToken token, out int layer)
        {
            layer = -1;
            if (token == null)
            {
                return false;
            }
            if (token.Type == JTokenType.Integer)
            {
                layer = token.Value<int>();
                return layer >= 0 && layer <= 31;
            }
            string text = token.ToString();
            int parsed;
            if (int.TryParse(text, out parsed))
            {
                layer = parsed;
                return layer >= 0 && layer <= 31;
            }
            int byName = LayerMask.NameToLayer(text);
            if (byName >= 0)
            {
                layer = byName;
                return true;
            }
            return false;
        }

        private static JObject SetLayerCollision(JObject args)
        {
            int layerA;
            int layerB;
            if (!TryResolveLayer(args != null ? args["layerA"] ?? args["layer_a"] : null, out layerA))
            {
                return ToolResult.Error("Invalid or missing layerA", null, "invalid_params");
            }
            if (!TryResolveLayer(args != null ? args["layerB"] ?? args["layer_b"] : null, out layerB))
            {
                return ToolResult.Error("Invalid or missing layerB", null, "invalid_params");
            }
            bool collide = ToolArgs.GetBool(args, "collide", true);
            string dimension = (ToolArgs.GetString(args, "dimension", "3d") ?? "3d").Trim().ToLowerInvariant();
            bool ignore = !collide;
            if (dimension == "2d")
            {
                Physics2D.IgnoreLayerCollision(layerA, layerB, ignore);
            }
            else
            {
                Physics.IgnoreLayerCollision(layerA, layerB, ignore);
            }
            return ToolResult.Success("Layer collision updated", new JObject
            {
                ["layerA"] = layerA,
                ["layerAName"] = string.IsNullOrEmpty(LayerMask.LayerToName(layerA)) ? null : LayerMask.LayerToName(layerA),
                ["layerB"] = layerB,
                ["layerBName"] = string.IsNullOrEmpty(LayerMask.LayerToName(layerB)) ? null : LayerMask.LayerToName(layerB),
                ["collide"] = collide,
                ["dimension"] = dimension
            });
        }

        private static JObject PhysicsRaycast(JObject args)
        {
            Vector3 origin;
            if (args == null || !ToolHelpers.TryVector3(args["origin"], out origin))
            {
                return ToolResult.Error("Missing or invalid origin", null, "invalid_params");
            }
            Vector3 direction;
            if (!ToolHelpers.TryVector3(args["direction"], out direction))
            {
                return ToolResult.Error("Missing or invalid direction", null, "invalid_params");
            }
            if (direction.sqrMagnitude < 1e-10f)
            {
                return ToolResult.Error("direction must be non-zero", null, "invalid_params");
            }
            float distance = ToolHelpers.GetFloat(args, "distance", 1000f);
            if (distance <= 0f)
            {
                return ToolResult.Error("distance must be greater than 0", null, "invalid_params");
            }
            int mask = ~0;
            JToken maskToken = args["layerMask"] ?? args["layer_mask"];
            if (maskToken != null && maskToken.Type != JTokenType.Null)
            {
                if (maskToken.Type == JTokenType.Integer)
                {
                    mask = maskToken.Value<int>();
                }
                else
                {
                    string maskText = maskToken.ToString();
                    int parsedMask;
                    if (int.TryParse(maskText, out parsedMask))
                    {
                        mask = parsedMask;
                    }
                    else
                    {
                        int layer = LayerMask.NameToLayer(maskText);
                        if (layer < 0)
                        {
                            return ToolResult.Error("Unknown layer: " + maskText, null, "invalid_params");
                        }
                        mask = 1 << layer;
                    }
                }
            }
            QueryTriggerInteraction triggerInteraction = ToolArgs.GetBool(args, "includeTriggers", false)
                ? QueryTriggerInteraction.Collide
                : QueryTriggerInteraction.Ignore;
            Physics.SyncTransforms();
            Vector3 normalized = direction.normalized;
            bool all = ToolArgs.GetBool(args, "all", false);
            if (all)
            {
                RaycastHit[] hits = Physics.RaycastAll(origin, normalized, distance, mask, triggerInteraction);
                hits = hits.OrderBy(h => h.distance).Take(50).ToArray();
                var array = new JArray();
                for (int i = 0; i < hits.Length; i++)
                {
                    array.Add(RaycastHitToken(hits[i]));
                }
                return ToolResult.Success("Raycast returned " + array.Count + " hit(s)", new JObject
                {
                    ["hit"] = array.Count > 0,
                    ["count"] = array.Count,
                    ["hits"] = array,
                    ["origin"] = ToolHelpers.ToVector3Token(origin),
                    ["direction"] = ToolHelpers.ToVector3Token(normalized),
                    ["distance"] = distance
                });
            }
            RaycastHit hit;
            bool didHit = Physics.Raycast(origin, normalized, out hit, distance, mask, triggerInteraction);
            return ToolResult.Success(didHit ? "Raycast hit " + hit.collider.name : "Raycast did not hit anything", new JObject
            {
                ["hit"] = didHit,
                ["result"] = didHit ? RaycastHitToken(hit) : null,
                ["origin"] = ToolHelpers.ToVector3Token(origin),
                ["direction"] = ToolHelpers.ToVector3Token(normalized),
                ["distance"] = distance
            });
        }

        private static JObject RaycastHitToken(RaycastHit hit)
        {
            return new JObject
            {
                ["distance"] = hit.distance,
                ["point"] = ToolHelpers.ToVector3Token(hit.point),
                ["normal"] = ToolHelpers.ToVector3Token(hit.normal),
                ["collider"] = hit.collider != null ? hit.collider.name : null,
                ["colliderType"] = hit.collider != null ? hit.collider.GetType().Name : null,
                ["gameObject"] = hit.collider != null ? ToolHelpers.GetTransformPath(hit.collider.transform) : null,
                ["layer"] = hit.collider != null ? hit.collider.gameObject.layer : -1
            };
        }

        private static bool GetCameraUseOcclusionCulling(Camera camera)
        {
            PropertyInfo property = typeof(Camera).GetProperty("useOcclusionCulling", BindingFlags.Public | BindingFlags.Instance);
            if (property != null)
            {
                try
                {
                    return (bool)property.GetValue(camera, null);
                }
                catch
                {
                }
            }
            return false;
        }

        private static bool TrySetCameraUseOcclusionCulling(Camera camera, bool value)
        {
            PropertyInfo property = typeof(Camera).GetProperty("useOcclusionCulling", BindingFlags.Public | BindingFlags.Instance);
            if (property == null || !property.CanWrite)
            {
                return false;
            }
            try
            {
                property.SetValue(camera, value, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool GetAutoSyncTransforms()        {
            PropertyInfo property = typeof(Physics).GetProperty("autoSyncTransforms", BindingFlags.Public | BindingFlags.Static);
            if (property != null)
            {
                try
                {
                    return (bool)property.GetValue(null, null);
                }
                catch
                {
                }
            }
            return false;
        }

        private static bool TrySetAutoSyncTransforms(bool value)
        {
            PropertyInfo property = typeof(Physics).GetProperty("autoSyncTransforms", BindingFlags.Public | BindingFlags.Static);
            if (property == null || !property.CanWrite)
            {
                return false;
            }
            try
            {
                property.SetValue(null, value, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static float GetPhysics2DThreshold()
        {
            PropertyInfo property = typeof(Physics2D).GetProperty("bounceThreshold", BindingFlags.Public | BindingFlags.Static)
                ?? typeof(Physics2D).GetProperty("velocityThreshold", BindingFlags.Public | BindingFlags.Static);
            if (property != null)
            {
                try
                {
                    return (float)property.GetValue(null, null);
                }
                catch
                {
                }
            }
            return 0f;
        }

        private static bool TrySetPhysics2DThreshold(float value)
        {
            PropertyInfo property = typeof(Physics2D).GetProperty("bounceThreshold", BindingFlags.Public | BindingFlags.Static)
                ?? typeof(Physics2D).GetProperty("velocityThreshold", BindingFlags.Public | BindingFlags.Static);
            if (property == null || !property.CanWrite)
            {
                return false;
            }
            try
            {
                property.SetValue(null, value, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static JToken ReadQualityPropertyText(string name)
        {
            PropertyInfo property = typeof(QualitySettings).GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (property != null)
            {
                try
                {
                    object value = property.GetValue(null, null);
                    return value != null ? (JToken)new JValue(value.ToString()) : JValue.CreateNull();
                }
                catch
                {
                }
            }
            return JValue.CreateNull();
        }

        private static JToken ReadQualityPropertyValue(string name)
        {
            PropertyInfo property = typeof(QualitySettings).GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (property != null)
            {
                try
                {
                    object value = property.GetValue(null, null);
                    return value != null ? JToken.FromObject(value) : JValue.CreateNull();
                }
                catch
                {
                }
            }
            return JValue.CreateNull();
        }

        private static bool TryParseEnumValue(Type enumType, string text, out object value)
        {
            value = null;
            if (enumType == null || !enumType.IsEnum || string.IsNullOrEmpty(text))
            {
                return false;
            }
            try
            {
                value = Enum.Parse(enumType, text, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TrySetQualityProperty(PropertyInfo property, object value)
        {
            if (property == null || !property.CanWrite)
            {
                return false;
            }
            try
            {
                property.SetValue(null, value, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string GetCameraRenderingPath(Camera camera)
        {
            PropertyInfo property = typeof(Camera).GetProperty("renderingPath", BindingFlags.Public | BindingFlags.Instance);
            if (property != null)
            {
                try
                {
                    object value = property.GetValue(camera, null);
                    return value != null ? value.ToString() : null;
                }
                catch
                {
                }
            }
            return null;
        }

        private static Type ResolvePhysicsMaterialType()
        {
            return ToolHelpers.FindTypeByFullName("UnityEngine.PhysicsMaterial")
                ?? ToolHelpers.FindTypeByFullName("UnityEngine.PhysicMaterial");
        }

        private static void SetMemberValue(object target, Type type, string name, object value)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property != null && property.CanWrite)
            {
                property.SetValue(target, value, null);
                return;
            }
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(target, value);
            }
        }

        private static object GetMemberValue(object target, Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property != null)
            {
                return property.GetValue(target, null);
            }
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field != null)
            {
                return field.GetValue(target);
            }
            return null;
        }

        private static JObject PhysicsMaterialInfo(string assetPath, UnityEngine.Object material)
        {
            Type type = material.GetType();
            return new JObject
            {
                ["path"] = assetPath,
                ["name"] = material.name,
                ["type"] = type.Name,
                ["dynamicFriction"] = Convert.ToSingle(GetMemberValue(material, type, "dynamicFriction")),
                ["staticFriction"] = Convert.ToSingle(GetMemberValue(material, type, "staticFriction")),
                ["bounciness"] = Convert.ToSingle(GetMemberValue(material, type, "bounciness")),
                ["frictionCombine"] = Convert.ToString(GetMemberValue(material, type, "frictionCombine")),
                ["bounceCombine"] = Convert.ToString(GetMemberValue(material, type, "bounceCombine"))
            };
        }

        private static JObject CreatePhysicsMaterial(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".physicMaterial", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid physics material path; expected Assets/.../*.physicMaterial", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid physics material path", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (System.IO.File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Physics material already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            Type materialType = ResolvePhysicsMaterialType();
            try
            {
                UnityEngine.Object material = (UnityEngine.Object)Activator.CreateInstance(materialType);
                if (args != null)
                {
                    if (args["dynamicFriction"] != null || args["friction"] != null)
                    {
                        float friction = args["dynamicFriction"] != null ? args["dynamicFriction"].Value<float>() : args["friction"].Value<float>();
                        if (friction < 0f)
                        {
                            UnityEngine.Object.DestroyImmediate(material);
                            return ToolResult.Error("friction must be >= 0", null, "invalid_params");
                        }
                        SetMemberValue(material, materialType, "dynamicFriction", friction);
                    }
                    if (args["staticFriction"] != null)
                    {
                        float staticFriction = args["staticFriction"].Value<float>();
                        if (staticFriction < 0f)
                        {
                            UnityEngine.Object.DestroyImmediate(material);
                            return ToolResult.Error("staticFriction must be >= 0", null, "invalid_params");
                        }
                        SetMemberValue(material, materialType, "staticFriction", staticFriction);
                    }
                    if (args["bounciness"] != null)
                    {
                        float bounciness = args["bounciness"].Value<float>();
                        if (bounciness < 0f || bounciness > 1f)
                        {
                            UnityEngine.Object.DestroyImmediate(material);
                            return ToolResult.Error("bounciness must be between 0 and 1", null, "invalid_params");
                        }
                        SetMemberValue(material, materialType, "bounciness", bounciness);
                    }
                    PropertyInfo combineProperty = materialType.GetProperty("frictionCombine");
                    if (combineProperty != null)
                    {
                        Type combineType = combineProperty.PropertyType;
                        if (args["frictionCombine"] != null)
                        {
                            object value;
                            try
                            {
                                value = Enum.Parse(combineType, ToolArgs.GetString(args, "frictionCombine", string.Empty), true);
                            }
                            catch
                            {
                                UnityEngine.Object.DestroyImmediate(material);
                                return ToolResult.Error("Invalid frictionCombine", null, "invalid_params");
                            }
                            SetMemberValue(material, materialType, "frictionCombine", value);
                        }
                        if (args["bounceCombine"] != null)
                        {
                            object value;
                            try
                            {
                                value = Enum.Parse(combineType, ToolArgs.GetString(args, "bounceCombine", string.Empty), true);
                            }
                            catch
                            {
                                UnityEngine.Object.DestroyImmediate(material);
                                return ToolResult.Error("Invalid bounceCombine", null, "invalid_params");
                            }
                            SetMemberValue(material, materialType, "bounceCombine", value);
                        }
                    }
                }
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                if (System.IO.File.Exists(fullPath))
                {
                    AssetDatabase.DeleteAsset(assetPath);
                }
                AssetDatabase.CreateAsset(material, assetPath);
                AssetDatabase.SaveAssets();
                UnityEngine.Object loaded = AssetDatabase.LoadAssetAtPath(assetPath, materialType);
                return ToolResult.Success("Physics material created", PhysicsMaterialInfo(assetPath, loaded ?? material));
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to create physics material: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        private static JObject GetPhysicsMaterial(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            Type materialType = ResolvePhysicsMaterialType();
            UnityEngine.Object material = AssetDatabase.LoadAssetAtPath(assetPath, materialType);
            if (material == null)
            {
                return ToolResult.Error("Physics material not found: " + assetPath, null, "not_found");
            }
            return ToolResult.Success("Physics material info", PhysicsMaterialInfo(assetPath, material));
        }

        [McpTool("manage_camera", Description = "Inspect, configure and create cameras and basic Cinemachine virtual cameras.", Groups = new[] { "render" })]
        public static JObject manage_camera(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "list":
                case "":
                    return ListCameras();
                case "get_info":
                    return GetCameraInfoAction(args);
                case "set_properties":
                    return SetCameraProperties(args);
                case "create":
                    return CreateCamera(args);
                case "list_virtual_cameras":
                    return ListVirtualCameras();
                case "set_virtual_camera":
                    return SetVirtualCamera(args);
                case "screenshot":
                    return CaptureCameraScreenshot(args, false);
                case "screenshot_multiview":
                    return CaptureCameraScreenshot(args, true);
                default:
                    return ToolResult.Error("Unknown action for manage_camera: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        private static JObject CaptureCameraScreenshot(JObject args, bool surround)
        {
            JObject work = args != null ? (JObject)args.DeepClone() : new JObject();
            if (!ToolHelpers.Has(work, "camera"))
            {
                string target = ToolArgs.GetString(work, "target", ToolArgs.GetString(work, "path", ToolArgs.GetString(work, "gameObjectPath", ToolArgs.GetString(work, "name", null))));
                if (!string.IsNullOrEmpty(target))
                {
                    work["camera"] = target;
                }
            }
            if (surround)
            {
                work["batch"] = "surround";
            }
            if (!ToolHelpers.Has(work, "include_image") && !ToolHelpers.Has(work, "includeImage"))
            {
                work["include_image"] = true;
            }
            return ScreenshotTools.CaptureFromArgs(work, true, null, "game_view");
        }

        public static JObject manage_camera_Schema()
        {
            JProperty[] props = new[]
            {
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("New camera name")),
                ToolSchemaBuilder.Prop("position", ToolSchemaBuilder.AnyObject("Position [x,y,z]")),
                ToolSchemaBuilder.Prop("eulerAngles", ToolSchemaBuilder.AnyObject("Rotation [x,y,z]")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Camera properties: depth, clearFlags, backgroundColor, cullingMask, fieldOfView, orthographic, orthographicSize, nearClipPlane, farClipPlane, allowHDR, allowMSAA, targetDisplay, targetTexture, rect, enabled")),
                ToolSchemaBuilder.Prop("depth", ToolSchemaBuilder.Number("Camera depth")),
                ToolSchemaBuilder.Prop("clearFlags", ToolSchemaBuilder.String("CameraClearFlags name")),
                ToolSchemaBuilder.Prop("backgroundColor", ToolSchemaBuilder.String("Background color")),
                ToolSchemaBuilder.Prop("fieldOfView", ToolSchemaBuilder.Number("Field of view")),
                ToolSchemaBuilder.Prop("orthographic", ToolSchemaBuilder.Boolean("Orthographic projection")),
                ToolSchemaBuilder.Prop("orthographicSize", ToolSchemaBuilder.Number("Orthographic size")),
                ToolSchemaBuilder.Prop("nearClipPlane", ToolSchemaBuilder.Number("Near clip plane")),
                ToolSchemaBuilder.Prop("farClipPlane", ToolSchemaBuilder.Number("Far clip plane")),
                ToolSchemaBuilder.Prop("priority", ToolSchemaBuilder.Integer("Virtual camera priority")),
                ToolSchemaBuilder.Prop("follow", ToolSchemaBuilder.String("Virtual camera follow target path")),
                ToolSchemaBuilder.Prop("lookAt", ToolSchemaBuilder.String("Virtual camera look-at target path")),
                ToolSchemaBuilder.Prop("enabled", ToolSchemaBuilder.Boolean("Enabled state"))
            }.Concat(ScreenshotTools.SchemaProperties()).ToArray();
            return ToolSchemaBuilder.Tool(
                "Inspect, create and configure cameras, and capture camera screenshots.",
                new[] { "list", "get_info", "set_properties", "create", "list_virtual_cameras", "set_virtual_camera", "screenshot", "screenshot_multiview" },
                props);
        }

        private static List<Camera> FindSceneCameras()
        {
            var result = new List<Camera>();
            Camera[] all = Resources.FindObjectsOfTypeAll<Camera>();
            for (int i = 0; i < all.Length; i++)
            {
                Camera camera = all[i];
                if (camera == null || !camera.gameObject.scene.IsValid())
                {
                    continue;
                }
                if ((camera.hideFlags & HideFlags.HideAndDontSave) != 0)
                {
                    continue;
                }
                result.Add(camera);
            }
            result.Sort((a, b) => a.depth.CompareTo(b.depth));
            return result;
        }

        private static JObject CameraSummary(Camera camera)
        {
            return new JObject
            {
                ["name"] = camera.name,
                ["path"] = ToolHelpers.GetTransformPath(camera.transform),
                ["enabled"] = camera.enabled,
                ["activeInHierarchy"] = camera.gameObject.activeInHierarchy,
                ["depth"] = camera.depth,
                ["tag"] = camera.tag,
                ["projection"] = camera.orthographic ? "Orthographic" : "Perspective",
                ["fieldOfView"] = camera.fieldOfView,
                ["orthographicSize"] = camera.orthographicSize,
                ["nearClipPlane"] = camera.nearClipPlane,
                ["farClipPlane"] = camera.farClipPlane,
                ["clearFlags"] = camera.clearFlags.ToString(),
                ["targetTexture"] = camera.targetTexture != null ? AssetDatabase.GetAssetPath(camera.targetTexture) : null
            };
        }

        private static JObject CameraDetails(Camera camera)
        {
            JObject data = CameraSummary(camera);
            data["gameObject"] = ToolHelpers.GameObjectSummary(camera.gameObject);
            data["backgroundColor"] = ToolHelpers.ToColorToken(camera.backgroundColor);
            data["cullingMask"] = camera.cullingMask;
            data["aspect"] = camera.aspect;
            data["allowHDR"] = camera.allowHDR;
            data["allowMSAA"] = camera.allowMSAA;
            data["targetDisplay"] = camera.targetDisplay;
            data["rect"] = new JObject
            {
                ["x"] = camera.rect.x,
                ["y"] = camera.rect.y,
                ["width"] = camera.rect.width,
                ["height"] = camera.rect.height
            };
            data["useOcclusionCulling"] = GetCameraUseOcclusionCulling(camera);
            data["renderingPath"] = GetCameraRenderingPath(camera);
            return data;
        }

        private static JObject ListCameras()
        {
            List<Camera> cameras = FindSceneCameras();
            var array = new JArray();
            for (int i = 0; i < cameras.Count; i++)
            {
                array.Add(CameraSummary(cameras[i]));
            }
            return ToolResult.Success("Found " + array.Count + " camera(s)", new JObject
            {
                ["count"] = array.Count,
                ["activeCamera"] = Camera.main != null ? ToolHelpers.GetTransformPath(Camera.main.transform) : null,
                ["cameras"] = array
            });
        }

        private static Camera ResolveCamera(JObject args, out string error)
        {
            error = null;
            string target = ToolArgs.GetString(args, "target", ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "gameObjectPath", ToolArgs.GetString(args, "name", null))));
            if (!string.IsNullOrEmpty(target))
            {
                GameObject go = ToolHelpers.FindGameObject(target);
                if (go == null)
                {
                    error = "GameObject not found: " + target;
                    return null;
                }
                Camera camera = go.GetComponent<Camera>();
                if (camera == null)
                {
                    error = "GameObject has no Camera: " + go.name;
                    return null;
                }
                return camera;
            }
            Camera main = Camera.main;
            if (main != null)
            {
                return main;
            }
            List<Camera> cameras = FindSceneCameras();
            if (cameras.Count > 0)
            {
                return cameras[0];
            }
            error = "No Camera found in the active scene";
            return null;
        }

        private static JObject GetCameraInfoAction(JObject args)
        {
            Camera camera = ResolveCamera(args, out string error);
            if (camera == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            return ToolResult.Success("Camera info", CameraDetails(camera));
        }

        private static string ApplyCameraProperties(Camera camera, JObject properties)
        {
            if (properties == null)
            {
                return null;
            }
            foreach (JProperty property in properties.Properties())
            {
                string key = property.Name;
                JToken value = property.Value;
                try
                {
                    switch (key.ToLowerInvariant())
                    {
                        case "depth":
                            camera.depth = value.Value<float>();
                            break;
                        case "clearflags":
                            {
                                CameraClearFlags flags;
                                if (!Enum.TryParse(value.Value<string>(), true, out flags))
                                {
                                    return "Invalid clearFlags: " + value;
                                }
                                camera.clearFlags = flags;
                                break;
                            }
                        case "backgroundcolor":
                        case "background":
                            {
                                Color color;
                                if (!ToolHelpers.TryColor(value, out color))
                                {
                                    return "Invalid backgroundColor";
                                }
                                camera.backgroundColor = color;
                                break;
                            }
                        case "cullingmask":
                            camera.cullingMask = value.Value<int>();
                            break;
                        case "fieldofview":
                            camera.fieldOfView = value.Value<float>();
                            break;
                        case "orthographic":
                            camera.orthographic = value.Value<bool>();
                            break;
                        case "orthographicsize":
                            camera.orthographicSize = value.Value<float>();
                            break;
                        case "nearclipplane":
                            camera.nearClipPlane = value.Value<float>();
                            break;
                        case "farclipplane":
                            camera.farClipPlane = value.Value<float>();
                            break;
                        case "aspect":
                            camera.aspect = value.Value<float>();
                            break;
                        case "allowhdr":
                            camera.allowHDR = value.Value<bool>();
                            break;
                        case "allowmsaa":
                            camera.allowMSAA = value.Value<bool>();
                            break;
                        case "targetdisplay":
                            camera.targetDisplay = value.Value<int>();
                            break;
                        case "targettexture":
                            {
                                if (value.Type == JTokenType.Null || string.IsNullOrEmpty(value.ToString()))
                                {
                                    camera.targetTexture = null;
                                    break;
                                }
                                string normalized = ToolHelpers.NormalizeAssetPath(value.ToString());
                                RenderTexture texture = normalized != null ? AssetDatabase.LoadAssetAtPath<RenderTexture>(normalized) : null;
                                if (texture == null)
                                {
                                    return "RenderTexture not found: " + value;
                                }
                                camera.targetTexture = texture;
                                break;
                            }
                        case "rect":
                            {
                                JObject rect = value as JObject;
                                if (rect != null)
                                {
                                    camera.rect = new Rect(
                                        rect["x"] != null ? rect["x"].Value<float>() : 0f,
                                        rect["y"] != null ? rect["y"].Value<float>() : 0f,
                                        rect["width"] != null ? rect["width"].Value<float>() : 1f,
                                        rect["height"] != null ? rect["height"].Value<float>() : 1f);
                                }
                                else if (value is JArray && ((JArray)value).Count >= 4)
                                {
                                    JArray array = (JArray)value;
                                    camera.rect = new Rect(array[0].Value<float>(), array[1].Value<float>(), array[2].Value<float>(), array[3].Value<float>());
                                }
                                else
                                {
                                    return "Invalid rect";
                                }
                                break;
                            }
                        case "enabled":
                            camera.enabled = value.Value<bool>();
                            break;
                        case "useocclusionculling":
                            if (!TrySetCameraUseOcclusionCulling(camera, value.Value<bool>()))
                            {
                                return "useOcclusionCulling is not supported in this Unity version";
                            }
                            break;
                        default:
                            return "Unknown camera property: " + key;
                    }
                }
                catch (Exception ex)
                {
                    return "Failed to set " + key + ": " + ex.Message;
                }
            }
            return null;
        }

        private static JObject SetCameraProperties(JObject args)
        {
            Camera camera = ResolveCamera(args, out string error);
            if (camera == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties == null && args != null)
            {
                var direct = new JObject();
                string[] keys = { "depth", "clearFlags", "backgroundColor", "cullingMask", "fieldOfView", "orthographic", "orthographicSize", "nearClipPlane", "farClipPlane", "allowHDR", "allowMSAA", "targetDisplay", "targetTexture", "rect", "enabled" };
                for (int i = 0; i < keys.Length; i++)
                {
                    if (args[keys[i]] != null)
                    {
                        direct[keys[i]] = args[keys[i]];
                    }
                }
                properties = direct.Count > 0 ? direct : null;
            }
            if (properties == null || properties.Count == 0)
            {
                return ToolResult.Error("Missing camera properties to set", null, "invalid_params");
            }
            Undo.RecordObject(camera, "Set Camera Properties");
            string setError = ApplyCameraProperties(camera, properties);
            if (setError != null)
            {
                return ToolResult.Error(setError, null, "invalid_property");
            }
            EditorUtility.SetDirty(camera);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Camera properties updated", CameraDetails(camera));
        }

        private static JObject CreateCamera(JObject args)
        {
            string name = ToolArgs.GetString(args, "name", "Main Camera");
            var go = new GameObject(name, typeof(Camera));
            Vector3 position = Vector3.zero;
            if (args != null && args["position"] != null)
            {
                ToolHelpers.TryVector3(args["position"], out position);
            }
            go.transform.position = position;
            Vector3 euler = Vector3.zero;
            if (args != null && args["eulerAngles"] != null)
            {
                ToolHelpers.TryVector3(args["eulerAngles"], out euler);
            }
            go.transform.eulerAngles = euler;
            Camera camera = go.GetComponent<Camera>();
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null)
            {
                string setError = ApplyCameraProperties(camera, properties);
                if (setError != null)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                    return ToolResult.Error(setError, null, "invalid_property");
                }
            }
            if (ToolArgs.GetBool(args, "mainCamera", false))
            {
                go.tag = "MainCamera";
            }
            Undo.RegisterCreatedObjectUndo(go, "Create Camera");
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Camera created", CameraDetails(camera));
        }

        private static Type FindVirtualCameraType()
        {
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly assembly = assemblies[i];
                if (assembly.GetName().Name.IndexOf("Cinemachine", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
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
                    if (types[j].FullName == "Cinemachine.CinemachineVirtualCamera" || types[j].FullName == "Cinemachine.CinemachineCamera")
                    {
                        return types[j];
                    }
                }
            }
            return null;
        }

        private static JArray CollectVirtualCameras(Type vcamType)
        {
            var list = new JArray();
            if (vcamType == null)
            {
                return list;
            }
            List<GameObject> objects = ToolHelpers.FindSceneGameObjects(true);
            for (int i = 0; i < objects.Count; i++)
            {
                Component comp = objects[i].GetComponent(vcamType);
                if (comp == null)
                {
                    continue;
                }
                list.Add(DescribeVirtualCamera(objects[i], comp));
            }
            return list;
        }

        private static JObject DescribeVirtualCamera(GameObject go, Component comp)
        {
            Type type = comp.GetType();
            object priority = GetMemberValue(comp, type, "Priority");
            if (priority == null)
            {
                priority = GetMemberValue(comp, type, "m_Priority");
            }
            object follow = GetMemberValue(comp, type, "Follow");
            if (follow == null)
            {
                follow = GetMemberValue(comp, type, "m_Follow");
            }
            object lookAt = GetMemberValue(comp, type, "LookAt");
            if (lookAt == null)
            {
                lookAt = GetMemberValue(comp, type, "m_LookAt");
            }
            return new JObject
            {
                ["name"] = go.name,
                ["path"] = ToolHelpers.GetTransformPath(go.transform),
                ["type"] = type.Name,
                ["enabled"] = comp is Behaviour ? ((Behaviour)comp).enabled : true,
                ["priority"] = priority != null ? JToken.FromObject(priority) : JValue.CreateNull(),
                ["follow"] = follow is Transform ? ToolHelpers.GetTransformPath((Transform)follow) : (follow is GameObject ? ToolHelpers.GetTransformPath(((GameObject)follow).transform) : null),
                ["lookAt"] = lookAt is Transform ? ToolHelpers.GetTransformPath((Transform)lookAt) : (lookAt is GameObject ? ToolHelpers.GetTransformPath(((GameObject)lookAt).transform) : null)
            };
        }

        private static JObject ListVirtualCameras()
        {
            Type vcamType = FindVirtualCameraType();
            if (vcamType == null)
            {
                return ToolResult.Error("Cinemachine is not installed (no CinemachineVirtualCamera type found)", null, "cinemachine_unavailable");
            }
            JArray cameras = CollectVirtualCameras(vcamType);
            return ToolResult.Success("Found " + cameras.Count + " virtual camera(s)", new JObject
            {
                ["count"] = cameras.Count,
                ["virtualCameras"] = cameras
            });
        }

        private static JObject SetVirtualCamera(JObject args)
        {
            Type vcamType = FindVirtualCameraType();
            if (vcamType == null)
            {
                return ToolResult.Error("Cinemachine is not installed (no CinemachineVirtualCamera type found)", null, "cinemachine_unavailable");
            }
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            Component comp = go.GetComponent(vcamType);
            if (comp == null)
            {
                return ToolResult.Error("No Cinemachine virtual camera on: " + go.name, null, "not_found");
            }
            Type type = comp.GetType();
            if (args != null && args["priority"] != null)
            {
                object priority = args["priority"].Value<int>();
                PropertyInfo property = type.GetProperty("Priority", BindingFlags.Public | BindingFlags.Instance);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(comp, priority, null);
                }
                else
                {
                    FieldInfo field = type.GetField("m_Priority", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
                    if (field != null)
                    {
                        field.SetValue(comp, priority);
                    }
                }
            }
            if (args != null && (args["follow"] != null || args["lookAt"] != null))
            {
                string followPath = ToolArgs.GetString(args, "follow", null);
                string lookAtPath = ToolArgs.GetString(args, "lookAt", null);
                Transform follow = followPath != null ? (ToolHelpers.FindGameObject(followPath) ?? null)?.transform : null;
                Transform lookAt = lookAtPath != null ? (ToolHelpers.FindGameObject(lookAtPath) ?? null)?.transform : null;
                if (followPath != null && follow == null)
                {
                    return ToolResult.Error("Follow target not found: " + followPath, null, "not_found");
                }
                if (lookAtPath != null && lookAt == null)
                {
                    return ToolResult.Error("LookAt target not found: " + lookAtPath, null, "not_found");
                }
                if (follow != null)
                {
                    SetMemberValue(comp, type, "Follow", follow);
                }
                if (lookAt != null)
                {
                    SetMemberValue(comp, type, "LookAt", lookAt);
                }
            }
            if (args != null && args["enabled"] != null && comp is Behaviour)
            {
                ((Behaviour)comp).enabled = args["enabled"].Value<bool>();
            }
            EditorUtility.SetDirty(comp);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Virtual camera updated", DescribeVirtualCamera(go, comp));
        }
    }
}
