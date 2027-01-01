using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace UnityMcp.Editor
{
    public static class BuildTools
    {
        private sealed class BuildScheduler
        {
            public McpServerHost Host;
            public string JobId;
            public BuildPlayerOptions Options;
            public string OutputPath;
            public bool Unsubscribed;

            public void Tick()
            {
                if (Unsubscribed)
                {
                    return;
                }
                Unsubscribed = true;
                EditorApplication.update -= Tick;
                try
                {
                    Host.Jobs.Update(JobId, "running", "Build started", new JObject
                    {
                        ["outputPath"] = OutputPath,
                        ["target"] = Options.target.ToString(),
                        ["scenes"] = new JArray(Options.scenes ?? new string[0])
                    });
                    BuildReport report = BuildPipeline.BuildPlayer(Options);
                    BuildSummary summary = report != null ? report.summary : default(BuildSummary);
                    string result = summary.result.ToString();
                    bool ok = summary.result == BuildResult.Succeeded;
                    var data = new JObject
                    {
                        ["result"] = result,
                        ["totalErrors"] = summary.totalErrors,
                        ["totalWarnings"] = summary.totalWarnings,
                        ["totalSizeBytes"] = summary.totalSize,
                        ["totalTimeSeconds"] = Math.Round(summary.totalTime.TotalSeconds, 3),
                        ["outputPath"] = string.IsNullOrEmpty(summary.outputPath) ? OutputPath : summary.outputPath,
                        ["target"] = Options.target.ToString(),
                        ["platform"] = summary.platform.ToString()
                    };
                    string message = ok
                        ? "Build succeeded: " + data["outputPath"]
                        : "Build " + result.ToLowerInvariant() + " (" + summary.totalErrors + " error(s))";
                    Host.Jobs.Update(JobId, ok ? "succeeded" : "failed", message, data);
                }
                catch (Exception ex)
                {
                    Host.Jobs.Update(JobId, "failed", "Build failed: " + ex.Message, ToolHelpers.SerializeException(ex));
                }
            }
        }

        private sealed class PackageRequestWatcher
        {
            public McpServerHost Host;
            public string JobId;
            public Request Request;
            public string Identifier;
            public bool Unsubscribed;

            public void Tick()
            {
                if (Unsubscribed)
                {
                    return;
                }
                if (Request == null || !Request.IsCompleted)
                {
                    if (Host != null && Host.Jobs != null)
                    {
                        JobRecord record = Host.Jobs.Get(JobId);
                        if (record != null && record.Status == "queued")
                        {
                            Host.Jobs.Update(JobId, "running", "Package manager request in progress", record.Result);
                        }
                    }
                    return;
                }
                Unsubscribed = true;
                EditorApplication.update -= Tick;
                bool ok = Request.Status == StatusCode.Success;
                var data = new JObject
                {
                    ["request"] = Request.GetType().Name,
                    ["identifier"] = Identifier,
                    ["status"] = Request.Status.ToString()
                };
                if (!ok)
                {
                    string errorMessage = "Package manager request failed";
                    string errorCode = null;
                    if (Request.Error != null)
                    {
                        errorMessage = Request.Error.message;
                        errorCode = Request.Error.errorCode.ToString();
                    }
                    data["errorCode"] = errorCode;
                    data["error"] = errorMessage;
                    Host.Jobs.Update(JobId, "failed", errorMessage, data);
                    return;
                }
                AddRequest add = Request as AddRequest;
                if (add != null && add.Result != null)
                {
                    data["package"] = SummarizePackage(add.Result);
                }
                Host.Jobs.Update(JobId, "succeeded", "Package manager request completed", data);
            }
        }

        private static JObject SummarizePackage(PackageInfo package)
        {
            return new JObject
            {
                ["name"] = package.name,
                ["displayName"] = package.displayName,
                ["version"] = package.version,
                ["source"] = package.source.ToString(),
                ["isDirectDependency"] = package.isDirectDependency,
                ["description"] = ToolHelpers.Truncate(package.description ?? string.Empty, 300)
            };
        }

        private static string ProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        private static string ResolveOutputPath(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return null;
            }
            string trimmed = input.Trim().Replace('\\', '/');
            string full;
            try
            {
                full = Path.IsPathRooted(trimmed) ? Path.GetFullPath(trimmed) : Path.GetFullPath(Path.Combine(ProjectRoot(), trimmed));
            }
            catch
            {
                return null;
            }
            string assetsRoot = Path.GetFullPath(Application.dataPath);
            if (full.Equals(assetsRoot, StringComparison.OrdinalIgnoreCase) || full.StartsWith(assetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return full;
        }

        [McpTool("manage_build", Description = "Inspect and modify build settings and schedule player builds as asynchronous jobs.", Groups = new[] { "engineering" })]
        public static JObject manage_build(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_build_settings":
                case "get_settings":
                case "":
                    return GetBuildSettings();
                case "set_build_settings":
                case "set_settings":
                    return SetBuildSettings(args);
                case "list_build_targets":
                    return ListBuildTargets();
                case "build":
                    return StartBuild(args, ctx);
                case "get_job":
                    return GetJob(args, ctx, "build");
                default:
                    return ToolResult.Error("Unknown action for manage_build: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_build_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Inspect build settings, list build targets and start builds.",
                new[] { "get_build_settings", "set_build_settings", "list_build_targets", "build", "get_job" },
                ToolSchemaBuilder.Prop("scenes", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Scene asset path"), "Scene list")),
                ToolSchemaBuilder.Prop("development", ToolSchemaBuilder.Boolean("Development build")),
                ToolSchemaBuilder.Prop("allowDebugging", ToolSchemaBuilder.Boolean("Allow debugging")),
                ToolSchemaBuilder.Prop("connectProfiler", ToolSchemaBuilder.Boolean("Connect profiler")),
                ToolSchemaBuilder.Prop("companyName", ToolSchemaBuilder.String("PlayerSettings.companyName")),
                ToolSchemaBuilder.Prop("productName", ToolSchemaBuilder.String("PlayerSettings.productName")),
                ToolSchemaBuilder.Prop("bundleVersion", ToolSchemaBuilder.String("PlayerSettings.bundleVersion")),
                ToolSchemaBuilder.Prop("outputPath", ToolSchemaBuilder.String("Build output path (absolute or relative to project root, outside Assets/)")),
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("BuildTarget name (default active target)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for get_job")));
        }

        private static JObject GetBuildSettings()
        {
            BuildTarget activeTarget = EditorUserBuildSettings.activeBuildTarget;
            BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(activeTarget);
            var scenes = new JArray();
            EditorBuildSettingsScene[] editorScenes = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
            for (int i = 0; i < editorScenes.Length; i++)
            {
                scenes.Add(new JObject
                {
                    ["path"] = editorScenes[i].path,
                    ["enabled"] = editorScenes[i].enabled,
                    ["guid"] = AssetDatabase.AssetPathToGUID(editorScenes[i].path)
                });
            }
            bool supported = false;
            try
            {
                supported = BuildPipeline.IsBuildTargetSupported(group, activeTarget);
            }
            catch
            {
                supported = false;
            }
            return ToolResult.Success("Build settings", new JObject
            {
                ["activeBuildTarget"] = activeTarget.ToString(),
                ["activeBuildTargetGroup"] = group.ToString(),
                ["activeBuildTargetSupported"] = supported,
                ["development"] = EditorUserBuildSettings.development,
                ["allowDebugging"] = EditorUserBuildSettings.allowDebugging,
                ["connectProfiler"] = EditorUserBuildSettings.connectProfiler,
                ["scenes"] = scenes,
                ["companyName"] = PlayerSettings.companyName,
                ["productName"] = PlayerSettings.productName,
                ["bundleVersion"] = PlayerSettings.bundleVersion
            });
        }

        private static JObject SetBuildSettings(JObject args)
        {
            var changed = new JArray();
            if (args != null && args["scenes"] != null)
            {
                JArray scenes = args["scenes"] as JArray;
                if (scenes == null)
                {
                    return ToolResult.Error("scenes must be an array of scene paths or {path, enabled} objects", null, "invalid_params");
                }
                var list = new List<EditorBuildSettingsScene>();
                for (int i = 0; i < scenes.Count; i++)
                {
                    JToken entry = scenes[i];
                    string path = null;
                    bool enabled = true;
                    if (entry.Type == JTokenType.String)
                    {
                        path = entry.Value<string>();
                    }
                    else if (entry.Type == JTokenType.Object)
                    {
                        path = ToolArgs.GetString((JObject)entry, "path", null);
                        enabled = ToolArgs.GetBool((JObject)entry, "enabled", true);
                    }
                    string normalized = ToolHelpers.NormalizeAssetPath(path);
                    if (normalized == null || !normalized.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    {
                        return ToolResult.Error("Invalid scene path: " + path, new JObject { ["index"] = i }, "invalid_path");
                    }
                    list.Add(new EditorBuildSettingsScene(normalized, enabled));
                }
                EditorBuildSettings.scenes = list.ToArray();
                changed.Add("scenes");
            }
            if (args != null && args["development"] != null)
            {
                EditorUserBuildSettings.development = args["development"].Value<bool>();
                changed.Add("development");
            }
            if (args != null && args["allowDebugging"] != null)
            {
                EditorUserBuildSettings.allowDebugging = args["allowDebugging"].Value<bool>();
                changed.Add("allowDebugging");
            }
            if (args != null && args["connectProfiler"] != null)
            {
                EditorUserBuildSettings.connectProfiler = args["connectProfiler"].Value<bool>();
                changed.Add("connectProfiler");
            }
            if (args != null && args["companyName"] != null)
            {
                PlayerSettings.companyName = ToolArgs.GetString(args, "companyName", PlayerSettings.companyName);
                changed.Add("companyName");
            }
            if (args != null && args["productName"] != null)
            {
                PlayerSettings.productName = ToolArgs.GetString(args, "productName", PlayerSettings.productName);
                changed.Add("productName");
            }
            if (args != null && args["bundleVersion"] != null)
            {
                PlayerSettings.bundleVersion = ToolArgs.GetString(args, "bundleVersion", PlayerSettings.bundleVersion);
                changed.Add("bundleVersion");
            }
            AssetDatabase.SaveAssets();
            JObject result = GetBuildSettings();
            if (result["data"] is JObject)
            {
                ((JObject)result["data"])["changed"] = changed;
                result["message"] = "Build settings updated";
            }
            return result;
        }

        private static JObject ListBuildTargets()
        {
            var targets = new JArray();
            var supportedTargets = new JArray();
            BuildTarget active = EditorUserBuildSettings.activeBuildTarget;
            foreach (BuildTarget target in Enum.GetValues(typeof(BuildTarget)))
            {
                if (target == BuildTarget.NoTarget)
                {
                    continue;
                }
                string groupName = null;
                bool supported = false;
                try
                {
                    BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(target);
                    groupName = group.ToString();
                    supported = BuildPipeline.IsBuildTargetSupported(group, target);
                }
                catch
                {
                    supported = false;
                }
                var entry = new JObject
                {
                    ["target"] = target.ToString(),
                    ["group"] = groupName,
                    ["supported"] = supported,
                    ["active"] = target == active
                };
                targets.Add(entry);
                if (supported)
                {
                    supportedTargets.Add(target.ToString());
                }
            }
            return ToolResult.Success("Build targets", new JObject
            {
                ["activeBuildTarget"] = active.ToString(),
                ["supportedCount"] = supportedTargets.Count,
                ["supportedTargets"] = supportedTargets,
                ["totalCount"] = targets.Count,
                ["targets"] = targets
            });
        }

        private static JObject StartBuild(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return ToolResult.Error("Editor is busy compiling or updating; retry after it finishes", new JObject
                {
                    ["isCompiling"] = EditorApplication.isCompiling,
                    ["isUpdating"] = EditorApplication.isUpdating
                }, "editor_busy");
            }
            string outputArg = ToolArgs.GetString(args, "outputPath", ToolArgs.GetString(args, "buildPath", ToolArgs.GetString(args, "output_path", null)));
            if (string.IsNullOrEmpty(outputArg))
            {
                return ToolResult.Error("Missing required argument: outputPath", null, "invalid_params");
            }
            string outputPath = ResolveOutputPath(outputArg);
            if (outputPath == null)
            {
                return ToolResult.Error("Invalid outputPath: must be outside Assets/", new JObject { ["outputPath"] = outputArg }, "invalid_path");
            }
            BuildTarget activeTarget = EditorUserBuildSettings.activeBuildTarget;
            BuildTarget target = activeTarget;
            string targetArg = ToolArgs.GetString(args, "target", null);
            if (!string.IsNullOrEmpty(targetArg))
            {
                if (!Enum.TryParse(targetArg, true, out target) || target == BuildTarget.NoTarget)
                {
                    return ToolResult.Error("Unknown build target: " + targetArg, new JObject { ["target"] = targetArg }, "invalid_params");
                }
            }
            BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(target);
            bool supported = false;
            try
            {
                supported = BuildPipeline.IsBuildTargetSupported(group, target);
            }
            catch
            {
                supported = false;
            }
            if (!supported)
            {
                return ToolResult.Error("Build target is not supported by this editor installation: " + target, new JObject
                {
                    ["target"] = target.ToString(),
                    ["group"] = group.ToString(),
                    ["hint"] = "Install the platform module in Unity Hub -> Installs -> Add modules."
                }, "build_target_unsupported");
            }
            string[] scenePaths = ToolHelpers.GetStringArray(args, "scenes");
            var scenes = new List<string>();
            if (scenePaths != null && scenePaths.Length > 0)
            {
                for (int i = 0; i < scenePaths.Length; i++)
                {
                    string normalized = ToolHelpers.NormalizeAssetPath(scenePaths[i]);
                    if (normalized == null)
                    {
                        return ToolResult.Error("Invalid scene path: " + scenePaths[i], new JObject { ["index"] = i }, "invalid_path");
                    }
                    scenes.Add(normalized);
                }
            }
            else
            {
                EditorBuildSettingsScene[] configured = EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0];
                for (int i = 0; i < configured.Length; i++)
                {
                    if (configured[i].enabled && !string.IsNullOrEmpty(configured[i].path))
                    {
                        scenes.Add(configured[i].path);
                    }
                }
            }
            if (scenes.Count == 0)
            {
                return ToolResult.Error("No scenes to build: configure scenes in Build Settings or pass scenes", null, "no_scenes");
            }
            bool development = ToolArgs.GetBool(args, "development", false);
            BuildOptions options = BuildOptions.None;
            if (development)
            {
                options |= BuildOptions.Development;
            }
            if (ToolArgs.GetBool(args, "allowDebugging", false))
            {
                options |= BuildOptions.AllowDebugging;
            }
            var playerOptions = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = outputPath,
                target = target,
                options = options
            };
            JobRecord job = host.Jobs.Create("build");
            var initial = new JObject
            {
                ["outputPath"] = outputPath,
                ["target"] = target.ToString(),
                ["group"] = group.ToString(),
                ["scenes"] = new JArray(scenes.Cast<object>().ToArray()),
                ["development"] = development
            };
            host.Jobs.Update(job.Id, "queued", "Build queued", initial);
            var scheduler = new BuildScheduler
            {
                Host = host,
                JobId = job.Id,
                Options = playerOptions,
                OutputPath = outputPath
            };
            EditorApplication.update += scheduler.Tick;
            return ToolResult.Success("Build queued", new JObject
            {
                ["job_id"] = job.Id,
                ["status"] = "queued",
                ["outputPath"] = outputPath,
                ["target"] = target.ToString(),
                ["scenes"] = new JArray(scenes.Cast<object>().ToArray()),
                ["development"] = development,
                ["hint"] = "Poll manage_build get_job with job_id"
            });
        }

        [McpTool("manage_packages", Description = "List, inspect, add, remove and resolve Unity Package Manager dependencies asynchronously.", Groups = new[] { "engineering" })]
        public static JObject manage_packages(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "list":
                case "":
                    return ListPackages();
                case "get":
                    return GetPackage(args);
                case "add":
                    return AddPackage(args, ctx);
                case "remove":
                    return RemovePackage(args, ctx);
                case "resolve":
                    return ResolvePackages(ctx);
                case "get_job":
                    return GetJob(args, ctx, "packages");
                case "list_jobs":
                    return ListJobs(ctx, "packages");
                default:
                    return ToolResult.Error("Unknown action for manage_packages: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_packages_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Manage UPM packages.",
                new[] { "list", "get", "add", "remove", "resolve", "get_job", "list_jobs" },
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Package name for get/remove")),
                ToolSchemaBuilder.Prop("identifier", ToolSchemaBuilder.String("Package identifier for add (name, name@version, git URL or file path)")),
                ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id for get_job")));
        }

        private static JObject ListPackages()
        {
            try
            {
                PackageInfo[] packages = PackageInfo.GetAllRegisteredPackages();
                var items = new JArray();
                foreach (PackageInfo package in packages.OrderBy(p => p.name, StringComparer.OrdinalIgnoreCase))
                {
                    items.Add(SummarizePackage(package));
                }
                return ToolResult.Success("Found " + items.Count + " package(s)", new JObject
                {
                    ["count"] = items.Count,
                    ["packages"] = items
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to list packages: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        private static JObject GetPackage(JObject args)
        {
            string name = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "package", null));
            if (string.IsNullOrEmpty(name))
            {
                return ToolResult.Error("Missing required argument: name", null, "invalid_params");
            }
            PackageInfo[] packages = PackageInfo.GetAllRegisteredPackages();
            PackageInfo found = packages.FirstOrDefault(p => string.Equals(p.name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                return ToolResult.Error("Package not found: " + name, new JObject { ["name"] = name }, "not_found");
            }
            return ToolResult.Success("Package info", SummarizePackage(found));
        }

        private static JObject ActivePackageJob(McpServerHost host)
        {
            foreach (JobRecord job in host.Jobs.List())
            {
                if (job.Kind == "packages" && (job.Status == "queued" || job.Status == "running"))
                {
                    return ToolResult.Error("A package manager job is already in progress", new JObject
                    {
                        ["job_id"] = job.Id,
                        ["status"] = job.Status
                    }, "package_job_in_progress");
                }
            }
            return null;
        }

        private static bool IsValidIdentifier(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsControl(c) || char.IsWhiteSpace(c))
                {
                    return false;
                }
            }
            return true;
        }

        private static JObject SchedulePackageRequest(McpToolContext ctx, Request request, string identifier, string message)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            JobRecord job = host.Jobs.Create("packages");
            host.Jobs.Update(job.Id, "queued", message, new JObject
            {
                ["request"] = request != null ? request.GetType().Name : null,
                ["identifier"] = identifier
            });
            var watcher = new PackageRequestWatcher
            {
                Host = host,
                JobId = job.Id,
                Request = request,
                Identifier = identifier
            };
            EditorApplication.update += watcher.Tick;
            return ToolResult.Success(message, new JObject
            {
                ["job_id"] = job.Id,
                ["status"] = "queued",
                ["identifier"] = identifier,
                ["hint"] = "Poll manage_packages get_job with job_id"
            });
        }

        private static JObject AddPackage(JObject args, McpToolContext ctx)
        {
            string identifier = ToolArgs.GetString(args, "identifier", ToolArgs.GetString(args, "name", null));
            if (!IsValidIdentifier(identifier))
            {
                return ToolResult.Error("Missing or invalid package identifier", new JObject { ["identifier"] = identifier }, "invalid_params");
            }
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            JObject busy = ActivePackageJob(host);
            if (busy != null)
            {
                return busy;
            }
            try
            {
                AddRequest request = Client.Add(identifier.Trim());
                return SchedulePackageRequest(ctx, request, identifier.Trim(), "Adding package");
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to add package: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        private static JObject RemovePackage(JObject args, McpToolContext ctx)
        {
            string name = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "identifier", null));
            if (!IsValidIdentifier(name))
            {
                return ToolResult.Error("Missing or invalid package name", new JObject { ["name"] = name }, "invalid_params");
            }
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            JObject busy = ActivePackageJob(host);
            if (busy != null)
            {
                return busy;
            }
            try
            {
                RemoveRequest request = Client.Remove(name.Trim());
                return SchedulePackageRequest(ctx, request, name.Trim(), "Removing package");
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to remove package: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        private static JObject ResolvePackages(McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            JObject busy = ActivePackageJob(host);
            if (busy != null)
            {
                return busy;
            }
            try
            {
                object result = null;
                MethodInfo resolveMethod = typeof(Client).GetMethod("Resolve", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (resolveMethod != null)
                {
                    result = resolveMethod.Invoke(null, null);
                }
                Request request = result as Request;
                if (request != null)
                {
                    return SchedulePackageRequest(ctx, request, null, "Resolving packages");
                }
                JobRecord job = host.Jobs.Create("packages");
                host.Jobs.Update(job.Id, "succeeded", "Package resolution requested", new JObject
                {
                    ["request"] = "Resolve",
                    ["identifier"] = null,
                    ["status"] = "Success",
                    ["tracked"] = false
                });
                return ToolResult.Success("Package resolution requested", new JObject
                {
                    ["job_id"] = job.Id,
                    ["status"] = "succeeded",
                    ["identifier"] = null,
                    ["tracked"] = false
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to resolve packages: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        private static JObject GetJob(JObject args, McpToolContext ctx, string kind)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            string jobId = ToolArgs.GetString(args, "job_id", ToolArgs.GetString(args, "jobId", ToolArgs.GetString(args, "id", null)));
            if (string.IsNullOrEmpty(jobId))
            {
                return ToolResult.Error("Missing required argument: job_id", null, "invalid_params");
            }
            JobRecord record = host.Jobs.Get(jobId);
            if (record == null)
            {
                return ToolResult.Error("Job not found: " + jobId, new JObject { ["job_id"] = jobId }, "not_found");
            }
            if (!string.IsNullOrEmpty(kind) && record.Kind != kind)
            {
                return ToolResult.Error("Job " + jobId + " is a '" + record.Kind + "' job, not '" + kind + "'", new JObject
                {
                    ["job_id"] = jobId,
                    ["kind"] = record.Kind
                }, "invalid_job_kind");
            }
            JObject data = record.ToJson();
            bool finished = record.Status == "succeeded" || record.Status == "failed" || record.Status == "cancelled";
            data["finished"] = finished;
            return ToolResult.Success("Job " + record.Status, data);
        }

        private static JObject ListJobs(McpToolContext ctx, string kind)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            var array = new JArray();
            foreach (JobRecord record in host.Jobs.List())
            {
                if (!string.IsNullOrEmpty(kind) && record.Kind != kind)
                {
                    continue;
                }
                array.Add(record.ToJson());
            }
            return ToolResult.Success("Jobs: " + array.Count, new JObject
            {
                ["count"] = array.Count,
                ["jobs"] = array
            });
        }
    }
}
