using System;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Official Unity ListResources / ReadResource equivalents as MCP tools.</summary>
    public static class ResourceTools
    {
        [McpTool("unity_list_resources", Description = "List Unity resources (scene hierarchy, project info, console, etc.) available through the MCP resources layer.", Groups = new[] { "core" })]
        public static JObject unity_list_resources(JObject args, McpToolContext ctx)
        {
            try
            {
                McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.EnsureInitialized();
                JArray resources = McpResources.ListResources(host);
                JArray templates = McpResources.ListResourceTemplates();
                bool includeTemplates = ToolArgs.GetBool(args, "includeTemplates", true);
                var data = new JObject
                {
                    ["count"] = resources != null ? resources.Count : 0,
                    ["resources"] = resources ?? new JArray()
                };
                if (includeTemplates)
                {
                    data["resourceTemplates"] = templates ?? new JArray();
                }
                return ToolResult.Success("Found " + data["count"] + " resource(s)", data);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to list resources: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject unity_list_resources_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "List available Unity MCP resources and resource templates.",
                null,
                ToolSchemaBuilder.Prop("includeTemplates", ToolSchemaBuilder.Boolean("Include resource templates (default true)")));
        }

        [McpTool("unity_read_resource", Description = "Read a Unity MCP resource by URI (official Unity ReadResource equivalent).", Groups = new[] { "core" })]
        public static JObject unity_read_resource(JObject args, McpToolContext ctx)
        {
            string uri = ToolArgs.GetString(args, "uri", null);
            if (string.IsNullOrEmpty(uri))
            {
                return ToolResult.Error("Missing required argument: uri", null, "invalid_params");
            }
            try
            {
                McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.EnsureInitialized();
                string mimeType;
                string text;
                string error;
                if (!McpResources.TryReadResource(uri, host, out mimeType, out text, out error))
                {
                    return ToolResult.Error(string.IsNullOrEmpty(error) ? "Resource not found" : error, new JObject { ["uri"] = uri }, "not_found");
                }
                return ToolResult.Success("Resource read", new JObject
                {
                    ["uri"] = uri,
                    ["mimeType"] = mimeType,
                    ["text"] = text
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to read resource: " + ex.Message, ToolHelpers.SerializeException(ex), "operation_failed");
            }
        }

        public static JObject unity_read_resource_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Read a Unity MCP resource by URI.",
                null,
                ToolSchemaBuilder.Prop("uri", ToolSchemaBuilder.String("Resource URI, e.g. unity://scene/hierarchy or unity://editor/state")));
        }
    }
}
