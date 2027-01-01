using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityMcp.Editor
{
    public static class MenuTools
    {
        [McpTool("execute_menu_item", Description = "Execute, list or check existence of Unity Editor menu items by path, e.g. 'Tools/My Tool' or 'GameObject/Create Empty'.", Groups = new[] { "core" })]
        public static JObject execute_menu_item(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            if (string.IsNullOrEmpty(action))
            {
                action = "execute";
            }
            switch (action)
            {
                case "execute":
                    return ExecuteMenu(args);
                case "list":
                    return ListMenuItems(args);
                case "exists":
                    return MenuItemExists(args);
                default:
                    return ToolResult.Error("Unknown action for execute_menu_item: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject execute_menu_item_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Execute, list or check existence of Unity Editor menu items.",
                new[] { "execute", "list", "exists" },
                ToolSchemaBuilder.Prop("menuPath", ToolSchemaBuilder.String("Full menu path, e.g. Tools/Unity MCP or GameObject/Create Empty")),
                ToolSchemaBuilder.Prop("menu_path", ToolSchemaBuilder.String("Alias for menuPath")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Alias for menuPath")),
                ToolSchemaBuilder.Prop("filter", ToolSchemaBuilder.String("Optional substring filter for list")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum menu items returned by list (default 200, max 2000)")));
        }

        private static JObject ExecuteMenu(JObject args)
        {
            string path = ToolArgs.GetString(args, "menuPath", ToolArgs.GetString(args, "menu_path", ToolArgs.GetString(args, "path", null)));
            if (string.IsNullOrWhiteSpace(path))
            {
                return ToolResult.Error("Missing required argument: menuPath", null, "invalid_params");
            }
            path = path.Trim();
            bool executed;
            try
            {
                executed = EditorApplication.ExecuteMenuItem(path);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Menu item threw an exception: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            if (!executed)
            {
                return ToolResult.Error("Menu item not found, disabled, or did not execute: " + path, new JObject
                {
                    ["menuPath"] = path,
                    ["executed"] = false
                }, "menu_item_failed");
            }
            return ToolResult.Success("Executed menu item: " + path, new JObject
            {
                ["menuPath"] = path,
                ["executed"] = true
            });
        }

        private static JObject ListMenuItems(JObject args)
        {
            string filter = ToolArgs.GetString(args, "filter", ToolArgs.GetString(args, "query", null));
            int limit = ToolArgs.GetInt(args, "limit", 200);
            if (limit < 1)
            {
                limit = 200;
            }
            if (limit > 2000)
            {
                limit = 2000;
            }
            List<JObject> all = CollectMenuItems();
            IEnumerable<JObject> filtered = all;
            if (!string.IsNullOrEmpty(filter))
            {
                string needle = filter.Trim();
                filtered = filtered.Where(item =>
                {
                    string menuItem = item.Value<string>("menuItem") ?? string.Empty;
                    return menuItem.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
                });
            }
            List<JObject> matches = filtered.ToList();
            var items = new JArray();
            for (int i = 0; i < matches.Count && i < limit; i++)
            {
                items.Add(matches[i]);
            }
            return ToolResult.Success("Found " + matches.Count + " menu item(s)", new JObject
            {
                ["supported"] = true,
                ["note"] = "Menu items are discovered from [MenuItem] attributes in loaded assemblies; engine-internal menus that are not attribute-based are not listed.",
                ["filter"] = filter,
                ["total"] = matches.Count,
                ["count"] = items.Count,
                ["truncated"] = matches.Count > items.Count,
                ["items"] = items
            });
        }

        private static JObject MenuItemExists(JObject args)
        {
            string path = ToolArgs.GetString(args, "menuPath", ToolArgs.GetString(args, "menu_path", ToolArgs.GetString(args, "path", null)));
            if (string.IsNullOrWhiteSpace(path))
            {
                return ToolResult.Error("Missing required argument: menuPath", null, "invalid_params");
            }
            path = path.Trim();
            List<JObject> all = CollectMenuItems();
            JObject match = all.FirstOrDefault(item => string.Equals(item.Value<string>("menuItem"), path, StringComparison.Ordinal));
            if (match == null)
            {
                return ToolResult.Success("Menu item not found in attribute registry: " + path, new JObject
                {
                    ["supported"] = true,
                    ["menuPath"] = path,
                    ["exists"] = false,
                    ["note"] = "Only [MenuItem] attribute-based items can be inspected; engine-internal menus are not covered."
                });
            }
            return ToolResult.Success("Menu item exists: " + path, new JObject
            {
                ["supported"] = true,
                ["menuPath"] = path,
                ["exists"] = true,
                ["validate"] = match.Value<bool?>("validate") ?? false,
                ["priority"] = match.Value<int?>("priority") ?? 0,
                ["source"] = match.Value<string>("source")
            });
        }

        private static List<JObject> CollectMenuItems()
        {
            var byPath = new Dictionary<string, JObject>(StringComparer.Ordinal);
            IEnumerable<MethodInfo> methods;
            try
            {
                methods = TypeCache.GetMethodsWithAttribute<MenuItem>();
            }
            catch
            {
                methods = Enumerable.Empty<MethodInfo>();
            }
            foreach (MethodInfo method in methods)
            {
                object[] attributes;
                try
                {
                    attributes = method.GetCustomAttributes(typeof(MenuItem), false);
                }
                catch
                {
                    continue;
                }
                if (attributes == null || attributes.Length == 0)
                {
                    continue;
                }
                string source = method.DeclaringType != null ? method.DeclaringType.FullName : method.Name;
                for (int i = 0; i < attributes.Length; i++)
                {
                    object attribute = attributes[i];
                    if (attribute == null)
                    {
                        continue;
                    }
                    string menuItem = ReadMember(attribute, "menuItem") as string;
                    if (string.IsNullOrEmpty(menuItem))
                    {
                        continue;
                    }
                    bool validate = ReadBool(attribute, "validate") || ReadBool(attribute, "isValidateFunction");
                    int priority = ReadInt(attribute, "priority", 0);
                    JObject existing;
                    if (byPath.TryGetValue(menuItem, out existing))
                    {
                        if (validate)
                        {
                            existing["validate"] = true;
                        }
                        continue;
                    }
                    byPath[menuItem] = new JObject
                    {
                        ["menuItem"] = menuItem,
                        ["validate"] = validate,
                        ["priority"] = priority,
                        ["source"] = source
                    };
                }
            }
            return byPath.Values.OrderBy(item => item.Value<string>("menuItem"), StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static object ReadMember(object target, string name)
        {
            if (target == null)
            {
                return null;
            }
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
            Type type = target.GetType();
            try
            {
                FieldInfo field = type.GetField(name, flags);
                if (field != null)
                {
                    return field.GetValue(target);
                }
                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && property.CanRead)
                {
                    return property.GetValue(target, null);
                }
            }
            catch
            {
            }
            return null;
        }

        private static bool ReadBool(object target, string name)
        {
            object value = ReadMember(target, name);
            if (value is bool)
            {
                return (bool)value;
            }
            return false;
        }

        private static int ReadInt(object target, string name, int defaultValue)
        {
            object value = ReadMember(target, name);
            if (value == null)
            {
                return defaultValue;
            }
            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return defaultValue;
            }
        }
    }
}
