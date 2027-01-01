using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class AnimationTools
    {
        [McpTool("manage_animation", Description = "Create and inspect animation clips, curves, animator controllers, states and assign controllers to Animators.", Groups = new[] { "animation" })]
        public static JObject manage_animation(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create_clip":
                    return CreateClip(args);
                case "add_curve":
                    return AddCurve(args);
                case "get_clip_info":
                    return GetClipInfo(args);
                case "list_clips":
                    return ListClips(args);
                case "create_controller":
                    return CreateController(args);
                case "add_state":
                    return AddState(args);
                case "list_states":
                    return ListStates(args);
                case "add_parameter":
                    return AddParameter(args);
                case "list_parameters":
                    return ListParameters(args);
                case "add_transition":
                    return AddTransition(args);
                case "get_controller_info":
                    return GetControllerInfo(args);
                case "assign_animator":
                    return AssignAnimator(args);
                default:
                    return ToolResult.Error("Unknown action for manage_animation: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_animation_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create and inspect animation clips, controllers, states, parameters and transitions.",
                new[] { "create_clip", "add_curve", "get_clip_info", "list_clips", "create_controller", "add_state", "list_states", "add_parameter", "list_parameters", "add_transition", "get_controller_info", "assign_animator" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path (Assets/.../*.anim or *.controller)")),
                ToolSchemaBuilder.Prop("clip", ToolSchemaBuilder.String("AnimationClip asset path for add_state")),
                ToolSchemaBuilder.Prop("controller", ToolSchemaBuilder.String("AnimatorController asset path for controller actions")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Clip/state/parameter name")),
                ToolSchemaBuilder.Prop("loop", ToolSchemaBuilder.Boolean("Loop the animation clip")),
                ToolSchemaBuilder.Prop("frameRate", ToolSchemaBuilder.Number("Clip frame rate (default 30)")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing asset")),
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("GameObject path for assign_animator")),
                ToolSchemaBuilder.Prop("targetPath", ToolSchemaBuilder.String("Transform path relative to the animated root for add_curve (empty for root)")),
                ToolSchemaBuilder.Prop("property", ToolSchemaBuilder.String("Curve property, e.g. localPosition.x, localScale.y, m_LocalPosition.z")),
                ToolSchemaBuilder.Prop("times", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Keyframe times in seconds")),
                ToolSchemaBuilder.Prop("values", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Keyframe values (same length as times)")),
                ToolSchemaBuilder.Prop("state", ToolSchemaBuilder.String("State name for add_state")),
                ToolSchemaBuilder.Prop("makeDefault", ToolSchemaBuilder.Boolean("Make the added state the default state")),
                ToolSchemaBuilder.Prop("parameters", ToolSchemaBuilder.Array(
                    ToolSchemaBuilder.ObjectSchema("Controller parameter",
                        ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Parameter name")),
                        ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("Parameter type", "float", "int", "bool", "trigger"))),
                    "Controller parameters for create_controller")),
                ToolSchemaBuilder.Prop("parameterType", ToolSchemaBuilder.String("Parameter type for add_parameter", "float", "int", "bool", "trigger")),
                ToolSchemaBuilder.Prop("defaultValue", ToolSchemaBuilder.Freeform("Default value for add_parameter (number or bool)")),
                ToolSchemaBuilder.Prop("fromState", ToolSchemaBuilder.String("Source state name for add_transition (use 'any' for Any State)")),
                ToolSchemaBuilder.Prop("toState", ToolSchemaBuilder.String("Destination state name for add_transition")),
                ToolSchemaBuilder.Prop("duration", ToolSchemaBuilder.Number("Transition duration in seconds (default 0.1)")),
                ToolSchemaBuilder.Prop("exitTime", ToolSchemaBuilder.Number("Transition exit time (default 0.75)")),
                ToolSchemaBuilder.Prop("hasExitTime", ToolSchemaBuilder.Boolean("Whether the transition has an exit time (default true unless conditions are given)")),
                ToolSchemaBuilder.Prop("hasFixedDuration", ToolSchemaBuilder.Boolean("Whether duration is in seconds (default true)")),
                ToolSchemaBuilder.Prop("offset", ToolSchemaBuilder.Number("Transition offset (default 0)")),
                ToolSchemaBuilder.Prop("conditions", ToolSchemaBuilder.Array(
                    ToolSchemaBuilder.ObjectSchema("Transition condition",
                        ToolSchemaBuilder.Prop("parameter", ToolSchemaBuilder.String("Animator parameter name")),
                        ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("Condition mode", "If", "IfNot", "Greater", "Less", "Equals", "NotEqual")),
                        ToolSchemaBuilder.Prop("threshold", ToolSchemaBuilder.Number("Condition threshold (default 0)")),
                        ToolSchemaBuilder.Prop("param", ToolSchemaBuilder.String("Alias for parameter"))),
                    "Transition conditions")),
                ToolSchemaBuilder.Prop("conditionParameter", ToolSchemaBuilder.String("Single condition parameter (shorthand)")),
                ToolSchemaBuilder.Prop("conditionMode", ToolSchemaBuilder.String("Single condition mode (shorthand)")),
                ToolSchemaBuilder.Prop("conditionThreshold", ToolSchemaBuilder.Number("Single condition threshold (shorthand)")),
                ToolSchemaBuilder.Prop("layer", ToolSchemaBuilder.Integer("Layer index for controller actions (default 0)")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder for list_clips (default Assets)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Max results for list_clips (default 100)")));
        }

        private static JObject CreateClip(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid clip path; expected Assets/.../*.anim", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid clip path", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Animation clip already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            float frameRate = ToolHelpers.GetFloat(args, "frameRate", 30f);
            if (frameRate <= 0f)
            {
                frameRate = 30f;
            }
            var clip = new AnimationClip { frameRate = frameRate, name = Path.GetFileNameWithoutExtension(assetPath) };
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = ToolArgs.GetBool(args, "loop", false);
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            ToolHelpers.EnsureAssetFolderForFile(assetPath);
            if (File.Exists(fullPath))
            {
                AssetDatabase.DeleteAsset(assetPath);
            }
            AssetDatabase.CreateAsset(clip, assetPath);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            AnimationClip loaded = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
            return ToolResult.Success("Animation clip created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["name"] = loaded != null ? loaded.name : clip.name,
                ["frameRate"] = frameRate,
                ["loop"] = settings.loopTime,
                ["length"] = loaded != null ? loaded.length : 0f
            });
        }

        private static JObject AddCurve(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid clip path; expected Assets/.../*.anim", null, "invalid_path");
            }
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
            if (clip == null)
            {
                return ToolResult.Error("Animation clip not found: " + assetPath, null, "not_found");
            }
            string property = ToolArgs.GetString(args, "property", null);
            if (string.IsNullOrEmpty(property))
            {
                return ToolResult.Error("Missing required argument: property", null, "invalid_params");
            }
            string boundProperty;
            if (!TryMapProperty(property.Trim(), out boundProperty))
            {
                return ToolResult.Error("Unsupported curve property: " + property + " (use localPosition.x/y/z, localScale.x/y/z or a raw m_* Transform property)", null, "invalid_params");
            }
            JArray times = args != null ? args["times"] as JArray : null;
            JArray values = args != null ? args["values"] as JArray : null;
            if (times == null || values == null || times.Count == 0 || times.Count != values.Count)
            {
                return ToolResult.Error("times and values must be non-empty arrays of equal length", null, "invalid_params");
            }
            var keys = new List<Keyframe>(times.Count);
            float previousTime = float.NegativeInfinity;
            for (int i = 0; i < times.Count; i++)
            {
                float t = times[i].Value<float>();
                float v = values[i].Value<float>();
                if (t < previousTime)
                {
                    return ToolResult.Error("times must be sorted in ascending order (index " + i + ")", null, "invalid_params");
                }
                previousTime = t;
                keys.Add(new Keyframe(t, v));
            }
            string relativePath = ToolArgs.GetString(args, "targetPath", string.Empty) ?? string.Empty;
            relativePath = relativePath.Replace('\\', '/').Trim('/');
            AnimationCurve curve = new AnimationCurve(keys.ToArray());
            clip.SetCurve(relativePath, typeof(Transform), boundProperty, curve);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Curve added to " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["targetPath"] = relativePath,
                ["property"] = boundProperty,
                ["keyCount"] = keys.Count,
                ["length"] = clip.length,
                ["curveCount"] = AnimationUtility.GetCurveBindings(clip).Length
            });
        }

        private static bool TryMapProperty(string property, out string boundProperty)
        {
            boundProperty = null;
            if (property.StartsWith("m_", StringComparison.Ordinal))
            {
                boundProperty = property;
                return true;
            }
            string[] parts = property.Split('.');
            if (parts.Length != 2 || parts[1].Length == 0)
            {
                return false;
            }
            string axis = parts[1];
            if (axis != "x" && axis != "y" && axis != "z" && axis != "w")
            {
                return false;
            }
            switch (parts[0])
            {
                case "localPosition":
                case "position":
                    boundProperty = "m_LocalPosition." + axis;
                    return true;
                case "localScale":
                case "scale":
                    boundProperty = "m_LocalScale." + axis;
                    return true;
                default:
                    return false;
            }
        }

        private static JObject GetClipInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
            if (clip == null)
            {
                return ToolResult.Error("Animation clip not found: " + assetPath, null, "not_found");
            }
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            var curves = new JArray();
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                var keys = new JArray();
                if (curve != null)
                {
                    for (int i = 0; i < curve.length && i < 200; i++)
                    {
                        Keyframe key = curve[i];
                        keys.Add(new JObject { ["time"] = key.time, ["value"] = key.value });
                    }
                }
                curves.Add(new JObject
                {
                    ["path"] = binding.path,
                    ["type"] = binding.type != null ? binding.type.Name : null,
                    ["propertyName"] = binding.propertyName,
                    ["keyCount"] = curve != null ? curve.length : 0,
                    ["keys"] = keys
                });
            }
            var events = new JArray();
            foreach (AnimationEvent evt in AnimationUtility.GetAnimationEvents(clip))
            {
                events.Add(new JObject
                {
                    ["time"] = evt.time,
                    ["functionName"] = evt.functionName,
                    ["stringParameter"] = evt.stringParameter,
                    ["floatParameter"] = evt.floatParameter,
                    ["intParameter"] = evt.intParameter
                });
            }
            return ToolResult.Success("Animation clip info", new JObject
            {
                ["path"] = assetPath,
                ["name"] = clip.name,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["length"] = clip.length,
                ["frameRate"] = clip.frameRate,
                ["isLooping"] = settings.loopTime,
                ["isLegacy"] = clip.legacy,
                ["empty"] = clip.empty,
                ["wrapMode"] = clip.wrapMode.ToString(),
                ["startTime"] = settings.startTime,
                ["stopTime"] = settings.stopTime,
                ["curveCount"] = curves.Count,
                ["curves"] = curves,
                ["eventCount"] = events.Count,
                ["events"] = events
            });
        }

        private static JObject ListClips(JObject args)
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
            if (limit > 1000)
            {
                limit = 1000;
            }
            string[] guids = AssetDatabase.FindAssets("t:AnimationClip", new[] { normalizedFolder });
            List<string> paths = guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(paths[i]);
                items.Add(new JObject
                {
                    ["path"] = paths[i],
                    ["name"] = clip != null ? clip.name : Path.GetFileName(paths[i]),
                    ["length"] = clip != null ? clip.length : 0f,
                    ["frameRate"] = clip != null ? clip.frameRate : 0f,
                    ["guid"] = AssetDatabase.AssetPathToGUID(paths[i])
                });
            }
            return ToolResult.Success("Found " + paths.Count + " clip(s)", new JObject
            {
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["clips"] = items
            });
        }

        private static JObject CreateController(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".controller", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid controller path; expected Assets/.../*.controller", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid controller path", null, "invalid_path");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            if (File.Exists(fullPath) && !overwrite)
            {
                return ToolResult.Error("Animator controller already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            ToolHelpers.EnsureAssetFolderForFile(assetPath);
            if (File.Exists(fullPath))
            {
                AssetDatabase.DeleteAsset(assetPath);
            }
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(assetPath);
            if (controller == null)
            {
                return ToolResult.Error("Failed to create animator controller: " + assetPath, null, "exception");
            }
            var addedParameters = new JArray();
            JArray parameters = args != null ? args["parameters"] as JArray : null;
            if (parameters != null)
            {
                foreach (JToken item in parameters)
                {
                    JObject paramObj = item as JObject;
                    if (paramObj == null)
                    {
                        continue;
                    }
                    string paramName = ToolArgs.GetString(paramObj, "name", null);
                    string paramType = (ToolArgs.GetString(paramObj, "type", "float") ?? "float").Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(paramName))
                    {
                        continue;
                    }
                    AnimatorControllerParameterType type;
                    switch (paramType)
                    {
                        case "float": type = AnimatorControllerParameterType.Float; break;
                        case "int":
                        case "integer": type = AnimatorControllerParameterType.Int; break;
                        case "bool":
                        case "boolean": type = AnimatorControllerParameterType.Bool; break;
                        case "trigger": type = AnimatorControllerParameterType.Trigger; break;
                        default: type = AnimatorControllerParameterType.Float; break;
                    }
                    controller.AddParameter(paramName, type);
                    addedParameters.Add(new JObject { ["name"] = paramName, ["type"] = type.ToString() });
                }
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Animator controller created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["layerCount"] = controller.layers.Length,
                ["parameterCount"] = controller.parameters.Length,
                ["parameters"] = addedParameters
            });
        }

        private static JObject AddState(JObject args)
        {
            string controllerPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "controller", ToolArgs.GetString(args, "path", null)));
            if (controllerPath == null)
            {
                return ToolResult.Error("Missing or invalid controller path", null, "invalid_path");
            }
            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
            {
                return ToolResult.Error("Animator controller not found: " + controllerPath, null, "not_found");
            }
            if (controller.layers == null || controller.layers.Length == 0)
            {
                return ToolResult.Error("Animator controller has no layers", null, "invalid_state");
            }
            string stateName = ToolArgs.GetString(args, "state", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(stateName))
            {
                return ToolResult.Error("Missing required argument: state", null, "invalid_params");
            }
            string clipPath = ToolArgs.GetString(args, "clip", null);
            AnimationClip clip = null;
            if (!string.IsNullOrEmpty(clipPath))
            {
                string normalizedClip = ToolHelpers.NormalizeAssetPath(clipPath);
                clip = normalizedClip != null ? AssetDatabase.LoadAssetAtPath<AnimationClip>(normalizedClip) : null;
                if (clip == null)
                {
                    return ToolResult.Error("Animation clip not found: " + clipPath, null, "not_found");
                }
            }
            AnimatorStateMachine stateMachine = controller.layers[0].stateMachine;
            if (stateMachine == null)
            {
                return ToolResult.Error("Base layer state machine not found", null, "invalid_state");
            }
            ChildAnimatorState[] existing = stateMachine.states;
            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i].state != null && string.Equals(existing[i].state.name, stateName, StringComparison.Ordinal))
                {
                    return ToolResult.Error("State already exists: " + stateName, new JObject { ["state"] = stateName }, "already_exists");
                }
            }
            AnimatorState state = stateMachine.AddState(stateName, new Vector3(300f * existing.Length, 100f, 0f));
            if (clip != null)
            {
                state.motion = clip;
            }
            bool makeDefault = ToolArgs.GetBool(args, "makeDefault", false);
            if (makeDefault)
            {
                stateMachine.defaultState = state;
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("State added to " + controllerPath, new JObject
            {
                ["controller"] = controllerPath,
                ["state"] = state.name,
                ["clip"] = clip != null ? AssetDatabase.GetAssetPath(clip) : null,
                ["isDefault"] = stateMachine.defaultState == state
            });
        }

        private static JObject AssignAnimator(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string controllerPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "controller", ToolArgs.GetString(args, "path", null)));
            if (controllerPath == null)
            {
                return ToolResult.Error("Missing or invalid controller path", null, "invalid_path");
            }
            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
            {
                return ToolResult.Error("Animator controller not found: " + controllerPath, null, "not_found");
            }
            Animator animator = go.GetComponent<Animator>();
            bool added = false;
            if (animator == null)
            {
                animator = Undo.AddComponent<Animator>(go);
                added = true;
            }
            Undo.RecordObject(animator, "Assign Animator Controller");
            animator.runtimeAnimatorController = controller;
            EditorUtility.SetDirty(animator);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Animator controller assigned", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["controller"] = controllerPath,
                ["addedAnimator"] = added
            });
        }

        private static AnimatorController ResolveController(JObject args, out string controllerPath, out JObject error)
        {
            error = null;
            controllerPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "controller", ToolArgs.GetString(args, "path", null)));
            if (controllerPath == null)
            {
                error = ToolResult.Error("Missing or invalid controller path", null, "invalid_path");
                return null;
            }
            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
            {
                error = ToolResult.Error("Animator controller not found: " + controllerPath, null, "not_found");
                return null;
            }
            return controller;
        }

        private static AnimatorStateMachine GetLayerStateMachine(AnimatorController controller, int layerIndex)
        {
            if (controller.layers == null || layerIndex < 0 || layerIndex >= controller.layers.Length)
            {
                return null;
            }
            return controller.layers[layerIndex].stateMachine;
        }

        private static JArray ParametersToJson(AnimatorControllerParameter[] parameters)
        {
            var list = new JArray();
            if (parameters == null)
            {
                return list;
            }
            for (int i = 0; i < parameters.Length; i++)
            {
                AnimatorControllerParameter p = parameters[i];
                var item = new JObject
                {
                    ["name"] = p.name,
                    ["type"] = p.type.ToString()
                };
                switch (p.type)
                {
                    case AnimatorControllerParameterType.Float:
                        item["defaultValue"] = p.defaultFloat;
                        break;
                    case AnimatorControllerParameterType.Int:
                        item["defaultValue"] = p.defaultInt;
                        break;
                    case AnimatorControllerParameterType.Bool:
                    case AnimatorControllerParameterType.Trigger:
                        item["defaultValue"] = p.defaultBool;
                        break;
                }
                list.Add(item);
            }
            return list;
        }

        private static JObject ListParameters(JObject args)
        {
            string controllerPath;
            JObject error;
            AnimatorController controller = ResolveController(args, out controllerPath, out error);
            if (controller == null)
            {
                return error;
            }
            JArray parameters = ParametersToJson(controller.parameters);
            return ToolResult.Success("Controller parameters", new JObject
            {
                ["controller"] = controllerPath,
                ["count"] = parameters.Count,
                ["parameters"] = parameters
            });
        }

        private static JObject AddParameter(JObject args)
        {
            string controllerPath;
            JObject error;
            AnimatorController controller = ResolveController(args, out controllerPath, out error);
            if (controller == null)
            {
                return error;
            }
            string paramName = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "parameter", null));
            if (string.IsNullOrWhiteSpace(paramName))
            {
                return ToolResult.Error("Missing required argument: name", null, "invalid_params");
            }
            paramName = paramName.Trim();
            AnimatorControllerParameter[] existing = controller.parameters ?? new AnimatorControllerParameter[0];
            for (int i = 0; i < existing.Length; i++)
            {
                if (string.Equals(existing[i].name, paramName, StringComparison.Ordinal))
                {
                    return ToolResult.Error("Parameter already exists: " + paramName, new JObject { ["parameter"] = paramName }, "already_exists");
                }
            }
            string typeText = (ToolArgs.GetString(args, "parameterType", ToolArgs.GetString(args, "type", "float")) ?? "float").Trim().ToLowerInvariant();
            var parameter = new AnimatorControllerParameter { name = paramName };
            switch (typeText)
            {
                case "float":
                    parameter.type = AnimatorControllerParameterType.Float;
                    parameter.defaultFloat = ToolHelpers.GetFloat(args, "defaultValue", 0f);
                    break;
                case "int":
                case "integer":
                    parameter.type = AnimatorControllerParameterType.Int;
                    parameter.defaultInt = ToolArgs.GetInt(args, "defaultValue", 0);
                    break;
                case "bool":
                case "boolean":
                    parameter.type = AnimatorControllerParameterType.Bool;
                    parameter.defaultBool = ToolArgs.GetBool(args, "defaultValue", false);
                    break;
                case "trigger":
                    parameter.type = AnimatorControllerParameterType.Trigger;
                    parameter.defaultBool = false;
                    break;
                default:
                    return ToolResult.Error("Unknown parameter type: " + typeText + " (use float, int, bool or trigger)", null, "invalid_params");
            }
            controller.AddParameter(parameter);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Parameter added: " + paramName, new JObject
            {
                ["controller"] = controllerPath,
                ["name"] = paramName,
                ["type"] = parameter.type.ToString(),
                ["parameterCount"] = controller.parameters.Length,
                ["parameters"] = ParametersToJson(controller.parameters)
            });
        }

        private static JObject GetControllerInfo(JObject args)
        {
            string controllerPath;
            JObject error;
            AnimatorController controller = ResolveController(args, out controllerPath, out error);
            if (controller == null)
            {
                return error;
            }
            var layers = new JArray();
            AnimatorControllerLayer[] controllerLayers = controller.layers ?? new AnimatorControllerLayer[0];
            for (int i = 0; i < controllerLayers.Length; i++)
            {
                AnimatorStateMachine sm = controllerLayers[i].stateMachine;
                int stateCount = sm != null && sm.states != null ? sm.states.Length : 0;
                int transitionCount = 0;
                if (sm != null && sm.states != null)
                {
                    for (int s = 0; s < sm.states.Length; s++)
                    {
                        if (sm.states[s].state != null && sm.states[s].state.transitions != null)
                        {
                            transitionCount += sm.states[s].state.transitions.Length;
                        }
                    }
                }
                layers.Add(new JObject
                {
                    ["index"] = i,
                    ["name"] = controllerLayers[i].name,
                    ["stateCount"] = stateCount,
                    ["defaultState"] = sm != null && sm.defaultState != null ? sm.defaultState.name : null,
                    ["transitionCount"] = transitionCount,
                    ["anyStateTransitionCount"] = sm != null && sm.anyStateTransitions != null ? sm.anyStateTransitions.Length : 0
                });
            }
            JArray parameters = ParametersToJson(controller.parameters);
            return ToolResult.Success("Animator controller info", new JObject
            {
                ["controller"] = controllerPath,
                ["guid"] = AssetDatabase.AssetPathToGUID(controllerPath),
                ["layerCount"] = controllerLayers.Length,
                ["parameterCount"] = parameters.Count,
                ["layers"] = layers,
                ["parameters"] = parameters
            });
        }

        private static JObject ListStates(JObject args)
        {
            string controllerPath;
            JObject error;
            AnimatorController controller = ResolveController(args, out controllerPath, out error);
            if (controller == null)
            {
                return error;
            }
            int layerIndex = ToolArgs.GetInt(args, "layer", ToolArgs.GetInt(args, "layerIndex", 0));
            AnimatorStateMachine stateMachine = GetLayerStateMachine(controller, layerIndex);
            if (stateMachine == null)
            {
                return ToolResult.Error("Layer index out of range: " + layerIndex, new JObject { ["layerCount"] = controller.layers != null ? controller.layers.Length : 0 }, "invalid_params");
            }
            var states = new JArray();
            ChildAnimatorState[] childStates = stateMachine.states ?? new ChildAnimatorState[0];
            for (int i = 0; i < childStates.Length; i++)
            {
                AnimatorState state = childStates[i].state;
                if (state == null)
                {
                    continue;
                }
                var transitions = new JArray();
                if (state.transitions != null)
                {
                    for (int t = 0; t < state.transitions.Length; t++)
                    {
                        transitions.Add(TransitionSummary(state.transitions[t]));
                    }
                }
                states.Add(new JObject
                {
                    ["name"] = state.name,
                    ["isDefault"] = stateMachine.defaultState == state,
                    ["motion"] = state.motion != null ? AssetDatabase.GetAssetPath(state.motion) : null,
                    ["position"] = new JArray(childStates[i].position.x, childStates[i].position.y, childStates[i].position.z),
                    ["transitionCount"] = transitions.Count,
                    ["transitions"] = transitions
                });
            }
            return ToolResult.Success("Controller states", new JObject
            {
                ["controller"] = controllerPath,
                ["layer"] = layerIndex,
                ["count"] = states.Count,
                ["defaultState"] = stateMachine.defaultState != null ? stateMachine.defaultState.name : null,
                ["anyStateTransitionCount"] = stateMachine.anyStateTransitions != null ? stateMachine.anyStateTransitions.Length : 0,
                ["states"] = states
            });
        }

        private static JObject TransitionSummary(AnimatorStateTransition transition)
        {
            var conditions = new JArray();
            if (transition.conditions != null)
            {
                for (int i = 0; i < transition.conditions.Length; i++)
                {
                    AnimatorCondition c = transition.conditions[i];
                    conditions.Add(new JObject
                    {
                        ["mode"] = c.mode.ToString(),
                        ["parameter"] = c.parameter,
                        ["threshold"] = c.threshold
                    });
                }
            }
            return new JObject
            {
                ["destination"] = transition.destinationState != null ? transition.destinationState.name : null,
                ["duration"] = transition.duration,
                ["exitTime"] = transition.exitTime,
                ["hasExitTime"] = transition.hasExitTime,
                ["hasFixedDuration"] = transition.hasFixedDuration,
                ["offset"] = transition.offset,
                ["conditionCount"] = conditions.Count,
                ["conditions"] = conditions
            };
        }

        private static JObject AddTransition(JObject args)
        {
            string controllerPath;
            JObject error;
            AnimatorController controller = ResolveController(args, out controllerPath, out error);
            if (controller == null)
            {
                return error;
            }
            int layerIndex = ToolArgs.GetInt(args, "layer", ToolArgs.GetInt(args, "layerIndex", 0));
            AnimatorStateMachine stateMachine = GetLayerStateMachine(controller, layerIndex);
            if (stateMachine == null)
            {
                return ToolResult.Error("Layer index out of range: " + layerIndex, null, "invalid_params");
            }
            string fromName = ToolArgs.GetString(args, "fromState", ToolArgs.GetString(args, "from", null));
            string toName = ToolArgs.GetString(args, "toState", ToolArgs.GetString(args, "to", null));
            if (string.IsNullOrWhiteSpace(fromName) || string.IsNullOrWhiteSpace(toName))
            {
                return ToolResult.Error("add_transition requires fromState and toState", null, "invalid_params");
            }
            fromName = fromName.Trim();
            toName = toName.Trim();
            AnimatorState destination = FindState(stateMachine, toName);
            if (destination == null)
            {
                return ToolResult.Error("Destination state not found: " + toName, new JObject { ["state"] = toName }, "not_found");
            }
            bool anyState = string.Equals(fromName, "any", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fromName, "anystate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fromName, "any state", StringComparison.OrdinalIgnoreCase);
            AnimatorStateTransition transition;
            if (anyState)
            {
                transition = stateMachine.AddAnyStateTransition(destination);
            }
            else
            {
                AnimatorState source = FindState(stateMachine, fromName);
                if (source == null)
                {
                    return ToolResult.Error("Source state not found: " + fromName, new JObject { ["state"] = fromName }, "not_found");
                }
                transition = source.AddTransition(destination);
            }
            if (transition == null)
            {
                return ToolResult.Error("Failed to create transition", null, "exception");
            }
            transition.duration = ToolHelpers.GetFloat(args, "duration", 0.1f);
            transition.offset = ToolHelpers.GetFloat(args, "offset", 0f);
            transition.hasFixedDuration = ToolArgs.GetBool(args, "hasFixedDuration", true);
            bool hasConditions = (args != null && (args["conditions"] is JArray || args["conditionParameter"] != null));
            transition.hasExitTime = ToolArgs.GetBool(args, "hasExitTime", !hasConditions);
            transition.exitTime = ToolHelpers.GetFloat(args, "exitTime", 0.75f);

            var appliedConditions = new JArray();
            JArray conditions = args != null ? args["conditions"] as JArray : null;
            if (conditions != null)
            {
                foreach (JToken token in conditions)
                {
                    JObject conditionObj = token as JObject;
                    if (conditionObj == null)
                    {
                        return ToolResult.Error("Each transition condition must be an object", null, "invalid_params");
                    }
                    JObject applied = ApplyCondition(transition, conditionObj);
                    if (applied == null)
                    {
                        return ToolResult.Error("Invalid transition condition", null, "invalid_params");
                    }
                    appliedConditions.Add(applied);
                }
            }
            else if (args != null && args["conditionParameter"] != null)
            {
                JObject applied = ApplyCondition(transition, args);
                if (applied == null)
                {
                    return ToolResult.Error("Invalid transition condition (conditionMode / conditionParameter)", null, "invalid_params");
                }
                appliedConditions.Add(applied);
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("Transition added: " + fromName + " -> " + toName, new JObject
            {
                ["controller"] = controllerPath,
                ["layer"] = layerIndex,
                ["from"] = anyState ? "AnyState" : fromName,
                ["to"] = toName,
                ["hasExitTime"] = transition.hasExitTime,
                ["exitTime"] = transition.exitTime,
                ["duration"] = transition.duration,
                ["conditions"] = appliedConditions,
                ["transition"] = TransitionSummary(transition)
            });
        }

        private static JObject ApplyCondition(AnimatorStateTransition transition, JObject args)
        {
            string paramName = ToolArgs.GetString(args, "parameter", ToolArgs.GetString(args, "param", ToolArgs.GetString(args, "conditionParameter", null)));
            if (string.IsNullOrEmpty(paramName))
            {
                return null;
            }
            string modeText = ToolArgs.GetString(args, "mode", ToolArgs.GetString(args, "conditionMode", null));
            AnimatorConditionMode mode;
            if (!TryParseConditionMode(modeText, out mode))
            {
                return null;
            }
            float threshold = ToolHelpers.GetFloat(args, "threshold", ToolHelpers.GetFloat(args, "conditionThreshold", 0f));
            transition.AddCondition(mode, threshold, paramName);
            return new JObject
            {
                ["parameter"] = paramName,
                ["mode"] = mode.ToString(),
                ["threshold"] = threshold
            };
        }

        private static bool TryParseConditionMode(string text, out AnimatorConditionMode mode)
        {
            mode = AnimatorConditionMode.If;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            string trimmed = text.Trim();
            int numeric;
            if (int.TryParse(trimmed, out numeric))
            {
                mode = (AnimatorConditionMode)numeric;
                return true;
            }
            switch (trimmed.ToLowerInvariant())
            {
                case "gt":
                case "greaterthan":
                case "greater":
                    mode = AnimatorConditionMode.Greater;
                    return true;
                case "lt":
                case "lessthan":
                case "less":
                    mode = AnimatorConditionMode.Less;
                    return true;
                case "eq":
                case "equal":
                case "equals":
                    mode = AnimatorConditionMode.Equals;
                    return true;
                case "neq":
                case "notequal":
                case "notequals":
                    mode = AnimatorConditionMode.NotEqual;
                    return true;
                case "if":
                case "true":
                    mode = AnimatorConditionMode.If;
                    return true;
                case "ifnot":
                case "not":
                case "false":
                    mode = AnimatorConditionMode.IfNot;
                    return true;
                default:
                    return Enum.TryParse(trimmed, true, out mode);
            }
        }

        private static AnimatorState FindState(AnimatorStateMachine stateMachine, string name)
        {
            ChildAnimatorState[] states = stateMachine.states ?? new ChildAnimatorState[0];
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i].state != null && string.Equals(states[i].state.name, name, StringComparison.Ordinal))
                {
                    return states[i].state;
                }
            }
            return null;
        }
    }
}
