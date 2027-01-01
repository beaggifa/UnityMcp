using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class ConsoleTools
    {
        [McpTool("read_console", Description = "Read or clear Unity console log entries (Log, Warning, Error, Exception, Assert).", Groups = new[] { "core" })]
        public static JObject read_console(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "get";
            }
            switch (action)
            {
                case "get":
                    return Get(args);
                case "clear":
                    return Clear();
                default:
                    return ToolResult.Error("Unknown action for read_console: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject read_console_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Read or clear Unity console entries.",
                new[] { "get", "clear" },
                ToolSchemaBuilder.Prop("count", ToolSchemaBuilder.Integer("Maximum number of most recent entries (default 100, max 400)")),
                ToolSchemaBuilder.Prop("types", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Entry type", "Log", "Warning", "Error", "Exception", "Assert"), "Filter by entry types")),
                ToolSchemaBuilder.Prop("filter", ToolSchemaBuilder.String("Case-insensitive substring filter on message")),
                ToolSchemaBuilder.Prop("includeStackTrace", ToolSchemaBuilder.Boolean("Include stack traces (default false)")));
        }

        private static JObject Get(JObject args)
        {
            int count = ToolArgs.GetInt(args, "count", 100);
            if (count < 1)
            {
                count = 100;
            }
            if (count > 400)
            {
                count = 400;
            }
            string[] types = ToolHelpers.GetStringArray(args, "types");
            if (types != null)
            {
                types = types.Select(NormalizeType).Where(t => t != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            string filter = ToolArgs.GetString(args, "filter", null);
            bool includeStackTrace = ToolArgs.GetBool(args, "includeStackTrace", false);
            List<McpConsoleEntry> all = McpConsoleBuffer.Query(0, types, includeStackTrace);
            if (!string.IsNullOrEmpty(filter))
            {
                all = all.Where(e => e.Message != null && e.Message.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }
            List<McpConsoleEntry> selected = all.Count > count ? all.Skip(all.Count - count).ToList() : all;
            var entries = new JArray();
            for (int i = 0; i < selected.Count; i++)
            {
                McpConsoleEntry entry = selected[i];
                var obj = new JObject
                {
                    ["type"] = entry.Type,
                    ["message"] = entry.Message,
                    ["timestampUtc"] = entry.TimestampUtc.ToString("o"),
                    ["count"] = entry.Count
                };
                if (includeStackTrace)
                {
                    obj["stackTrace"] = entry.StackTrace ?? string.Empty;
                }
                entries.Add(obj);
            }
            return ToolResult.Success("Console entries", new JObject
            {
                ["count"] = entries.Count,
                ["total"] = all.Count,
                ["truncated"] = all.Count > entries.Count,
                ["entries"] = entries
            });
        }

        private static string NormalizeType(string type)
        {
            if (string.IsNullOrEmpty(type))
            {
                return null;
            }
            switch (type.Trim().ToLowerInvariant())
            {
                case "log": return "Log";
                case "warning":
                case "warn": return "Warning";
                case "error": return "Error";
                case "exception": return "Exception";
                case "assert": return "Assert";
                default: return null;
            }
        }

        private static JObject Clear()
        {
            McpConsoleBuffer.Clear();
            bool clearedInternal = false;
            try
            {
                Type logEntries = Type.GetType("UnityEditor.LogEntries, UnityEditor") ?? Type.GetType("UnityEditor.LogEntries, UnityEditor.CoreModule");
                if (logEntries != null)
                {
                    MethodInfo clearMethod = logEntries.GetMethod("Clear", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (clearMethod != null)
                    {
                        clearMethod.Invoke(null, null);
                        clearedInternal = true;
                    }
                }
            }
            catch (Exception ex)
            {
                McpLog.Warn("console", "Could not clear Unity console window entries: " + ex.Message);
            }
            return ToolResult.Success("Console cleared", new JObject
            {
                ["cleared"] = true,
                ["clearedUnityConsole"] = clearedInternal
            });
        }
    }
}
