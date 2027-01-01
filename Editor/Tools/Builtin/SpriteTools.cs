using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

#pragma warning disable CS0618

namespace UnityMcp.Editor
{
    /// <summary>2D sprite sheet slicing, AnimationClip creation and AnimatorController generation.</summary>
    public static class SpriteTools
    {
        private const int MaxFrames = 4096;
        private const int MaxInlinePayloadBytes = 4 * 1024 * 1024;
        private const int MaxInlineSide = 8000;

        [McpTool("manage_sprite", Description = "Slice 2D sprite sheets and build AnimationClips and an AnimatorController from the frames. Actions: get_info, slice_sheet, setup_clips, setup_controller, full_setup.", Groups = new[] { "animation" }, TimeoutSeconds = 180)]
        public static JObject manage_sprite(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            try
            {
                switch (action)
                {
                    case "get_info":
                        return GetInfo(args);
                    case "slice_sheet":
                        return SliceSheet(args);
                    case "setup_clips":
                        return SetupClips(args);
                    case "setup_controller":
                        return SetupController(args);
                    case "full_setup":
                        return FullSetup(args);
                    default:
                        return ToolResult.Error("Unknown action for manage_sprite: " + action, new JObject { ["action"] = action }, "invalid_action");
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("manage_sprite '" + action + "' failed: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject manage_sprite_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Slice sprite sheets and build sprite animation clips and controllers.",
                new[] { "get_info", "slice_sheet", "setup_clips", "setup_controller", "full_setup" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Sprite texture asset path, e.g. Assets/Sprites/hero.png")),
                ToolSchemaBuilder.Prop("cols", ToolSchemaBuilder.Integer("Grid column count")),
                ToolSchemaBuilder.Prop("rows", ToolSchemaBuilder.Integer("Grid row count (default 1 or derived from frame_height)")),
                ToolSchemaBuilder.Prop("frame_width", ToolSchemaBuilder.Integer("Frame width in pixels (alternative to cols)")),
                ToolSchemaBuilder.Prop("frame_height", ToolSchemaBuilder.Integer("Frame height in pixels (alternative to rows)")),
                ToolSchemaBuilder.Prop("base_name", ToolSchemaBuilder.String("Base name for slice sprites (default texture filename)")),
                ToolSchemaBuilder.Prop("filter_mode", ToolSchemaBuilder.String("Imported texture filter", "point", "bilinear", "trilinear")),
                ToolSchemaBuilder.Prop("clips", ToolSchemaBuilder.Array(ToolSchemaBuilder.Freeform("Clip definition {name, start_frame, end_frame, fps, loop} or {name, path}"), "Clip definitions")),
                ToolSchemaBuilder.Prop("animation_name", ToolSchemaBuilder.String("full_setup clip name when clips is omitted")),
                ToolSchemaBuilder.Prop("output_dir", ToolSchemaBuilder.String("Output folder for .anim assets")),
                ToolSchemaBuilder.Prop("controller_path", ToolSchemaBuilder.String("Controller asset path (.controller appended if missing)")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Replace existing .anim or .controller assets")),
                ToolSchemaBuilder.Prop("add_to_scene", ToolSchemaBuilder.Boolean("full_setup: attach Animator and SpriteRenderer to scene_target")),
                ToolSchemaBuilder.Prop("scene_target", ToolSchemaBuilder.String("full_setup add_to_scene target GameObject name or path")),
                ToolSchemaBuilder.Prop("page_size", ToolSchemaBuilder.Integer("get_info slice page size (1-4096, default 512)")),
                ToolSchemaBuilder.Prop("cursor", ToolSchemaBuilder.Integer("get_info slice page cursor (default 0)")));
        }

        private static JObject GetInfo(JObject args)
        {
            string path = ReadAssetPath(args);
            if (path == null)
            {
                return ToolResult.Error("'path' is required for get_info and must be under Assets/", null, "invalid_params");
            }
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                return ToolResult.Error("No TextureImporter found at '" + path + "'", new JObject { ["path"] = path }, "not_found");
            }
            int pageSize = ToolArgs.GetInt(args, "page_size", 512);
            if (pageSize < 1 || pageSize > 4096)
            {
                return ToolResult.Error("'page_size' must be between 1 and 4096", new JObject { ["page_size"] = pageSize }, "invalid_params");
            }
            int cursor = ToolArgs.GetInt(args, "cursor", 0);
            int totalSlices = importer.spritesheet != null ? importer.spritesheet.Length : 0;
            if (cursor < 0 || cursor > totalSlices)
            {
                return ToolResult.Error("'cursor' must be between 0 and " + totalSlices, new JObject { ["cursor"] = cursor }, "invalid_params");
            }
            int sourceW, sourceH;
            importer.GetSourceTextureWidthAndHeight(out sourceW, out sourceH);
            var slices = new JArray();
            for (int i = cursor; i < totalSlices && i < cursor + pageSize; i++)
            {
                SpriteMetaData meta = importer.spritesheet[i];
                slices.Add(new JObject
                {
                    ["name"] = meta.name,
                    ["x"] = (int)meta.rect.x,
                    ["y"] = (int)meta.rect.y,
                    ["width"] = (int)meta.rect.width,
                    ["height"] = (int)meta.rect.height
                });
            }
            int nextIndex = cursor + slices.Count;
            var data = new JObject
            {
                ["path"] = path,
                ["width"] = sourceW,
                ["height"] = sourceH,
                ["sprite_mode"] = importer.spriteImportMode.ToString(),
                ["pixels_per_unit"] = importer.spritePixelsPerUnit,
                ["filter_mode"] = importer.filterMode.ToString(),
                ["slice_count"] = totalSlices,
                ["slices"] = slices,
                ["next_cursor"] = nextIndex < totalSlices ? new JValue(nextIndex) : JValue.CreateNull(),
                ["total_slices"] = totalSlices,
                ["page_size"] = pageSize,
                ["cursor"] = cursor
            };
            string omittedReason = null;
            if (cursor > 0)
            {
                omittedReason = "The image is returned only on the first page. Request this path with cursor 0 if the image itself is needed.";
            }
            else
            {
                string fullPath = ToolHelpers.AssetPathToFullPath(path);
                if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                {
                    omittedReason = "No file on disk for '" + path + "'.";
                }
                else
                {
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    string mime = ext == ".png" ? "image/png" : ((ext == ".jpg" || ext == ".jpeg") ? "image/jpeg" : null);
                    if (mime == null)
                    {
                        omittedReason = "The source is a '" + ext + "' file; only PNG and JPEG sources are sent inline.";
                    }
                    else if (sourceW > MaxInlineSide || sourceH > MaxInlineSide)
                    {
                        omittedReason = "The " + sourceW + "x" + sourceH + " source is over " + MaxInlineSide + " px on a side.";
                    }
                    else
                    {
                        long size = new FileInfo(fullPath).Length;
                        long encoded = 4L * ((size + 2) / 3);
                        if (encoded > MaxInlinePayloadBytes)
                        {
                            omittedReason = "The " + size + "-byte source encodes above the " + MaxInlinePayloadBytes + "-byte inline limit.";
                        }
                        else
                        {
                            data["images"] = new JArray
                            {
                                new JObject
                                {
                                    ["mimeType"] = mime,
                                    ["data"] = Convert.ToBase64String(File.ReadAllBytes(fullPath)),
                                    ["width"] = sourceW,
                                    ["height"] = sourceH,
                                    ["label"] = Path.GetFileName(path)
                                }
                            };
                        }
                    }
                }
            }
            if (omittedReason != null)
            {
                data["image_omitted_reason"] = omittedReason;
            }
            return ToolResult.Success("Sprite sheet info", data);
        }

        private static JObject SliceSheet(JObject args)
        {
            string path = ReadAssetPath(args);
            if (path == null)
            {
                return ToolResult.Error("'path' is required for slice_sheet and must be under Assets/", null, "invalid_params");
            }
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                return ToolResult.Error("No TextureImporter found at '" + path + "'", new JObject { ["path"] = path }, "not_found");
            }
            int cols, rows, frameW, frameH;
            string gridError;
            if (!TryReadInt(args, "cols", 0, out cols, out gridError) ||
                !TryReadInt(args, "rows", 0, out rows, out gridError) ||
                !TryReadInt(args, "frame_width", 0, out frameW, out gridError) ||
                !TryReadInt(args, "frame_height", 0, out frameH, out gridError))
            {
                return ToolResult.Error(gridError, null, "invalid_params");
            }
            if (cols < 0 || rows < 0 || frameW < 0 || frameH < 0)
            {
                return ToolResult.Error("'cols', 'rows', 'frame_width' and 'frame_height' cannot be negative", null, "invalid_params");
            }
            if (cols <= 0 && frameW <= 0)
            {
                return ToolResult.Error("Either 'cols' (1 or more) or 'frame_width' is required", null, "invalid_params");
            }
            bool rowsGiven = ToolHelpers.Has(args, "rows");
            if (rowsGiven && rows == 0 && frameH <= 0)
            {
                return ToolResult.Error("'rows' must be 1 or more; pass 'frame_height' if the row count is unknown", null, "invalid_params");
            }
            if (!rowsGiven && frameH <= 0)
            {
                rows = 1;
            }
            FilterMode filterMode = FilterMode.Point;
            if (ToolHelpers.Has(args, "filter_mode"))
            {
                string filterText = ToolArgs.GetString(args, "filter_mode", string.Empty).ToLowerInvariant();
                switch (filterText)
                {
                    case "point": filterMode = FilterMode.Point; break;
                    case "bilinear": filterMode = FilterMode.Bilinear; break;
                    case "trilinear": filterMode = FilterMode.Trilinear; break;
                    default:
                        return ToolResult.Error("'filter_mode' must be point, bilinear or trilinear", new JObject { ["filter_mode"] = filterText }, "invalid_params");
                }
            }

            var warnings = new JArray();
            SpriteMetaData[] previousSheet = importer.spritesheet != null ? importer.spritesheet.ToArray() : new SpriteMetaData[0];
            TextureImporterType previousType = importer.textureType;
            TextureImporterNPOTScale previousNpot = importer.npotScale;
            SpriteImportMode previousMode = importer.spriteImportMode;
            FilterMode previousFilter = importer.filterMode;
            try
            {
                if (importer.textureType != TextureImporterType.Sprite || importer.npotScale != TextureImporterNPOTScale.None)
                {
                    importer.textureType = TextureImporterType.Sprite;
                    importer.npotScale = TextureImporterNPOTScale.None;
                    EditorUtility.SetDirty(importer);
                    importer.SaveAndReimport();
                }
                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (texture == null)
                {
                    RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter);
                    return ToolResult.Error("Could not load texture at '" + path + "'", new JObject { ["path"] = path }, "not_found");
                }
                int texW, texH;
                importer.GetSourceTextureWidthAndHeight(out texW, out texH);
                if (frameW <= 0) frameW = texW / Mathf.Max(1, cols);
                if (frameH <= 0) frameH = texH / Mathf.Max(1, rows);
                if (cols <= 0) cols = texW / Mathf.Max(1, frameW);
                if (rows <= 0) rows = texH / Mathf.Max(1, frameH);
                if (frameW <= 0 || frameH <= 0 || (long)cols * frameW > texW || (long)rows * frameH > texH)
                {
                    RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter);
                    return ToolResult.Error(
                        "A " + cols + "x" + rows + " grid of " + frameW + "x" + frameH + " frames does not fit inside the " + texW + "x" + texH + " texture",
                        new JObject { ["cols"] = cols, ["rows"] = rows, ["frame_width"] = frameW, ["frame_height"] = frameH, ["texture_width"] = texW, ["texture_height"] = texH },
                        "slice_out_of_bounds");
                }
                int uncoveredW = texW - cols * frameW;
                int uncoveredH = texH - rows * frameH;
                if (uncoveredW > 0 || uncoveredH > 0)
                {
                    warnings.Add(new JObject
                    {
                        ["code"] = "SLICE_GRID_REMAINDER",
                        ["message"] = "The grid covers " + (cols * frameW) + "x" + (rows * frameH) + " of a " + texW + "x" + texH + " texture, leaving " + uncoveredW + "px on the right and " + uncoveredH + "px at the bottom unused."
                    });
                }
                long totalFrames = (long)cols * rows;
                if (totalFrames > MaxFrames)
                {
                    RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter);
                    return ToolResult.Error("The grid works out to " + totalFrames + " frames, above the " + MaxFrames + "-frame limit", null, "slice_too_many_frames");
                }
                if (totalFrames <= 0)
                {
                    RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter);
                    return ToolResult.Error("The grid works out to 0 frames", null, "slice_empty");
                }
                string baseName = ToolArgs.GetString(args, "base_name", Path.GetFileNameWithoutExtension(path));
                var metas = new SpriteMetaData[(int)totalFrames];
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int i = r * cols + c;
                        metas[i] = new SpriteMetaData
                        {
                            name = baseName + "_" + i,
                            rect = new Rect(c * frameW, texH - (r + 1) * frameH, frameW, frameH),
                            pivot = new Vector2(0.5f, 0.5f),
                            alignment = 0
                        };
                    }
                }
                importer.spriteImportMode = SpriteImportMode.Multiple;
                importer.spritesheet = metas;
                importer.filterMode = filterMode;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
                int generated = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().Count();
                if (generated != totalFrames)
                {
                    RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter);
                    return ToolResult.Error(
                        "Unity accepted a " + cols + "x" + rows + " grid but generated " + generated + " of " + totalFrames + " sprites for '" + path + "'",
                        new JObject { ["generated"] = generated, ["expected"] = totalFrames },
                        "slice_not_generated");
                }
                HashSet<string> newNames = new HashSet<string>(metas.Select(m => m.name), StringComparer.Ordinal);
                string[] removed = previousSheet.Select(s => s.name).Where(n => !newNames.Contains(n)).ToArray();
                if (removed.Length > 0)
                {
                    warnings.Add(new JObject
                    {
                        ["code"] = "SLICE_REMOVED_FRAMES",
                        ["message"] = "This slice removed " + removed.Length + " existing frame name(s); clips that referenced them lose those frames.",
                        ["removed"] = new JArray(removed.Take(10))
                    });
                }
                return ToolResult.Success("Sprite sheet sliced", new JObject
                {
                    ["path"] = path,
                    ["cols"] = cols,
                    ["rows"] = rows,
                    ["frame_width"] = frameW,
                    ["frame_height"] = frameH,
                    ["total_frames"] = totalFrames,
                    ["filter_mode"] = filterMode.ToString(),
                    ["warnings"] = warnings
                });
            }
            catch (Exception ex)
            {
                try { RestoreImporter(importer, previousType, previousNpot, previousMode, previousSheet, previousFilter); }
                catch { }
                return ToolResult.Error("Sprite slicing failed: " + ex.Message, ToolHelpers.SerializeException(ex), "slice_failed");
            }
        }

        private static void RestoreImporter(TextureImporter importer, TextureImporterType type, TextureImporterNPOTScale npot, SpriteImportMode mode, SpriteMetaData[] sheet, FilterMode filter)
        {
            if (importer == null)
            {
                return;
            }
            bool changed = false;
            if (importer.textureType != type) { importer.textureType = type; changed = true; }
            if (importer.npotScale != npot) { importer.npotScale = npot; changed = true; }
            if (importer.spriteImportMode != mode) { importer.spriteImportMode = mode; changed = true; }
            if (!importer.spritesheet.SequenceEqual(sheet)) { importer.spritesheet = sheet; changed = true; }
            if (importer.filterMode != filter) { importer.filterMode = filter; changed = true; }
            if (changed)
            {
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
            }
        }

        private static JObject SetupClips(JObject args)
        {
            string path = ReadAssetPath(args);
            if (path == null)
            {
                return ToolResult.Error("'path' is required for setup_clips and must be under Assets/", null, "invalid_params");
            }
            List<Sprite> frames;
            string frameError;
            if (!LoadSheetSprites(path, out frames, out frameError))
            {
                return ToolResult.Error(frameError, new JObject { ["path"] = path }, "not_found");
            }
            if (frames.Count == 0)
            {
                return ToolResult.Error("No sprites found at '" + path + "'. Slice the sheet first.", new JObject { ["path"] = path }, "not_found");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            string outputDir = ToolArgs.GetString(args, "output_dir", null);
            if (string.IsNullOrEmpty(outputDir))
            {
                outputDir = Path.GetDirectoryName(path).Replace('\\', '/');
            }
            outputDir = ToolHelpers.NormalizeAssetPath(outputDir);
            if (outputDir == null)
            {
                return ToolResult.Error("'output_dir' must be an asset folder under Assets/", null, "invalid_path");
            }
            ToolHelpers.EnsureAssetFolder(outputDir);
            List<ClipDef> defs = ReadClipDefs(args, path, frames.Count);
            var warnings = new JArray();
            var built = new JArray();
            var clips = new List<ClipBuildResult>();
            foreach (ClipDef def in defs)
            {
                if (def.Start < 0 || def.End >= frames.Count || def.Start > def.End)
                {
                    warnings.Add(new JObject
                    {
                        ["code"] = "CLIP_RANGE_INVALID",
                        ["message"] = "Clip '" + def.Name + "' frame range " + def.Start + ".." + def.End + " is outside 0.." + (frames.Count - 1) + "; skipped."
                    });
                    continue;
                }
                string clipPath = outputDir.TrimEnd('/') + "/" + SanitizeFileName(def.Name) + ".anim";
                var result = new ClipBuildResult { Name = def.Name, Path = clipPath, Loop = def.Loop };
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath) != null)
                {
                    if (!overwrite)
                    {
                        warnings.Add(new JObject
                        {
                            ["code"] = "CLIP_EXISTS",
                            ["message"] = "Clip already exists at '" + clipPath + "'; skipped. Set overwrite=true to replace it.",
                            ["path"] = clipPath
                        });
                        result.Skipped = true;
                        clips.Add(result);
                        built.Add(new JObject
                        {
                            ["name"] = def.Name,
                            ["path"] = clipPath,
                            ["frame_count"] = def.End - def.Start + 1,
                            ["fps"] = def.Fps,
                            ["loop"] = def.Loop,
                            ["skipped"] = true
                        });
                        continue;
                    }
                    AssetDatabase.DeleteAsset(clipPath);
                }
                AnimationClip clip = BuildClip(def, frames);
                AssetDatabase.CreateAsset(clip, clipPath);
                result.Skipped = false;
                clips.Add(result);
                built.Add(new JObject
                {
                    ["name"] = def.Name,
                    ["path"] = clipPath,
                    ["frame_count"] = def.End - def.Start + 1,
                    ["fps"] = def.Fps,
                    ["loop"] = def.Loop,
                    ["skipped"] = false
                });
            }
            AssetDatabase.SaveAssets();
            int created = built.Count(c => !(c.Value<bool?>("skipped") ?? false));
            return ToolResult.Success("Created " + created + " animation clip(s)", new JObject
            {
                ["path"] = path,
                ["output_dir"] = outputDir,
                ["clips"] = built,
                ["warnings"] = warnings
            });
        }

        private static JObject SetupController(JObject args)
        {
            string controllerPath = ToolArgs.GetString(args, "controller_path", null);
            if (string.IsNullOrEmpty(controllerPath))
            {
                return ToolResult.Error("'controller_path' is required for setup_controller", null, "invalid_params");
            }
            JArray clipsToken = args["clips"] as JArray;
            if (clipsToken == null || clipsToken.Count == 0)
            {
                return ToolResult.Error("'clips' array with {name, path} entries is required", null, "invalid_params");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            var entries = new List<ControllerClipEntry>();
            var warnings = new JArray();
            foreach (JToken item in clipsToken)
            {
                JObject obj = item as JObject;
                if (obj == null)
                {
                    warnings.Add(new JObject { ["code"] = "CLIP_NOT_AN_OBJECT", ["message"] = "A clips entry is not an object; skipped." });
                    continue;
                }
                string name = obj.Value<string>("name");
                if (string.IsNullOrEmpty(name))
                {
                    warnings.Add(new JObject { ["code"] = "CLIP_NO_NAME", ["message"] = "A clips entry has no name; skipped." });
                    continue;
                }
                string clipPath = ToolHelpers.NormalizeAssetPath(obj.Value<string>("path"));
                if (clipPath == null)
                {
                    warnings.Add(new JObject { ["code"] = "CLIP_BAD_PATH", ["message"] = "Clip '" + name + "' path must stay under Assets/; skipped." });
                    continue;
                }
                AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                if (clip == null)
                {
                    warnings.Add(new JObject { ["code"] = "CLIP_NOT_FOUND", ["message"] = "Clip '" + name + "' not found at '" + clipPath + "'; skipped." });
                    continue;
                }
                entries.Add(new ControllerClipEntry { Name = name, Path = clipPath, Clip = clip, Category = Categorize(name) });
            }
            if (entries.Count == 0)
            {
                return ToolResult.Error("No valid clips loaded", new JObject { ["warnings"] = warnings }, "no_clips");
            }
            string normalizedController = ToolHelpers.NormalizeAssetPath(controllerPath.Trim());
            if (normalizedController == null)
            {
                return ToolResult.Error("'controller_path' must stay under Assets/ and cannot contain '..'", new JObject { ["controller_path"] = controllerPath }, "invalid_path");
            }
            if (!normalizedController.EndsWith(".controller", StringComparison.OrdinalIgnoreCase))
            {
                normalizedController += ".controller";
            }
            if (AssetDatabase.IsValidFolder(normalizedController) || Path.GetFileName(normalizedController) == ".controller")
            {
                return ToolResult.Error("'controller_path' must name a file under Assets/", new JObject { ["controller_path"] = controllerPath }, "invalid_params");
            }
            if (!overwrite && AssetDatabase.LoadAssetAtPath<AnimatorController>(normalizedController) != null)
            {
                return ToolResult.Error("Controller already exists at '" + normalizedController + "'. Set overwrite=true to replace it.", new JObject { ["controller_path"] = normalizedController }, "controller_exists");
            }
            ToolHelpers.EnsureAssetFolderForFile(normalizedController);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(normalizedController);
            if (controller == null || AssetDatabase.LoadAssetAtPath<AnimatorController>(normalizedController) != controller)
            {
                return ToolResult.Error("Unity did not write '" + normalizedController + "'", null, "controller_write_failed");
            }
            AnimatorStateMachine rootSm = controller.layers[0].stateMachine;
            List<ControllerClipEntry> locomotion = entries.Where(e => e.Category == SpriteAnimCategory.Locomotion).ToList();
            if (locomotion.Count > 0)
            {
                controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            }
            var triggerNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (ControllerClipEntry entry in entries)
            {
                if (entry.Category == SpriteAnimCategory.Trigger && triggerNames.Add(TriggerName(entry.Name)))
                {
                    controller.AddParameter(TriggerName(entry.Name), AnimatorControllerParameterType.Trigger);
                }
            }
            AnimatorState idleState = null;
            foreach (ControllerClipEntry idle in entries.Where(e => e.Category == SpriteAnimCategory.Idle))
            {
                if (idleState == null)
                {
                    idleState = rootSm.AddState("Idle");
                    idleState.motion = idle.Clip;
                    rootSm.defaultState = idleState;
                }
                else
                {
                    warnings.Add(new JObject { ["code"] = "IDLE_CLIP_UNUSED", ["message"] = "Clip '" + idle.Name + "' is also idle; only the first idle clip becomes the Idle state." });
                }
            }
            AnimatorState locomotionState = null;
            if (locomotion.Count == 1)
            {
                AnimatorState state = rootSm.AddState(locomotion[0].Name);
                state.motion = locomotion[0].Clip;
                locomotionState = state;
                if (rootSm.defaultState == null)
                {
                    rootSm.defaultState = state;
                }
                if (idleState != null)
                {
                    ConnectSpeedTransitions(idleState, state);
                }
            }
            else if (locomotion.Count > 1)
            {
                AnimatorState blendState = rootSm.AddState("Locomotion");
                var blendTree = new BlendTree
                {
                    name = "LocomotionTree",
                    blendType = BlendTreeType.Simple1D,
                    blendParameter = "Speed",
                    useAutomaticThresholds = false
                };
                AssetDatabase.AddObjectToAsset(blendTree, normalizedController);
                foreach (ControllerClipEntry entry in locomotion.OrderBy(e => e.BlendValue))
                {
                    blendTree.AddChild(entry.Clip, entry.BlendValue);
                }
                blendState.motion = blendTree;
                locomotionState = blendState;
                if (rootSm.defaultState == null)
                {
                    rootSm.defaultState = blendState;
                }
                if (idleState != null)
                {
                    ConnectSpeedTransitions(idleState, blendState);
                }
            }
            var triggerOwners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ControllerClipEntry entry in entries.Where(e => e.Category == SpriteAnimCategory.Trigger))
            {
                AnimatorState state = rootSm.AddState(entry.Name);
                state.motion = entry.Clip;
                string trigger = TriggerName(entry.Name);
                if (triggerOwners.ContainsKey(trigger))
                {
                    warnings.Add(new JObject
                    {
                        ["code"] = "TRIGGER_SHARED",
                        ["message"] = "Clips '" + triggerOwners[trigger] + "' and '" + entry.Name + "' share trigger '" + trigger + "'; only the first has an Any State transition."
                    });
                }
                else
                {
                    triggerOwners[trigger] = entry.Name;
                    AnimatorStateTransition transition = rootSm.AddAnyStateTransition(state);
                    transition.AddCondition(AnimatorConditionMode.If, 0f, trigger);
                    transition.hasExitTime = false;
                    transition.duration = 0f;
                    transition.canTransitionToSelf = true;
                }
                AnimatorState exitTarget = idleState ?? locomotionState;
                if (exitTarget != null && !entry.Loop && !IsTerminalName(entry.Name))
                {
                    AnimatorStateTransition exit = state.AddTransition(exitTarget);
                    exit.hasExitTime = true;
                    exit.exitTime = 1f;
                    exit.hasFixedDuration = false;
                    exit.duration = 0f;
                }
            }
            foreach (ControllerClipEntry entry in entries.Where(e => e.Category == SpriteAnimCategory.Generic))
            {
                AnimatorState state = rootSm.AddState(entry.Name);
                state.motion = entry.Clip;
                if (rootSm.defaultState == null)
                {
                    rootSm.defaultState = state;
                }
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Animator controller created", new JObject
            {
                ["controller_path"] = normalizedController,
                ["state_count"] = rootSm.states.Length,
                ["warnings"] = warnings
            });
        }

        private static JObject FullSetup(JObject args)
        {
            string path = ReadAssetPath(args);
            if (path == null)
            {
                return ToolResult.Error("'path' is required for full_setup and must be under Assets/", null, "invalid_params");
            }
            JObject work = (JObject)args.DeepClone();
            bool hasClips = args["clips"] is JArray && ((JArray)args["clips"]).Count > 0;
            if (!hasClips)
            {
                string defaultName = ToolArgs.GetString(args, "animation_name", Path.GetFileNameWithoutExtension(path));
                work["clips"] = new JArray
                {
                    new JObject { ["name"] = defaultName }
                };
            }
            JObject slice = SliceSheet(work);
            if (!ToolResult.IsSuccess(slice))
            {
                return slice;
            }
            JObject clipResult = SetupClips(work);
            if (!ToolResult.IsSuccess(clipResult))
            {
                return ToolResult.Error("full_setup failed at setup_clips: " + clipResult.Value<string>("message"), clipResult, clipResult.Value<string>("code") ?? "setup_clips_failed");
            }
            string outputDir = ToolArgs.GetString(args, "output_dir", null);
            if (string.IsNullOrEmpty(outputDir))
            {
                outputDir = Path.GetDirectoryName(path).Replace('\\', '/');
            }
            string controllerPath = ToolArgs.GetString(args, "controller_path", null);
            if (string.IsNullOrEmpty(controllerPath))
            {
                controllerPath = outputDir.TrimEnd('/') + "/" + Path.GetFileNameWithoutExtension(path) + "_Controller.controller";
            }
            JObject controllerWork = (JObject)work.DeepClone();
            JArray builtClips = clipResult.SelectToken("data.clips") as JArray;
            var clipDefs = new JArray();
            if (builtClips != null)
            {
                foreach (JToken item in builtClips)
                {
                    JObject clipObj = item as JObject;
                    if (clipObj == null)
                    {
                        continue;
                    }
                    clipDefs.Add(new JObject
                    {
                        ["name"] = clipObj.Value<string>("name"),
                        ["path"] = clipObj.Value<string>("path")
                    });
                }
            }
            controllerWork["clips"] = clipDefs;
            controllerWork["controller_path"] = controllerPath;
            JObject controllerResult = SetupController(controllerWork);
            if (!ToolResult.IsSuccess(controllerResult))
            {
                return ToolResult.Error("full_setup failed at setup_controller: " + controllerResult.Value<string>("message"), controllerResult, controllerResult.Value<string>("code") ?? "setup_controller_failed");
            }
            JObject data = new JObject
            {
                ["path"] = path,
                ["slice"] = slice["data"],
                ["clips"] = clipResult["data"],
                ["controller"] = controllerResult["data"],
                ["steps"] = new JArray
                {
                    new JObject { ["step"] = "slice", ["success"] = true },
                    new JObject { ["step"] = "clips", ["success"] = true },
                    new JObject { ["step"] = "controller", ["success"] = true }
                }
            };
            if (ToolArgs.GetBool(args, "add_to_scene", false))
            {
                string targetName = ToolArgs.GetString(args, "scene_target", null);
                if (string.IsNullOrEmpty(targetName))
                {
                    return ToolResult.Error("full_setup failed at add_to_scene: 'scene_target' is required when add_to_scene=true", data, "scene_target_required");
                }
                List<GameObject> matches = ToolHelpers.FindSceneGameObjects(true)
                    .Where(g => string.Equals(g.name, targetName, StringComparison.Ordinal) || string.Equals(ToolHelpers.GetTransformPath(g.transform), targetName, StringComparison.Ordinal))
                    .ToList();
                if (matches.Count != 1)
                {
                    return ToolResult.Error("full_setup failed at add_to_scene: expected exactly one GameObject matching '" + targetName + "', found " + matches.Count, data, "scene_target_not_found");
                }
                GameObject target = matches[0];
                AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerResult.SelectToken("data.controller_path").Value<string>());
                Animator animator = target.GetComponent<Animator>();
                if (animator == null)
                {
                    animator = Undo.AddComponent<Animator>(target);
                }
                animator.runtimeAnimatorController = controller;
                if (target.GetComponent<SpriteRenderer>() == null)
                {
                    Undo.AddComponent<SpriteRenderer>(target);
                    ((JArray)data["steps"]).Add(new JObject { ["step"] = "add_to_scene", ["warning"] = "SCENE_SPRITE_RENDERER_ADDED" });
                }
                EditorUtility.SetDirty(animator);
                ToolHelpers.MarkSceneDirty();
                data["scene_target"] = ToolHelpers.GetTransformPath(target.transform);
            }
            return ToolResult.Success("Full sprite setup complete", data);
        }

        private static AnimationClip BuildClip(ClipDef def, List<Sprite> frames)
        {
            var clip = new AnimationClip { frameRate = def.Fps };
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = def.Loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            int count = def.End - def.Start + 1;
            var keys = new ObjectReferenceKeyframe[count];
            for (int i = 0; i < count; i++)
            {
                keys[i] = new ObjectReferenceKeyframe
                {
                    time = i / (float)def.Fps,
                    value = frames[def.Start + i]
                };
            }
            EditorCurveBinding binding = EditorCurveBinding.PPtrCurve(string.Empty, typeof(SpriteRenderer), "m_Sprite");
            AnimationUtility.SetObjectReferenceCurve(clip, binding, keys);
            return clip;
        }

        private static bool LoadSheetSprites(string path, out List<Sprite> frames, out string error)
        {
            frames = new List<Sprite>();
            error = null;
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                error = "No TextureImporter found at '" + path + "'";
                return false;
            }
            List<Sprite> all = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().ToList();
            var byName = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (Sprite sprite in all)
            {
                if (!byName.ContainsKey(sprite.name))
                {
                    byName[sprite.name] = sprite;
                }
            }
            List<Sprite> ordered = new List<Sprite>();
            if (importer.spritesheet != null)
            {
                foreach (SpriteMetaData meta in importer.spritesheet)
                {
                    Sprite sprite;
                    if (byName.TryGetValue(meta.name, out sprite))
                    {
                        ordered.Add(sprite);
                    }
                }
            }
            frames = ordered.Count > 0 ? ordered : all;
            return true;
        }

        private static List<ClipDef> ReadClipDefs(JObject args, string sheetPath, int frameCount)
        {
            var defs = new List<ClipDef>();
            JArray clipsToken = args["clips"] as JArray;
            if (clipsToken != null && clipsToken.Count > 0)
            {
                foreach (JToken item in clipsToken)
                {
                    JObject obj = item as JObject;
                    if (obj == null)
                    {
                        continue;
                    }
                    string name = obj.Value<string>("name");
                    if (string.IsNullOrEmpty(name))
                    {
                        name = Path.GetFileNameWithoutExtension(sheetPath);
                    }
                    int start = ReadClipInt(obj, "start_frame", 0);
                    int end = ReadClipInt(obj, "end_frame", frameCount - 1);
                    float fps = 12f;
                    JToken fpsToken = obj["fps"];
                    if (fpsToken != null)
                    {
                        try { fps = fpsToken.Value<float>(); } catch { fps = 12f; }
                    }
                    if (fps <= 0f)
                    {
                        fps = 12f;
                    }
                    bool loop = NameLoops(name);
                    JToken loopToken = obj["loop"];
                    if (loopToken != null && loopToken.Type != JTokenType.Null)
                    {
                        try { loop = loopToken.Value<bool>(); } catch { }
                    }
                    defs.Add(new ClipDef { Name = name, Start = start, End = end, Fps = fps, Loop = loop });
                }
            }
            if (defs.Count == 0)
            {
                string name = ToolArgs.GetString(args, "animation_name", Path.GetFileNameWithoutExtension(sheetPath));
                defs.Add(new ClipDef { Name = name, Start = 0, End = frameCount - 1, Fps = 12f, Loop = NameLoops(name) });
            }
            return defs;
        }

        private static int ReadClipInt(JObject obj, string key, int defaultValue)
        {
            JToken token = obj[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return defaultValue;
            }
            try { return token.Value<int>(); }
            catch
            {
                try { return Mathf.RoundToInt(token.Value<float>()); }
                catch { return defaultValue; }
            }
        }

        private static bool TryReadInt(JObject args, string key, int defaultValue, out int value, out string error)
        {
            value = defaultValue;
            error = null;
            if (args == null || !args.ContainsKey(key) || args[key] == null || args[key].Type == JTokenType.Null)
            {
                return true;
            }
            try
            {
                value = args[key].Value<int>();
                return true;
            }
            catch
            {
                try
                {
                    value = Mathf.RoundToInt(args[key].Value<float>());
                    return true;
                }
                catch
                {
                    error = "'" + key + "' must be a whole number";
                    return false;
                }
            }
        }

        private static string ReadAssetPath(JObject args)
        {
            string path = ToolArgs.GetString(args, "path", null);
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            return ToolHelpers.NormalizeAssetPath(path);
        }

        private static bool NameLoops(string name)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            return lower.Contains("idle") || lower.Contains("walk") || lower.Contains("run") || lower.Contains("stand") || lower.Contains("float") || lower.Contains("hover");
        }

        private static bool IsTerminalName(string name)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            return lower.Contains("death") || lower.Contains("die") || lower.Contains("dead") || lower.Contains("defeat");
        }

        private static string TriggerName(string name)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("jump") || lower.Contains("leap")) return "Jump";
            if (lower.Contains("hurt") || lower.Contains("damage") || lower.Contains("hit") || lower.Contains("pain")) return "Hurt";
            if (lower.Contains("attack") || lower.Contains("slash") || lower.Contains("punch") || lower.Contains("shoot") || lower.Contains("cast") || lower.Contains("kick") || lower.Contains("strike")) return "Attack";
            return name ?? "Trigger";
        }

        private static SpriteAnimCategory Categorize(string name)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("idle") || lower.Contains("stand"))
            {
                return SpriteAnimCategory.Idle;
            }
            if (lower.Contains("walk"))
            {
                return SpriteAnimCategory.Locomotion;
            }
            if (lower.Contains("run"))
            {
                return SpriteAnimCategory.Locomotion;
            }
            if (lower.Contains("jump") || lower.Contains("attack") || lower.Contains("slash") || lower.Contains("punch") ||
                lower.Contains("shoot") || lower.Contains("cast") || lower.Contains("hurt") || lower.Contains("damage") ||
                lower.Contains("hit") || lower.Contains("death") || lower.Contains("die") || lower.Contains("kick") || lower.Contains("strike"))
            {
                return SpriteAnimCategory.Trigger;
            }
            return SpriteAnimCategory.Generic;
        }

        private static void ConnectSpeedTransitions(AnimatorState idle, AnimatorState locomotion)
        {
            AnimatorStateTransition toLocomotion = idle.AddTransition(locomotion);
            toLocomotion.AddCondition(AnimatorConditionMode.Greater, 0.1f, "Speed");
            toLocomotion.hasExitTime = false;
            toLocomotion.duration = 0f;
            AnimatorStateTransition toIdle = locomotion.AddTransition(idle);
            toIdle.AddCondition(AnimatorConditionMode.Less, 0.1f, "Speed");
            toIdle.hasExitTime = false;
            toIdle.duration = 0f;
        }

        private static string SanitizeFileName(string name)
        {
            string result = string.IsNullOrWhiteSpace(name) ? "clip" : name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                result = result.Replace(c, '_');
            }
            return result;
        }

        private sealed class ClipDef
        {
            public string Name;
            public int Start;
            public int End;
            public float Fps;
            public bool Loop;
        }

        private sealed class ClipBuildResult
        {
            public string Name;
            public string Path;
            public bool Loop;
            public bool Skipped;
        }

        private enum SpriteAnimCategory
        {
            Idle,
            Locomotion,
            Trigger,
            Generic
        }

        private sealed class ControllerClipEntry
        {
            public string Name;
            public string Path;
            public AnimationClip Clip;
            public SpriteAnimCategory Category;
            public bool Loop => NameLoops(Name);

            public float BlendValue
            {
                get
                {
                    string lower = (Name ?? string.Empty).ToLowerInvariant();
                    if (lower.Contains("run")) return 2f;
                    if (lower.Contains("walk")) return 1f;
                    return 1f;
                }
            }
        }
    }
}
