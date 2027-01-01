using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class BatchTools
    {
        private const int MaxBatchCalls = 20;

        [McpTool("refresh_unity", Description = "Refresh the AssetDatabase and report whether the editor is compiling or updating.", Groups = new[] { "core" })]
        public static JObject refresh_unity(JObject args, McpToolContext ctx)
        {
            AssetDatabase.Refresh();
            return ToolResult.Success("AssetDatabase refreshed", new JObject
            {
                ["refreshed"] = true,
                ["isCompiling"] = McpCompileTracker.IsCompiling,
                ["isUpdating"] = EditorApplication.isUpdating,
                ["assetCount"] = AssetDatabase.GetAllAssetPaths().Length
            });
        }

        public static JObject refresh_unity_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Refresh the AssetDatabase");
        }

        [McpTool("batch_execute", Description = "Execute up to 20 tool calls sequentially in one request and return each tool's result envelope.", Groups = new[] { "core" })]
        public static JObject batch_execute(JObject args, McpToolContext ctx)
        {
            JArray calls = args != null ? args["calls"] as JArray : null;
            if (calls == null || calls.Count == 0)
            {
                return ToolResult.Error("Missing required argument: calls (non-empty array of {tool, arguments})", null, "invalid_params");
            }
            if (calls.Count > MaxBatchCalls)
            {
                return ToolResult.Error("Too many calls in batch_execute: " + calls.Count + " (max " + MaxBatchCalls + ")", new JObject { ["count"] = calls.Count, ["max"] = MaxBatchCalls }, "invalid_params");
            }
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Invoker == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            var results = new JArray();
            int succeeded = 0;
            int failed = 0;
            for (int i = 0; i < calls.Count; i++)
            {
                JObject call = calls[i] as JObject;
                if (call == null)
                {
                    failed++;
                    results.Add(new JObject
                    {
                        ["index"] = i,
                        ["tool"] = null,
                        ["result"] = ToolResult.Error("Call entry must be an object with 'tool' and 'arguments'", null, "invalid_params")
                    });
                    continue;
                }
                string toolName = ToolArgs.GetString(call, "tool", ToolArgs.GetString(call, "name", null));
                JObject toolArgs = call["arguments"] as JObject ?? call["args"] as JObject ?? new JObject();
                JObject envelope;
                if (string.IsNullOrEmpty(toolName))
                {
                    envelope = ToolResult.Error("Missing tool name for call at index " + i, null, "invalid_params");
                }
                else if (string.Equals(toolName, "batch_execute", StringComparison.Ordinal))
                {
                    envelope = ToolResult.Error("Nested batch_execute calls are not allowed", new JObject { ["tool"] = toolName }, "invalid_params");
                }
                else
                {
                    var childContext = new McpToolContext
                    {
                        SessionId = ctx != null ? ctx.SessionId : null,
                        ProtocolVersion = ctx != null ? ctx.ProtocolVersion : null,
                        RequestId = ctx != null ? ctx.RequestId : null,
                        CancellationToken = ctx != null ? ctx.CancellationToken : default(System.Threading.CancellationToken),
                        Host = host,
                        ProgressSink = null
                    };
                    envelope = host.Invoker.Invoke(toolName, toolArgs, childContext);
                }
                if (ToolResult.IsSuccess(envelope))
                {
                    succeeded++;
                }
                else
                {
                    failed++;
                }
                results.Add(new JObject
                {
                    ["index"] = i,
                    ["tool"] = toolName,
                    ["result"] = envelope
                });
            }
            bool allOk = failed == 0;
            string message = "Executed " + calls.Count + " call(s): " + succeeded + " succeeded, " + failed + " failed";
            var data = new JObject
            {
                ["total"] = calls.Count,
                ["succeeded"] = succeeded,
                ["failed"] = failed,
                ["results"] = results
            };
            return allOk ? ToolResult.Success(message, data) : ToolResult.Error(message, data, "partial_failure");
        }

        public static JObject batch_execute_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Execute multiple tool calls sequentially",
                    ToolSchemaBuilder.Prop("calls", ToolSchemaBuilder.Array(
                        ToolSchemaBuilder.ObjectSchema("Tool call",
                            ToolSchemaBuilder.Prop("tool", ToolSchemaBuilder.String("Tool name")),
                            ToolSchemaBuilder.Prop("arguments", ToolSchemaBuilder.AnyObject("Tool arguments object")),
                            ToolSchemaBuilder.Prop("args", ToolSchemaBuilder.AnyObject("Alias for arguments"))),
                        "Calls to execute in order (max 20)"))),
                "calls");
        }

        [McpTool("manage_tools", Description = "List registered tools and groups, and enable or disable tools and tool groups.", Groups = new[] { "core" })]
        public static JObject manage_tools(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Registry == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "list";
            }
            switch (action)
            {
                case "list":
                    return ListTools(host.Registry, args);
                case "list_groups":
                    return ListGroups(host.Registry);
                case "enable":
                    return SetTool(host.Registry, args, true);
                case "disable":
                    return SetTool(host.Registry, args, false);
                case "enable_group":
                    return SetGroup(host.Registry, args, true);
                case "disable_group":
                    return SetGroup(host.Registry, args, false);
                default:
                    return ToolResult.Error("Unknown action for manage_tools: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_tools_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "List tools and groups and toggle tool/group enablement.",
                new[] { "list", "list_groups", "enable", "disable", "enable_group", "disable_group" },
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Tool name for enable/disable")),
                ToolSchemaBuilder.Prop("group", ToolSchemaBuilder.String("Group name for enable_group/disable_group")),
                ToolSchemaBuilder.Prop("group_filter", ToolSchemaBuilder.String("Optional group filter for list")),
                ToolSchemaBuilder.Prop("includeDisabled", ToolSchemaBuilder.Boolean("Include disabled tools in list (default true)")));
        }

        private static JObject ListTools(ToolRegistry registry, JObject args)
        {
            string groupFilter = ToolArgs.GetString(args, "group_filter", ToolArgs.GetString(args, "group", null));
            bool includeDisabled = ToolArgs.GetBool(args, "includeDisabled", true);
            var tools = new JArray();
            foreach (ToolDescriptor descriptor in registry.All())
            {
                if (!string.IsNullOrEmpty(groupFilter) && (descriptor.Groups == null || Array.IndexOf(descriptor.Groups, groupFilter) < 0))
                {
                    continue;
                }
                bool enabled = registry.IsEnabled(descriptor);
                if (!includeDisabled && !enabled)
                {
                    continue;
                }
                ToolAvailability availability = descriptor.GetAvailability();
                var item = new JObject
                {
                    ["name"] = descriptor.Name,
                    ["description"] = descriptor.Description ?? string.Empty,
                    ["groups"] = new JArray(descriptor.Groups ?? new string[0]),
                    ["actions"] = new JArray(descriptor.GetActions()),
                    ["enabled"] = enabled,
                    ["available"] = availability.Available,
                    ["availabilityReason"] = availability.Reason,
                    ["isCustom"] = descriptor.IsCustom,
                    ["sourceAssembly"] = descriptor.AssemblyName ?? string.Empty,
                    ["timeoutSeconds"] = descriptor.TimeoutSeconds
                };
                if (descriptor.LastCalledUtc != default(DateTime))
                {
                    item["lastCalledUtc"] = descriptor.LastCalledUtc.ToString("o");
                    item["lastCallSucceeded"] = descriptor.LastCallSucceeded;
                }
                tools.Add(item);
            }
            return ToolResult.Success("Registered tools", new JObject
            {
                ["count"] = tools.Count,
                ["exposedCount"] = registry.GetExposedTools().Count,
                ["groups"] = new JArray(registry.GetGroups()),
                ["tools"] = tools
            });
        }

        private static JObject ListGroups(ToolRegistry registry)
        {
            var groups = new JArray();
            string[] groupNames = registry.GetGroups();
            for (int i = 0; i < groupNames.Length; i++)
            {
                string group = groupNames[i];
                var toolNames = new JArray();
                foreach (ToolDescriptor descriptor in registry.All())
                {
                    if (descriptor.Groups != null && Array.IndexOf(descriptor.Groups, group) >= 0)
                    {
                        toolNames.Add(descriptor.Name);
                    }
                }
                groups.Add(new JObject
                {
                    ["name"] = group,
                    ["enabled"] = registry.Settings.IsGroupEnabled(group),
                    ["protected"] = group == "core",
                    ["toolCount"] = toolNames.Count,
                    ["tools"] = toolNames
                });
            }
            return ToolResult.Success("Tool groups", new JObject
            {
                ["count"] = groups.Count,
                ["groups"] = groups
            });
        }

        private static JObject SetTool(ToolRegistry registry, JObject args, bool enabled)
        {
            string name = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "tool", null));
            if (string.IsNullOrEmpty(name))
            {
                return ToolResult.Error("Missing required argument: name", null, "invalid_params");
            }
            ToolDescriptor descriptor;
            if (!registry.TryGet(name, out descriptor))
            {
                return ToolResult.Error("Unknown tool: " + name, null, "tool_not_found");
            }
            try
            {
                registry.SetToolEnabled(name, enabled);
            }
            catch (Exception ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["tool"] = name }, "invalid_operation");
            }
            return ToolResult.Success("Tool '" + name + "' " + (enabled ? "enabled" : "disabled"), new JObject
            {
                ["name"] = name,
                ["enabled"] = registry.IsEnabled(descriptor)
            });
        }

        private static JObject SetGroup(ToolRegistry registry, JObject args, bool enabled)
        {
            string group = ToolArgs.GetString(args, "group", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(group))
            {
                return ToolResult.Error("Missing required argument: group", null, "invalid_params");
            }
            if (Array.IndexOf(registry.GetGroups(), group) < 0)
            {
                return ToolResult.Error("Unknown tool group: " + group, new JObject { ["group"] = group }, "not_found");
            }
            try
            {
                registry.SetGroupEnabled(group, enabled);
            }
            catch (InvalidOperationException ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["group"] = group }, "protected_group");
            }
            catch (Exception ex)
            {
                return ToolResult.Error(ex.Message, new JObject { ["group"] = group }, "invalid_operation");
            }
            return ToolResult.Success("Group '" + group + "' " + (enabled ? "enabled" : "disabled"), new JObject
            {
                ["group"] = group,
                ["enabled"] = registry.Settings.IsGroupEnabled(group)
            });
        }

        [McpTool("execute_custom_tool", Description = "Invoke a custom tool registered by another editor assembly via ToolRegistry.RegisterCustom.", Groups = new[] { "core" })]
        public static JObject execute_custom_tool(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Registry == null || host.Invoker == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            string name = ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "tool", null));
            if (string.IsNullOrEmpty(name))
            {
                return ToolResult.Error("Missing required argument: name", null, "invalid_params");
            }
            ToolDescriptor descriptor;
            if (!host.Registry.TryGet(name, out descriptor))
            {
                return ToolResult.Error("Custom tool not found: " + name, new JObject { ["name"] = name }, "tool_not_found");
            }
            if (!descriptor.IsCustom)
            {
                return ToolResult.Error("Tool '" + name + "' is a built-in tool; call it directly by name", new JObject { ["name"] = name }, "invalid_operation");
            }
            JObject toolArgs = args != null ? (args["arguments"] as JObject ?? args["args"] as JObject) : null;
            var childContext = new McpToolContext
            {
                SessionId = ctx != null ? ctx.SessionId : null,
                ProtocolVersion = ctx != null ? ctx.ProtocolVersion : null,
                RequestId = ctx != null ? ctx.RequestId : null,
                CancellationToken = ctx != null ? ctx.CancellationToken : default(System.Threading.CancellationToken),
                Host = host,
                ProgressSink = ctx != null ? ctx.ProgressSink : null
            };
            return host.Invoker.Invoke(name, toolArgs ?? new JObject(), childContext);
        }

        public static JObject execute_custom_tool_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Invoke a custom registered tool",
                    ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Custom tool name")),
                    ToolSchemaBuilder.Prop("arguments", ToolSchemaBuilder.AnyObject("Arguments passed to the custom tool"))),
                "name");
        }

        [McpTool("debug_request_context", Description = "Return the current MCP session, protocol version, request id and server context for debugging.", Groups = new[] { "core" })]
        public static JObject debug_request_context(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            var data = new JObject
            {
                ["sessionId"] = ctx != null ? ctx.SessionId : null,
                ["protocolVersion"] = ctx != null ? ctx.ProtocolVersion : null,
                ["requestId"] = ctx != null ? ctx.RequestId : null,
                ["hasProgressSink"] = ctx != null && ctx.ProgressSink != null,
                ["session"] = null,
                ["server"] = host != null ? host.BuildStatusJson() : null
            };
            if (host != null && ctx != null && !string.IsNullOrEmpty(ctx.SessionId))
            {
                McpSession session = host.Sessions.Get(ctx.SessionId);
                if (session != null)
                {
                    data["session"] = session.ToJson();
                }
            }
            return ToolResult.Success("Request context", data);
        }

        public static JObject debug_request_context_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Return current MCP request context");
        }

        [McpTool("set_active_instance", Description = "Compatibility shim for multi-instance MCP clients: reports whether the requested project path/name/port matches this Unity Editor instance.", Groups = new[] { "core" })]
        public static JObject set_active_instance(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            string requested = ToolArgs.GetString(args, "instance", ToolArgs.GetString(args, "name", ToolArgs.GetString(args, "target", null)));
            string projectRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, ".."));
            string projectName = System.IO.Path.GetFileName(projectRoot);
            int port = host != null ? host.Port : 0;
            bool matched = false;
            if (!string.IsNullOrEmpty(requested))
            {
                string trimmed = requested.Trim();
                matched = string.Equals(trimmed, projectRoot, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed, projectName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed.TrimEnd('/'), projectRoot.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
                    || (port > 0 && string.Equals(trimmed, port.ToString(), StringComparison.Ordinal))
                    || string.Equals(trimmed, DiscoveryFile.FilePath, StringComparison.OrdinalIgnoreCase);
            }
            return ToolResult.Success(matched ? "Requested instance matches this Unity Editor" : "Requested instance does not match this Unity Editor; continuing with the current instance", new JObject
            {
                ["requested"] = requested,
                ["matched"] = matched,
                ["projectPath"] = projectRoot,
                ["projectName"] = projectName,
                ["port"] = port,
                ["discoveryFile"] = DiscoveryFile.FilePath
            });
        }

        public static JObject set_active_instance_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Report whether a requested instance matches this Editor",
                ToolSchemaBuilder.Prop("instance", ToolSchemaBuilder.String("Project path, project name, port or discovery file path")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Alias for instance")),
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("Alias for instance")));
        }
    }
}
