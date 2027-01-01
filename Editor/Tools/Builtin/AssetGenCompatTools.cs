using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Community-compatible asset generation, import and Sketchfab tools backed by the configured endpoint.</summary>
    public static class AssetGenCompatTools
    {
        private const int MaxDownloadBytes = 256 * 1024 * 1024;
        private static readonly object JobsLock = new object();
        private static readonly Dictionary<string, JObject> Jobs = new Dictionary<string, JObject>(StringComparer.Ordinal);

        private sealed class HttpResponse
        {
            public bool Completed;
            public int StatusCode;
            public string Body;
            public byte[] RawBytes;
            public string Error;
        }

        #region generate_image

        [McpTool("generate_image", Description = "Generate 2D images via the configured asset generation endpoint and import them into the project. Actions: generate, remove_background, status, cancel, list_providers, list_models, refresh_models.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject generate_image(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "generate";
            }
            try
            {
                switch (action)
                {
                    case "generate":
                        return GenerateImage(args, ctx);
                    case "remove_background":
                        return ToolResult.Error("remove_background is not supported by this build. Use an external provider/tool and import the result via manage_asset.", null, "not_supported");
                    case "status":
                        return JobStatus(args, "image");
                    case "cancel":
                        return JobCancel(args);
                    case "list_providers":
                        return ListProviders(ctx, "image");
                    case "list_models":
                        return ListModels(args, ctx, "image", false);
                    case "refresh_models":
                        return ListModels(args, ctx, "image", true);
                    default:
                        return ToolResult.Error("Unknown action for generate_image: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("generate_image failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject generate_image_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Generate images with the configured provider and import them into the Unity project.",
                new[] { "generate", "remove_background", "status", "cancel", "list_providers", "list_models", "refresh_models" },
                ToolSchemaBuilder.Prop("provider", ToolSchemaBuilder.String("Provider id (this build supports the configured custom endpoint)")),
                ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("Generation mode: text or image", "text", "image")),
                ToolSchemaBuilder.Prop("prompt", ToolSchemaBuilder.String("Text prompt")),
                ToolSchemaBuilder.Prop("image_path", ToolSchemaBuilder.String("Source image asset path for image-to-image")),
                ToolSchemaBuilder.Prop("image_url", ToolSchemaBuilder.String("Source image URL for image-to-image")),
                ToolSchemaBuilder.Prop("model", ToolSchemaBuilder.String("Model override")),
                ToolSchemaBuilder.Prop("transparent", ToolSchemaBuilder.Boolean("Mark the imported texture alpha as transparency")),
                ToolSchemaBuilder.Prop("width", ToolSchemaBuilder.Integer("Output width in pixels")),
                ToolSchemaBuilder.Prop("height", ToolSchemaBuilder.Integer("Output height in pixels")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Base name for the imported asset")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Destination folder under Assets/ (default Assets/Generated/Images)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for status/cancel")),
                ToolSchemaBuilder.Prop("search", ToolSchemaBuilder.String("Filter models by name or id")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Model page size (1..200, default 50)")),
                ToolSchemaBuilder.Prop("offset", ToolSchemaBuilder.Integer("Model page offset (default 0)")),
                ToolSchemaBuilder.Prop("options", ToolSchemaBuilder.AnyObject("Additional provider request fields")));
        }

        private static JObject GenerateImage(JObject args, McpToolContext ctx)
        {
            string providerError = ValidateConfiguredProvider(args, out string provider);
            if (providerError != null)
            {
                return ToolResult.Error(providerError, new JObject { ["supportedProviders"] = new JArray("custom"), ["hint"] = "Configure endpoint/model/apiKey via manage_asset_gen set_config or Tools/Unity MCP." }, "unsupported_provider");
            }
            string prompt = ToolArgs.GetString(args, "prompt", null);
            if (string.IsNullOrEmpty(prompt))
            {
                return ToolResult.Error("Missing required argument: prompt", null, "invalid_params");
            }
            string folder;
            string pathError;
            if (!TryResolveOutputFolder(ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null)), "Assets/Generated/Images", out folder, out pathError))
            {
                return ToolResult.Error(pathError, null, "invalid_path");
            }
            string fileName = BuildFileName(ToolArgs.GetString(args, "name", null), "image", ".png");
            string savePath = folder.TrimEnd('/') + "/" + fileName;
            var work = new JObject
            {
                ["action"] = "generate",
                ["kind"] = "image",
                ["prompt"] = prompt,
                ["save_path"] = savePath
            };
            string model = ToolArgs.GetString(args, "model", null);
            if (!string.IsNullOrEmpty(model))
            {
                work["model_override"] = model;
            }
            int width = ToolArgs.GetInt(args, "width", 0);
            int height = ToolArgs.GetInt(args, "height", 0);
            if (width > 0 && height > 0)
            {
                work["size"] = width + "x" + height;
            }
            var options = new JObject();
            JObject extra = args["options"] as JObject;
            if (extra != null)
            {
                foreach (JProperty property in extra.Properties())
                {
                    options[property.Name] = property.Value.DeepClone();
                }
            }
            SetIfPresent(options, args, "mode", "mode");
            SetIfPresent(options, args, "image_path", "image_path");
            SetIfPresent(options, args, "imageUrl", "image_url");
            SetIfPresent(options, args, "image_url", "image_url");
            SetIfPresent(options, args, "transparent", "transparent");
            if (width > 0) options["width"] = width;
            if (height > 0) options["height"] = height;
            if (options.HasValues)
            {
                work["options"] = options;
            }
            JObject generated = AssetGenTools.manage_asset_gen(work, ctx);
            if (!ToolResult.IsSuccess(generated))
            {
                return generated;
            }
            JObject genData = generated["data"] as JObject ?? new JObject();
            string savedPath = genData.Value<string>("savedPath");
            if (ToolArgs.GetBool(args, "transparent", false) && !string.IsNullOrEmpty(savedPath))
            {
                TextureImporter importer = AssetImporter.GetAtPath(savedPath) as TextureImporter;
                if (importer != null && !importer.alphaIsTransparency)
                {
                    importer.alphaIsTransparency = true;
                    EditorUtility.SetDirty(importer);
                    importer.SaveAndReimport();
                }
            }
            JObject job = RecordJob("image", savedPath, genData);
            JObject data = BuildJobPlusData(job, genData);
            data["provider"] = string.IsNullOrEmpty(provider) ? "custom" : provider;
            return ToolResult.Success("Image generated", data);
        }

        #endregion

        #region generate_audio

        [McpTool("generate_audio", Description = "Generate audio via the configured asset generation endpoint and import it into the project. Actions: generate, status, cancel, list_providers, list_models, refresh_models.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject generate_audio(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "generate";
            }
            try
            {
                switch (action)
                {
                    case "generate":
                        return GenerateAudio(args, ctx);
                    case "status":
                        return JobStatus(args, "audio");
                    case "cancel":
                        return JobCancel(args);
                    case "list_providers":
                        return ListProviders(ctx, "audio");
                    case "list_models":
                        return ListModels(args, ctx, "audio", false);
                    case "refresh_models":
                        return ListModels(args, ctx, "audio", true);
                    default:
                        return ToolResult.Error("Unknown action for generate_audio: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("generate_audio failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject generate_audio_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Generate audio with the configured provider and import it into the Unity project.",
                new[] { "generate", "status", "cancel", "list_providers", "list_models", "refresh_models" },
                ToolSchemaBuilder.Prop("provider", ToolSchemaBuilder.String("Provider id (configured custom endpoint)")),
                ToolSchemaBuilder.Prop("prompt", ToolSchemaBuilder.String("Text prompt / script for the audio")),
                ToolSchemaBuilder.Prop("model", ToolSchemaBuilder.String("Model override")),
                ToolSchemaBuilder.Prop("duration", ToolSchemaBuilder.Number("Requested duration in seconds")),
                ToolSchemaBuilder.Prop("voice", ToolSchemaBuilder.String("Voice id or name")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Base name for the imported asset")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Destination folder under Assets/ (default Assets/Generated/Audio)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for status/cancel")),
                ToolSchemaBuilder.Prop("search", ToolSchemaBuilder.String("Filter models by name or id")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Model page size (1..200, default 50)")),
                ToolSchemaBuilder.Prop("offset", ToolSchemaBuilder.Integer("Model page offset (default 0)")),
                ToolSchemaBuilder.Prop("options", ToolSchemaBuilder.AnyObject("Additional provider request fields")));
        }

        private static JObject GenerateAudio(JObject args, McpToolContext ctx)
        {
            string providerError = ValidateConfiguredProvider(args, out string provider);
            if (providerError != null)
            {
                return ToolResult.Error(providerError, new JObject { ["supportedProviders"] = new JArray("custom") }, "unsupported_provider");
            }
            string prompt = ToolArgs.GetString(args, "prompt", null);
            if (string.IsNullOrEmpty(prompt))
            {
                return ToolResult.Error("Missing required argument: prompt", null, "invalid_params");
            }
            string folder;
            string pathError;
            if (!TryResolveOutputFolder(ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null)), "Assets/Generated/Audio", out folder, out pathError))
            {
                return ToolResult.Error(pathError, null, "invalid_path");
            }
            string fileName = BuildFileName(ToolArgs.GetString(args, "name", null), "audio", ".wav");
            string savePath = folder.TrimEnd('/') + "/" + fileName;
            var work = new JObject
            {
                ["action"] = "generate",
                ["kind"] = "audio",
                ["prompt"] = prompt,
                ["save_path"] = savePath
            };
            string model = ToolArgs.GetString(args, "model", null);
            if (!string.IsNullOrEmpty(model))
            {
                work["model_override"] = model;
            }
            var options = new JObject();
            JObject extra = args["options"] as JObject;
            if (extra != null)
            {
                foreach (JProperty property in extra.Properties())
                {
                    options[property.Name] = property.Value.DeepClone();
                }
            }
            SetIfPresent(options, args, "duration", "duration");
            SetIfPresent(options, args, "voice", "voice");
            if (options.HasValues)
            {
                work["options"] = options;
            }
            JObject generated = AssetGenTools.manage_asset_gen(work, ctx);
            if (!ToolResult.IsSuccess(generated))
            {
                return generated;
            }
            JObject genData = generated["data"] as JObject ?? new JObject();
            JObject job = RecordJob("audio", genData.Value<string>("savedPath"), genData);
            JObject data = BuildJobPlusData(job, genData);
            data["provider"] = string.IsNullOrEmpty(provider) ? "custom" : provider;
            return ToolResult.Success("Audio generated", data);
        }

        #endregion

        #region generate_model

        [McpTool("generate_model", Description = "Generate 3D models via the configured asset generation endpoint and import them into the project. Actions: generate, status, resume, cancel, list_providers, list_models, refresh_models.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject generate_model(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "generate";
            }
            try
            {
                switch (action)
                {
                    case "generate":
                        return GenerateModel(args, ctx);
                    case "status":
                    case "resume":
                        return JobStatus(args, "model");
                    case "cancel":
                        return JobCancel(args);
                    case "list_providers":
                        return ListProviders(ctx, "model");
                    case "list_models":
                        return ListModels(args, ctx, "model", false);
                    case "refresh_models":
                        return ListModels(args, ctx, "model", true);
                    default:
                        return ToolResult.Error("Unknown action for generate_model: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("generate_model failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject generate_model_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Generate 3D models with the configured provider and import them into the Unity project.",
                new[] { "generate", "status", "resume", "cancel", "list_providers", "list_models", "refresh_models" },
                ToolSchemaBuilder.Prop("provider", ToolSchemaBuilder.String("Provider id (configured custom endpoint)")),
                ToolSchemaBuilder.Prop("auth_mode", ToolSchemaBuilder.String("Provider auth mode hint")),
                ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("Generation mode: text or image", "text", "image")),
                ToolSchemaBuilder.Prop("prompt", ToolSchemaBuilder.String("Text prompt")),
                ToolSchemaBuilder.Prop("image_path", ToolSchemaBuilder.String("Source image asset path for image-to-model")),
                ToolSchemaBuilder.Prop("image_url", ToolSchemaBuilder.String("Source image URL for image-to-model")),
                ToolSchemaBuilder.Prop("format", ToolSchemaBuilder.String("Output format", "glb", "gltf", "fbx", "obj", "usdz")),
                ToolSchemaBuilder.Prop("target_size", ToolSchemaBuilder.Number("Target longest dimension in scene units after import")),
                ToolSchemaBuilder.Prop("texture", ToolSchemaBuilder.Boolean("Request textures")),
                ToolSchemaBuilder.Prop("tier", ToolSchemaBuilder.String("Quality tier hint")),
                ToolSchemaBuilder.Prop("model", ToolSchemaBuilder.String("Model override")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Base name for the imported asset")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Destination folder under Assets/ (default Assets/Generated/Models)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for status/resume/cancel")),
                ToolSchemaBuilder.Prop("search", ToolSchemaBuilder.String("Filter models by name or id")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Model page size (1..200, default 50)")),
                ToolSchemaBuilder.Prop("offset", ToolSchemaBuilder.Integer("Model page offset (default 0)")),
                ToolSchemaBuilder.Prop("options", ToolSchemaBuilder.AnyObject("Additional provider request fields")));
        }

        private static JObject GenerateModel(JObject args, McpToolContext ctx)
        {
            string providerError = ValidateConfiguredProvider(args, out string provider);
            if (providerError != null)
            {
                return ToolResult.Error(providerError, new JObject { ["supportedProviders"] = new JArray("custom") }, "unsupported_provider");
            }
            string prompt = ToolArgs.GetString(args, "prompt", null);
            if (string.IsNullOrEmpty(prompt))
            {
                return ToolResult.Error("Missing required argument: prompt", null, "invalid_params");
            }
            string format = (ToolArgs.GetString(args, "format", "glb") ?? "glb").Trim().ToLowerInvariant().TrimStart('.');
            string[] formats = { "glb", "gltf", "fbx", "obj", "usdz" };
            if (Array.IndexOf(formats, format) < 0)
            {
                return ToolResult.Error("Invalid format: " + format + " (expected glb, gltf, fbx, obj or usdz)", new JObject { ["format"] = format }, "invalid_params");
            }
            string folder;
            string pathError;
            if (!TryResolveOutputFolder(ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null)), "Assets/Generated/Models", out folder, out pathError))
            {
                return ToolResult.Error(pathError, null, "invalid_path");
            }
            string fileName = BuildFileName(ToolArgs.GetString(args, "name", null), "model", "." + format);
            string savePath = folder.TrimEnd('/') + "/" + fileName;
            var work = new JObject
            {
                ["action"] = "generate",
                ["kind"] = "model",
                ["prompt"] = prompt,
                ["save_path"] = savePath,
                ["timeoutSeconds"] = ToolArgs.GetInt(args, "timeoutSeconds", 170)
            };
            string model = ToolArgs.GetString(args, "model", null);
            if (!string.IsNullOrEmpty(model))
            {
                work["model_override"] = model;
            }
            var options = new JObject();
            JObject extra = args["options"] as JObject;
            if (extra != null)
            {
                foreach (JProperty property in extra.Properties())
                {
                    options[property.Name] = property.Value.DeepClone();
                }
            }
            options["format"] = format;
            SetIfPresent(options, args, "mode", "mode");
            SetIfPresent(options, args, "image_path", "image_path");
            SetIfPresent(options, args, "imageUrl", "image_url");
            SetIfPresent(options, args, "image_url", "image_url");
            SetIfPresent(options, args, "target_size", "target_size");
            SetIfPresent(options, args, "texture", "texture");
            SetIfPresent(options, args, "tier", "tier");
            SetIfPresent(options, args, "auth_mode", "auth_mode");
            work["options"] = options;
            JObject generated = AssetGenTools.manage_asset_gen(work, ctx);
            if (!ToolResult.IsSuccess(generated))
            {
                return generated;
            }
            JObject genData = generated["data"] as JObject ?? new JObject();
            JObject job = RecordJob("model", genData.Value<string>("savedPath"), genData);
            JObject data = BuildJobPlusData(job, genData);
            data["provider"] = string.IsNullOrEmpty(provider) ? "custom" : provider;
            data["format"] = format;
            return ToolResult.Success("Model generated", data);
        }

        #endregion

        #region import_model_file

        [McpTool("import_model_file", Description = "Import a local FBX/OBJ/GLB/GLTF model file into the Unity project, optionally rescaling to target_size and setting animation_type.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject import_model_file(JObject args, McpToolContext ctx)
        {
            try
            {
                string sourcePath = ToolArgs.GetString(args, "source_path", ToolArgs.GetString(args, "sourcePath", ToolArgs.GetString(args, "path", null)));
                string name = ToolArgs.GetString(args, "name", null);
                string outputFolder = ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null));
                float targetSize = GetFloat(args, 0f, "target_size", "targetSize");
                string animationType = ToolArgs.GetString(args, "animation_type", ToolArgs.GetString(args, "animationType", null));
                return ImportModelFileCore(sourcePath, name, outputFolder, targetSize, animationType, ctx != null ? ctx.CancellationToken : CancellationToken.None);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("import_model_file failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject import_model_file_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Import a local model file into the Unity project.",
                null,
                ToolSchemaBuilder.Prop("source_path", ToolSchemaBuilder.String("Absolute or project-relative path to an .fbx, .obj, .glb or .gltf file")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Asset name (default source filename)")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Destination folder under Assets/ (default Assets/Models/Imported)")),
                ToolSchemaBuilder.Prop("target_size", ToolSchemaBuilder.Number("Rescale so the longest dimension equals this many units")),
                ToolSchemaBuilder.Prop("animation_type", ToolSchemaBuilder.String("ModelImporter animation type", "none", "legacy", "generic", "human")));
        }

        public static JObject ImportModelFileCore(string sourcePath, string name, string outputFolder, float targetSize, string animationType, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                return ToolResult.Error("Missing required argument: source_path", null, "invalid_params");
            }
            string resolvedSource = sourcePath.Trim();
            if (!Path.IsPathRooted(resolvedSource))
            {
                resolvedSource = Path.GetFullPath(Path.Combine(ProjectRoot(), resolvedSource.Replace('\\', '/')));
            }
            if (!File.Exists(resolvedSource))
            {
                return ToolResult.Error("Model file not found: " + sourcePath, null, "not_found");
            }
            string ext = Path.GetExtension(resolvedSource).ToLowerInvariant();
            if (ext == ".zip")
            {
                return ToolResult.Error("Archive import (.zip) is not supported; extract the model and pass its .fbx/.obj/.glb/.gltf file.", new JObject { ["source_path"] = sourcePath }, "unsupported_format");
            }
            if (ext != ".fbx" && ext != ".obj" && ext != ".glb" && ext != ".gltf")
            {
                return ToolResult.Error("Unsupported model format '" + ext + "'. Supported: .fbx, .obj, .glb, .gltf", new JObject { ["extension"] = ext }, "unsupported_format");
            }
            if (ext == ".glb" || ext == ".gltf")
            {
                if (!HasGltfImporter())
                {
                    return ToolResult.Error("GLB/GLTF import requires the glTFast package (com.unity.cloud.gltfast). Install it and retry.", new JObject { ["extension"] = ext }, "gltf_importer_missing");
                }
            }
            ModelImporterAnimationType parsedAnimationType = ModelImporterAnimationType.None;
            bool hasAnimationType = !string.IsNullOrWhiteSpace(animationType);
            if (hasAnimationType && !TryParseAnimationType(animationType, out parsedAnimationType))
            {
                return ToolResult.Error("Invalid animation_type: " + animationType + " (expected none, legacy, generic or human)", new JObject { ["animation_type"] = animationType }, "invalid_params");
            }
            string folder;
            string pathError;
            if (!TryResolveOutputFolder(outputFolder, "Assets/Models/Imported", out folder, out pathError))
            {
                return ToolResult.Error(pathError, null, "invalid_path");
            }
            string baseName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(resolvedSource) : name.Trim();
            baseName = SanitizeName(baseName);
            string assetPath = folder.TrimEnd('/') + "/" + baseName + ext;
            if (File.Exists(ToolHelpers.AssetPathToFullPath(assetPath)))
            {
                return ToolResult.Error("Model already exists at '" + assetPath + "'", new JObject { ["asset_path"] = assetPath }, "already_exists");
            }
            ToolHelpers.EnsureAssetFolder(folder);
            string destinationFullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            File.Copy(resolvedSource, destinationFullPath, false);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

            string appliedAnimationType = null;
            float appliedGlobalScale = 1f;
            ModelImporter importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer != null)
            {
                bool changed = false;
                if (hasAnimationType)
                {
                    if (importer.animationType != parsedAnimationType)
                    {
                        importer.animationType = parsedAnimationType;
                        changed = true;
                    }
                    appliedAnimationType = parsedAnimationType.ToString();
                }
                if (targetSize > 0f)
                {
                    GameObject assetRoot = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                    Bounds initialBounds;
                    float initialMax;
                    if (assetRoot != null && TryGetAssetBounds(assetRoot, out initialBounds, out initialMax) && initialMax > 0.0001f)
                    {
                        appliedGlobalScale = targetSize / initialMax;
                        importer.globalScale = appliedGlobalScale;
                        changed = true;
                    }
                }
                if (changed)
                {
                    EditorUtility.SetDirty(importer);
                    importer.SaveAndReimport();
                }
            }
            GameObject importedAsset = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            var data = new JObject
            {
                ["asset_path"] = assetPath,
                ["asset_guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["name"] = baseName,
                ["format"] = ext.TrimStart('.'),
                ["bytes"] = new FileInfo(destinationFullPath).Length,
                ["global_scale"] = appliedGlobalScale,
                ["has_game_object"] = importedAsset != null
            };
            if (!string.IsNullOrEmpty(appliedAnimationType))
            {
                data["animation_type"] = appliedAnimationType;
            }
            if (targetSize > 0f)
            {
                data["target_size"] = targetSize;
            }
            if (importedAsset != null)
            {
                Bounds bounds;
                float maxDim;
                if (TryGetAssetBounds(importedAsset, out bounds, out maxDim))
                {
                    data["bounds_size"] = ToolHelpers.ToVector3Token(bounds.size);
                    data["bounds_center"] = ToolHelpers.ToVector3Token(bounds.center);
                    data["bounds_max_dimension"] = maxDim;
                }
            }
            return ToolResult.Success("Model imported", data);
        }

        private static bool HasGltfImporter()
        {
            System.Reflection.Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type type = assemblies[i].GetType("GLTFast.GltfAsset", false) ?? assemblies[i].GetType("GLTFast.GLTFastScript", false);
                    if (type != null)
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        private static bool TryParseAnimationType(string text, out ModelImporterAnimationType result)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "none": result = ModelImporterAnimationType.None; return true;
                case "legacy": result = ModelImporterAnimationType.Legacy; return true;
                case "generic": result = ModelImporterAnimationType.Generic; return true;
                case "human": result = ModelImporterAnimationType.Human; return true;
                default: result = ModelImporterAnimationType.None; return false;
            }
        }

        private static bool TryGetAssetBounds(GameObject root, out Bounds bounds, out float maxDimension)
        {
            bounds = new Bounds(root.transform.position, Vector3.zero);
            bool has = false;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null)
                {
                    continue;
                }
                Mesh mesh = null;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter != null)
                {
                    mesh = filter.sharedMesh;
                }
                SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
                if (skinned != null)
                {
                    mesh = skinned.sharedMesh;
                }
                if (mesh != null)
                {
                    Bounds local = mesh.bounds;
                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3((c & 1) == 0 ? -1f : 1f, (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f));
                        Vector3 world = renderer.transform.TransformPoint(corner);
                        if (!has)
                        {
                            bounds = new Bounds(world, Vector3.zero);
                            has = true;
                        }
                        else
                        {
                            bounds.Encapsulate(world);
                        }
                    }
                }
                else if (renderer.bounds.size.sqrMagnitude > 0f)
                {
                    if (!has)
                    {
                        bounds = renderer.bounds;
                        has = true;
                    }
                    else
                    {
                        bounds.Encapsulate(renderer.bounds);
                    }
                }
            }
            maxDimension = has ? Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) : 0f;
            return has;
        }

        #endregion

        #region import_model (Sketchfab)

        [McpTool("import_model", Description = "Search, preview and import downloadable models from Sketchfab. Configure a Sketchfab token with manage_asset_gen set_config sketchfabToken.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject import_model(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "search";
            }
            try
            {
                switch (action)
                {
                    case "search":
                        return SketchfabSearch(args, ctx);
                    case "preview":
                        return SketchfabPreview(args, ctx);
                    case "import":
                        return SketchfabImport(args, ctx);
                    case "status":
                        return JobStatus(args, "model");
                    case "cancel":
                        return JobCancel(args);
                    case "list_providers":
                        return SketchfabProviders();
                    default:
                        return ToolResult.Error("Unknown action for import_model: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("import_model failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject import_model_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Search, preview and import Sketchfab models.",
                new[] { "search", "preview", "import", "status", "cancel", "list_providers" },
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Search query")),
                ToolSchemaBuilder.Prop("categories", ToolSchemaBuilder.String("Sketchfab category slug(s), comma separated")),
                ToolSchemaBuilder.Prop("downloadable", ToolSchemaBuilder.Boolean("Only downloadable models (default true)")),
                ToolSchemaBuilder.Prop("count", ToolSchemaBuilder.Integer("Results per page (1-24, default 12)")),
                ToolSchemaBuilder.Prop("cursor", ToolSchemaBuilder.String("Pagination cursor/next URL from previous search")),
                ToolSchemaBuilder.Prop("uid", ToolSchemaBuilder.String("Sketchfab model uid")),
                ToolSchemaBuilder.Prop("target_size", ToolSchemaBuilder.Number("Target longest dimension after import")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Asset name for import")),
                ToolSchemaBuilder.Prop("output_folder", ToolSchemaBuilder.String("Destination folder under Assets/ (default Assets/Models/Imported)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for status/cancel")),
                ToolSchemaBuilder.Prop("format", ToolSchemaBuilder.String("Download format", "glb", "gltf")));
        }

        private static JObject SketchfabProviders()
        {
            bool configured = !string.IsNullOrEmpty(EditorPrefs.GetString(AssetGenTools.SketchfabTokenPrefKey, string.Empty));
            var data = new JObject
            {
                ["providers"] = new JArray
                {
                    new JObject
                    {
                        ["id"] = "sketchfab",
                        ["name"] = "Sketchfab",
                        ["configured"] = configured,
                        ["capabilities"] = new JArray("search", "preview", "import")
                    }
                },
                ["configured"] = configured
            };
            return ToolResult.Success("Sketchfab providers", data);
        }

        private static JObject SketchfabSearch(JObject args, McpToolContext ctx)
        {
            string query = ToolArgs.GetString(args, "query", string.Empty) ?? string.Empty;
            bool downloadable = ToolArgs.GetBool(args, "downloadable", true);
            int count = Mathf.Clamp(ToolArgs.GetInt(args, "count", 12), 1, 24);
            string cursor = ToolArgs.GetString(args, "cursor", ToolArgs.GetString(args, "next", null));
            string url;
            if (!string.IsNullOrEmpty(cursor) && cursor.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (!cursor.StartsWith("https://api.sketchfab.com/", StringComparison.OrdinalIgnoreCase))
                {
                    return ToolResult.Error("Invalid cursor URL: must point to api.sketchfab.com", null, "invalid_params");
                }
                url = cursor;
            }
            else
            {
                var queryParts = new List<string>
                {
                    "type=models",
                    "count=" + count
                };
                if (downloadable)
                {
                    queryParts.Add("downloadable=true");
                }
                if (!string.IsNullOrWhiteSpace(query))
                {
                    queryParts.Add("q=" + Uri.EscapeDataString(query.Trim()));
                }
                string categories = ToolArgs.GetString(args, "categories", null);
                if (!string.IsNullOrWhiteSpace(categories))
                {
                    queryParts.Add("categories=" + Uri.EscapeDataString(categories.Trim()));
                }
                if (!string.IsNullOrEmpty(cursor))
                {
                    queryParts.Add("cursor=" + Uri.EscapeDataString(cursor));
                }
                url = "https://api.sketchfab.com/v3/search?" + string.Join("&", queryParts);
            }
            string token = EditorPrefs.GetString(AssetGenTools.SketchfabTokenPrefKey, string.Empty);
            HttpResponse response = SendHttp("GET", url, string.IsNullOrEmpty(token) ? null : "Token", token, null, 30, ctx != null ? ctx.CancellationToken : CancellationToken.None);
            if (!response.Completed)
            {
                return ToolResult.Error("Sketchfab search request failed: " + response.Error, new JObject { ["url"] = "https://api.sketchfab.com/v3/search" }, "http_error");
            }
            if (response.StatusCode < 200 || response.StatusCode >= 300)
            {
                return ToolResult.Error("Sketchfab search returned HTTP " + response.StatusCode, new JObject { ["statusCode"] = response.StatusCode, ["responsePreview"] = ToolHelpers.Truncate(response.Body ?? string.Empty, 500) }, "http_error");
            }
            JObject parsed;
            try
            {
                parsed = JObject.Parse(response.Body ?? "{}");
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Invalid Sketchfab response JSON: " + ex.Message, null, "invalid_response");
            }
            var models = new JArray();
            JArray results = parsed["results"] as JArray;
            if (results != null)
            {
                foreach (JToken item in results)
                {
                    JObject model = item as JObject;
                    if (model != null)
                    {
                        models.Add(SummarizeSketchfabModel(model));
                    }
                }
            }
            return ToolResult.Success("Found " + models.Count + " Sketchfab model(s)", new JObject
            {
                ["query"] = query,
                ["count"] = models.Count,
                ["models"] = models,
                ["next"] = parsed["next"] != null ? parsed["next"].DeepClone() : JValue.CreateNull()
            });
        }

        private static JObject SketchfabPreview(JObject args, McpToolContext ctx)
        {
            string uid = ToolArgs.GetString(args, "uid", ToolArgs.GetString(args, "model_uid", null));
            if (string.IsNullOrWhiteSpace(uid))
            {
                return ToolResult.Error("Missing required argument: uid", null, "invalid_params");
            }
            if (!IsSafeUid(uid))
            {
                return ToolResult.Error("Invalid Sketchfab uid", new JObject { ["uid"] = uid }, "invalid_params");
            }
            string token = EditorPrefs.GetString(AssetGenTools.SketchfabTokenPrefKey, string.Empty);
            HttpResponse response = SendHttp("GET", "https://api.sketchfab.com/v3/models/" + Uri.EscapeDataString(uid), string.IsNullOrEmpty(token) ? null : "Token", token, null, 30, ctx != null ? ctx.CancellationToken : CancellationToken.None);
            if (!response.Completed)
            {
                return ToolResult.Error("Sketchfab preview request failed: " + response.Error, null, "http_error");
            }
            if (response.StatusCode < 200 || response.StatusCode >= 300)
            {
                return ToolResult.Error("Sketchfab preview returned HTTP " + response.StatusCode, new JObject { ["statusCode"] = response.StatusCode, ["responsePreview"] = ToolHelpers.Truncate(response.Body ?? string.Empty, 500) }, "http_error");
            }
            try
            {
                JObject model = JObject.Parse(response.Body ?? "{}");
                return ToolResult.Success("Sketchfab model preview", SummarizeSketchfabModel(model));
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Invalid Sketchfab response JSON: " + ex.Message, null, "invalid_response");
            }
        }

        private static JObject SketchfabImport(JObject args, McpToolContext ctx)
        {
            string uid = ToolArgs.GetString(args, "uid", ToolArgs.GetString(args, "model_uid", null));
            if (string.IsNullOrWhiteSpace(uid))
            {
                return ToolResult.Error("Missing required argument: uid", null, "invalid_params");
            }
            if (!IsSafeUid(uid))
            {
                return ToolResult.Error("Invalid Sketchfab uid", new JObject { ["uid"] = uid }, "invalid_params");
            }
            string token = EditorPrefs.GetString(AssetGenTools.SketchfabTokenPrefKey, string.Empty);
            if (string.IsNullOrEmpty(token))
            {
                return ToolResult.Error("Sketchfab token is not configured", new JObject
                {
                    ["missing"] = new JArray("sketchfabToken"),
                    ["hint"] = "Call manage_asset_gen with action=set_config and sketchfabToken=<token>."
                }, "asset_gen_not_configured");
            }
            string format = (ToolArgs.GetString(args, "format", "glb") ?? "glb").Trim().ToLowerInvariant().TrimStart('.');
            if (format != "glb" && format != "gltf")
            {
                return ToolResult.Error("Invalid format: " + format + " (expected glb or gltf)", null, "invalid_params");
            }
            CancellationToken cancel = ctx != null ? ctx.CancellationToken : CancellationToken.None;
            HttpResponse downloadInfo = SendHttp("GET", "https://api.sketchfab.com/v3/models/" + Uri.EscapeDataString(uid) + "/download", "Token", token, null, 30, cancel);
            if (!downloadInfo.Completed)
            {
                return ToolResult.Error("Sketchfab download info request failed: " + downloadInfo.Error, null, "http_error");
            }
            if (downloadInfo.StatusCode < 200 || downloadInfo.StatusCode >= 300)
            {
                return ToolResult.Error("Sketchfab download endpoint returned HTTP " + downloadInfo.StatusCode, new JObject { ["statusCode"] = downloadInfo.StatusCode, ["responsePreview"] = ToolHelpers.Truncate(downloadInfo.Body ?? string.Empty, 500) }, "http_error");
            }
            string downloadUrl = null;
            try
            {
                JObject info = JObject.Parse(downloadInfo.Body ?? "{}");
                JToken entry = info[format] ?? info["glb"] ?? info["gltf"];
                if (entry is JObject)
                {
                    downloadUrl = entry.Value<string>("url");
                }
                else if (entry != null && entry.Type == JTokenType.String)
                {
                    downloadUrl = entry.Value<string>();
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Invalid Sketchfab download response JSON: " + ex.Message, null, "invalid_response");
            }
            if (string.IsNullOrEmpty(downloadUrl) || (!downloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !downloadUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                return ToolResult.Error("Sketchfab did not return a downloadable " + format + " URL for this model", new JObject { ["uid"] = uid }, "no_payload");
            }
            HttpResponse download = SendHttp("GET", downloadUrl, null, null, null, 120, cancel);
            if (!download.Completed)
            {
                return ToolResult.Error("Model download failed: " + download.Error, null, "http_error");
            }
            if (download.StatusCode < 200 || download.StatusCode >= 300 || download.RawBytes == null || download.RawBytes.Length == 0)
            {
                return ToolResult.Error("Model download returned HTTP " + download.StatusCode, new JObject { ["statusCode"] = download.StatusCode }, "http_error");
            }
            if (download.RawBytes.Length > MaxDownloadBytes)
            {
                return ToolResult.Error("Model download exceeds the 256 MB limit", new JObject { ["bytes"] = download.RawBytes.Length }, "too_large");
            }
            string name = ToolArgs.GetString(args, "name", null);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = uid;
            }
            string tempDir = Path.Combine(Application.temporaryCachePath, "UnityMcpSketchfab");
            Directory.CreateDirectory(tempDir);
            string tempFile = Path.Combine(tempDir, SanitizeName(name) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + "." + format);
            try
            {
                File.WriteAllBytes(tempFile, download.RawBytes);
                float targetSize = GetFloat(args, 0f, "target_size", "targetSize");
                string outputFolder = ToolArgs.GetString(args, "output_folder", ToolArgs.GetString(args, "outputFolder", null));
                JObject imported = ImportModelFileCore(tempFile, name, outputFolder, targetSize, null, cancel);
                if (!ToolResult.IsSuccess(imported))
                {
                    return imported;
                }
                JObject importData = imported["data"] as JObject ?? new JObject();
                JObject job = RecordJob("model", importData.Value<string>("asset_path"), importData);
                JObject data = BuildJobPlusData(job, importData);
                data["provider"] = "sketchfab";
                data["uid"] = uid;
                data["format"] = format;
                return ToolResult.Success("Sketchfab model imported", data);
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        private static bool IsSafeUid(string uid)
        {
            foreach (char c in uid)
            {
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                {
                    return false;
                }
            }
            return uid.Length > 0 && uid.Length <= 128;
        }

        private static JObject SummarizeSketchfabModel(JObject model)
        {
            var data = new JObject
            {
                ["uid"] = model["uid"],
                ["name"] = model["name"],
                ["viewerUrl"] = model["viewerUrl"],
                ["isDownloadable"] = model["isDownloadable"],
                ["faceCount"] = model["faceCount"],
                ["vertexCount"] = model["vertexCount"],
                ["description"] = model["description"] != null ? ToolHelpers.Truncate(model.Value<string>("description") ?? string.Empty, 500) : null
            };
            JArray thumbnails = model["thumbnails"] as JArray;
            if (thumbnails != null)
            {
                JObject best = null;
                foreach (JToken token in thumbnails)
                {
                    JObject thumb = token as JObject;
                    if (thumb == null)
                    {
                        continue;
                    }
                    if (best == null || thumb.Value<int?>("width") > best.Value<int?>("width"))
                    {
                        best = thumb;
                    }
                }
                if (best != null)
                {
                    data["thumbnailUrl"] = best["url"];
                }
            }
            if (model["user"] is JObject)
            {
                data["author"] = ((JObject)model["user"]).Value<string>("username");
            }
            return data;
        }

        #endregion

        #region shared helpers

        private static string ValidateConfiguredProvider(JObject args, out string provider)
        {
            provider = (ToolArgs.GetString(args, "provider", string.Empty) ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(provider) || provider == "custom" || provider == "configured" || provider == "endpoint")
            {
                return null;
            }
            return "Provider '" + provider + "' is not supported by this build. This build uses the configured custom HTTP endpoint (provider 'custom'); configure it with manage_asset_gen set_config or Tools/Unity MCP.";
        }

        private static JObject ListProviders(McpToolContext ctx, string kind)
        {
            JObject config = AssetGenTools.manage_asset_gen(new JObject { ["action"] = "get_config" }, ctx);
            JObject configData = config["data"] as JObject ?? new JObject();
            bool configured = configData.Value<bool?>("configured") ?? false;
            var caps = new JArray("generate", "status", "cancel", "list_models");
            if (kind == "image")
            {
                caps.Add("text_to_image");
                caps.Add("image_to_image");
            }
            else if (kind == "audio")
            {
                caps.Add("text_to_audio");
            }
            else
            {
                caps.Add("text_to_model");
                caps.Add("image_to_model");
            }
            var data = new JObject
            {
                ["providers"] = new JArray
                {
                    new JObject
                    {
                        ["id"] = "custom",
                        ["name"] = "Configured endpoint",
                        ["kind"] = kind,
                        ["configured"] = configured,
                        ["model"] = configData["model"] ?? string.Empty,
                        ["capabilities"] = caps,
                        ["modes"] = new JArray("text", "image")
                    }
                },
                ["configured"] = configured,
                ["provider"] = "custom"
            };
            return ToolResult.Success("Asset generation providers", data);
        }

        private static JObject ListModels(JObject args, McpToolContext ctx, string kind, bool refresh)
        {
            JObject config = AssetGenTools.manage_asset_gen(new JObject { ["action"] = "get_config" }, ctx);
            JObject configData = config["data"] as JObject ?? new JObject();
            string configuredModel = configData.Value<string>("model") ?? string.Empty;
            bool configured = configData.Value<bool?>("configured") ?? false;
            string search = (ToolArgs.GetString(args, "search", string.Empty) ?? string.Empty).Trim();
            int limit = Mathf.Clamp(ToolArgs.GetInt(args, "limit", 50), 1, 200);
            int offset = Mathf.Max(0, ToolArgs.GetInt(args, "offset", 0));
            var allModels = new JArray();
            if (!string.IsNullOrEmpty(configuredModel) && (search.Length == 0 || configuredModel.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var modes = new JArray("text", "image");
                allModels.Add(new JObject
                {
                    ["id"] = configuredModel,
                    ["name"] = configuredModel,
                    ["provider"] = "custom",
                    ["kind"] = kind,
                    ["modes"] = modes,
                    ["configured"] = true
                });
            }
            var page = new JArray();
            for (int i = offset; i < allModels.Count && i < offset + limit; i++)
            {
                page.Add(allModels[i].DeepClone());
            }
            var data = new JObject
            {
                ["provider"] = "custom",
                ["configured"] = configured,
                ["refreshed"] = refresh,
                ["refreshing"] = false,
                ["search"] = search,
                ["limit"] = limit,
                ["offset"] = offset,
                ["total"] = allModels.Count,
                ["hasMore"] = offset + page.Count < allModels.Count,
                ["models"] = page,
                ["catalogs"] = new JArray
                {
                    new JObject
                    {
                        ["provider"] = "custom",
                        ["refreshing"] = false,
                        ["modelCount"] = allModels.Count
                    }
                }
            };
            return ToolResult.Success(page.Count + " model(s)", data);
        }

        private static JObject RecordJob(string kind, string assetPath, JObject sourceData)
        {
            string id = Guid.NewGuid().ToString("N");
            var job = new JObject
            {
                ["job_id"] = id,
                ["jobId"] = id,
                ["kind"] = kind,
                ["state"] = "completed",
                ["progress"] = 100,
                ["assetPath"] = assetPath,
                ["savedPath"] = assetPath,
                ["createdAt"] = DateTime.UtcNow.ToString("o")
            };
            if (sourceData != null)
            {
                if (sourceData["bytes"] != null) job["bytes"] = sourceData["bytes"].DeepClone();
                if (sourceData["model"] != null) job["model"] = sourceData["model"].DeepClone();
                if (sourceData["url"] != null) job["url"] = sourceData["url"].DeepClone();
            }
            lock (JobsLock)
            {
                Jobs[id] = job;
            }
            return (JObject)job.DeepClone();
        }

        private static JObject BuildJobPlusData(JObject job, JObject genData)
        {
            JObject data = job != null ? (JObject)job.DeepClone() : new JObject();
            if (genData != null)
            {
                foreach (JProperty property in genData.Properties())
                {
                    if (property.Name == "json" || property.Name == "rawPreview")
                    {
                        continue;
                    }
                    if (data[property.Name] == null)
                    {
                        data[property.Name] = property.Value.DeepClone();
                    }
                }
            }
            return data;
        }

        private static JObject JobStatus(JObject args, string kind)
        {
            string jobId = ToolArgs.GetString(args, "job_id", ToolArgs.GetString(args, "jobId", null));
            if (string.IsNullOrWhiteSpace(jobId))
            {
                return ToolResult.Error("Missing required argument: job_id", null, "invalid_params");
            }
            JObject job;
            lock (JobsLock)
            {
                Jobs.TryGetValue(jobId, out job);
            }
            if (job == null)
            {
                return ToolResult.Error("Job not found: " + jobId, new JObject { ["job_id"] = jobId }, "job_not_found");
            }
            return ToolResult.Success("Job status", job.DeepClone());
        }

        private static JObject JobCancel(JObject args)
        {
            string jobId = ToolArgs.GetString(args, "job_id", ToolArgs.GetString(args, "jobId", null));
            if (string.IsNullOrWhiteSpace(jobId))
            {
                return ToolResult.Error("Missing required argument: job_id", null, "invalid_params");
            }
            JObject job;
            lock (JobsLock)
            {
                Jobs.TryGetValue(jobId, out job);
                if (job != null)
                {
                    string state = job.Value<string>("state");
                    if (!string.Equals(state, "completed", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(state, "cancelled", StringComparison.OrdinalIgnoreCase))
                    {
                        job["state"] = "cancelled";
                        return ToolResult.Success("Job cancelled", job.DeepClone());
                    }
                }
            }
            if (job == null)
            {
                return ToolResult.Error("Job not found: " + jobId, new JObject { ["job_id"] = jobId }, "job_not_found");
            }
            return ToolResult.Error("Job already " + job.Value<string>("state") + "; cannot cancel.", job.DeepClone(), "job_already_completed");
        }

        private static bool TryResolveOutputFolder(string requested, string defaultFolder, out string folder, out string error)
        {
            folder = defaultFolder;
            error = null;
            if (string.IsNullOrWhiteSpace(requested))
            {
                return true;
            }
            string normalized = ToolHelpers.NormalizeAssetPath(requested.Trim());
            if (normalized == null)
            {
                error = "output_folder must be under Assets/ and cannot contain '..'";
                return false;
            }
            folder = normalized;
            return true;
        }

        private static string BuildFileName(string requested, string prefix, string extension)
        {
            string name = string.IsNullOrWhiteSpace(requested) ? prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) : requested.Trim();
            string ext = Path.GetExtension(name);
            if (string.IsNullOrEmpty(ext))
            {
                name += extension;
            }
            return SanitizeName(Path.GetFileNameWithoutExtension(name)) + Path.GetExtension(name).ToLowerInvariant();
        }

        private static string SanitizeName(string name)
        {
            string result = string.IsNullOrWhiteSpace(name) ? "asset" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                result = result.Replace(c, '_');
            }
            result = result.Replace('/', '_').Replace('\\', '_');
            if (result.Length == 0 || result == "." || result == "..")
            {
                result = "asset";
            }
            return result;
        }

        private static string ProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        private static float GetFloat(JObject args, float defaultValue, params string[] keys)
        {
            if (args == null)
            {
                return defaultValue;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                JToken token = args[keys[i]];
                if (token != null && token.Type != JTokenType.Null)
                {
                    try { return token.Value<float>(); }
                    catch { return defaultValue; }
                }
            }
            return defaultValue;
        }

        private static void SetIfPresent(JObject target, JObject source, string sourceKey, string targetKey)
        {
            if (source == null || target == null)
            {
                return;
            }
            JToken token = source[sourceKey];
            if (token != null && token.Type != JTokenType.Null)
            {
                target[targetKey] = token.DeepClone();
            }
        }

        private static HttpResponse SendHttp(string method, string url, string authScheme, string authValue, string jsonBody, int timeoutSeconds, CancellationToken token)
        {
            var result = new HttpResponse();
            try
            {
                Task<HttpResponse> task = Task.Run(() =>
                {
                    var local = new HttpResponse();
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    using (var client = new HttpClient())
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
                        client.Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds) + 5);
                        using (var request = new HttpRequestMessage(new HttpMethod(method), url))
                        {
                            if (!string.IsNullOrEmpty(authValue))
                            {
                                request.Headers.Authorization = new AuthenticationHeaderValue(string.IsNullOrEmpty(authScheme) ? "Bearer" : authScheme, authValue);
                            }
                            if (jsonBody != null && method != "GET")
                            {
                                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                            }
                            using (HttpResponseMessage response = client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult())
                            {
                                local.StatusCode = (int)response.StatusCode;
                                local.RawBytes = response.Content != null ? response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() : new byte[0];
                                if (local.RawBytes.Length > MaxDownloadBytes)
                                {
                                    local.Error = "Response exceeds the 256 MB limit";
                                    local.StatusCode = 0;
                                    return local;
                                }
                                local.Body = Encoding.UTF8.GetString(local.RawBytes);
                                local.Completed = true;
                                return local;
                            }
                        }
                    }
                });
                if (!task.Wait(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds) + 5)))
                {
                    result.Error = "Request timed out";
                    return result;
                }
                HttpResponse completed = task.Result;
                if (completed == null)
                {
                    result.Error = "Empty HTTP result";
                    return result;
                }
                result.Completed = completed.Completed;
                result.StatusCode = completed.StatusCode;
                result.Body = completed.Body;
                result.RawBytes = completed.RawBytes;
                result.Error = completed.Error;
                return result;
            }
            catch (Exception ex)
            {
                result.Completed = false;
                result.Error = ex.GetBaseException().Message;
                return result;
            }
        }

        #endregion
    }
}
