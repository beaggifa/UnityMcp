using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityMcp.Editor
{
    public struct ToolAvailability
    {
        public bool Available;
        public string Reason;

        public static ToolAvailability Ok
        {
            get { return new ToolAvailability { Available = true, Reason = null }; }
        }

        public static ToolAvailability Unavailable(string reason)
        {
            return new ToolAvailability { Available = false, Reason = reason };
        }
    }

    public sealed class ToolDescriptor
    {
        public string Name;
        public string Description;
        public string[] Groups;
        public JObject InputSchema;
        public Func<JObject, McpToolContext, JObject> Handler;
        public int TimeoutSeconds = 120;
        public Func<ToolAvailability> AvailabilityProvider;
        public bool IsCustom;
        public string Source;
        public string AssemblyName;
        public DateTime LastCalledUtc;
        public bool LastCallSucceeded;

        public ToolAvailability GetAvailability()
        {
            if (AvailabilityProvider == null)
            {
                return ToolAvailability.Ok;
            }
            try
            {
                return AvailabilityProvider();
            }
            catch (Exception ex)
            {
                return ToolAvailability.Unavailable(ex.Message);
            }
        }

        public string[] GetActions()
        {
            if (InputSchema == null)
            {
                return new string[0];
            }
            JObject properties = InputSchema["properties"] as JObject;
            if (properties == null)
            {
                return new string[0];
            }
            JObject action = properties["action"] as JObject;
            if (action == null)
            {
                return new string[0];
            }
            JArray values = action["enum"] as JArray;
            if (values == null)
            {
                return new string[0];
            }
            return values.Select(v => v.Value<string>()).Where(v => v != null).ToArray();
        }

        public JObject ToToolJson()
        {
            return new JObject
            {
                ["name"] = Name,
                ["description"] = Description ?? string.Empty,
                ["inputSchema"] = InputSchema != null ? InputSchema.DeepClone() : ToolSchemaBuilder.ObjectSchema(null)
            };
        }
    }

    public sealed class ToolRegistry
    {
        private readonly McpServerSettings _settings;
        private readonly Dictionary<string, ToolDescriptor> _builtin = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);
        private readonly Dictionary<string, ToolDescriptor> _custom = new Dictionary<string, ToolDescriptor>(StringComparer.Ordinal);

        public event Action Changed;

        public ToolRegistry(McpServerSettings settings)
        {
            _settings = settings ?? new McpServerSettings();
        }

        public McpServerSettings Settings
        {
            get { return _settings; }
        }

        public void Scan()
        {
            _builtin.Clear();
            IEnumerable<MethodInfo> methods = TypeCache.GetMethodsWithAttribute<McpToolAttribute>();
            foreach (MethodInfo method in methods)
            {
                McpToolAttribute attr = method.GetCustomAttributes(typeof(McpToolAttribute), false).OfType<McpToolAttribute>().FirstOrDefault();
                if (attr == null || !method.IsStatic || string.IsNullOrEmpty(attr.Name))
                {
                    continue;
                }
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != 2 || parameters[0].ParameterType != typeof(JObject) || parameters[1].ParameterType != typeof(McpToolContext))
                {
                    continue;
                }
                if (method.ReturnType != typeof(JObject))
                {
                    continue;
                }
                JObject schema = ResolveSchema(method, attr);
                MethodInfo captured = method;
                var descriptor = new ToolDescriptor
                {
                    Name = attr.Name,
                    Description = attr.Description ?? string.Empty,
                    Groups = attr.Groups == null || attr.Groups.Length == 0 ? new[] { "core" } : attr.Groups,
                    InputSchema = schema,
                    TimeoutSeconds = attr.TimeoutSeconds > 0 ? attr.TimeoutSeconds : 120,
                    IsCustom = false,
                    Source = method.DeclaringType != null ? method.DeclaringType.FullName : method.Name,
                    AssemblyName = method.DeclaringType != null && method.DeclaringType.Assembly != null
                        ? method.DeclaringType.Assembly.GetName().Name
                        : "UnityMcp.Editor",
                    Handler = delegate(JObject args, McpToolContext context)
                    {
                        try
                        {
                            return (JObject)captured.Invoke(null, new object[] { args ?? new JObject(), context });
                        }
                        catch (TargetInvocationException tie)
                        {
                            throw tie.InnerException ?? tie;
                        }
                    }
                };
                if (!string.IsNullOrEmpty(attr.RequiresPackage))
                {
                    string packageName = attr.RequiresPackage;
                    descriptor.AvailabilityProvider = delegate
                    {
                        return IsPackageInstalled(packageName)
                            ? ToolAvailability.Ok
                            : ToolAvailability.Unavailable("Missing package: " + packageName);
                    };
                }
                _builtin[descriptor.Name] = descriptor;
            }
        }

        private static JObject ResolveSchema(MethodInfo method, McpToolAttribute attr)
        {
            try
            {
                MethodInfo schemaMethod = method.DeclaringType.GetMethod(method.Name + "_Schema", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (schemaMethod != null && schemaMethod.ReturnType == typeof(JObject) && schemaMethod.GetParameters().Length == 0)
                {
                    JObject built = schemaMethod.Invoke(null, null) as JObject;
                    if (built != null)
                    {
                        return built;
                    }
                }
            }
            catch (Exception ex)
            {
                McpLog.Warn("tools", "Schema method for " + attr.Name + " failed: " + ex.Message);
            }
            if (attr.InputType != null)
            {
                return ToolSchemaBuilder.FromType(attr.InputType);
            }
            return ToolSchemaBuilder.ObjectSchema("Arguments for " + attr.Name);
        }

        public void RegisterCustom(string name, string description, string[] groups, JObject inputSchema, Func<JObject, McpToolContext, JObject> handler)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Tool name is required");
            }
            if (handler == null)
            {
                throw new ArgumentException("Handler is required");
            }
            if (_builtin.ContainsKey(name))
            {
                throw new InvalidOperationException("Tool name conflicts with a built-in tool: " + name);
            }
            var descriptor = new ToolDescriptor
            {
                Name = name,
                Description = description ?? string.Empty,
                Groups = groups == null || groups.Length == 0 ? new[] { "custom" } : groups,
                InputSchema = inputSchema ?? ToolSchemaBuilder.ObjectSchema(null),
                Handler = handler,
                TimeoutSeconds = 120,
                IsCustom = true,
                Source = "custom",
                AssemblyName = "custom"
            };
            _custom[name] = descriptor;
            NotifyChanged();
        }

        public bool UnregisterCustom(string name)
        {
            bool removed = _custom.Remove(name);
            if (removed)
            {
                NotifyChanged();
            }
            return removed;
        }

        public IEnumerable<ToolDescriptor> All()
        {
            return _builtin.Values.Concat(_custom.Values).OrderBy(d => d.Name, StringComparer.Ordinal);
        }

        public IEnumerable<ToolDescriptor> CustomTools()
        {
            return _custom.Values.OrderBy(d => d.Name, StringComparer.Ordinal);
        }

        public bool TryGet(string name, out ToolDescriptor descriptor)
        {
            if (string.IsNullOrEmpty(name))
            {
                descriptor = null;
                return false;
            }
            if (_builtin.TryGetValue(name, out descriptor))
            {
                return true;
            }
            if (_custom.TryGetValue(name, out descriptor))
            {
                return true;
            }
            descriptor = null;
            return false;
        }

        public bool IsEnabled(ToolDescriptor descriptor)
        {
            if (descriptor == null)
            {
                return false;
            }
            if (_custom.ContainsKey(descriptor.Name))
            {
                return true;
            }
            if (!_settings.IsToolEnabled(descriptor.Name))
            {
                return false;
            }
            if (descriptor.Groups == null || descriptor.Groups.Length == 0)
            {
                return true;
            }
            for (int i = 0; i < descriptor.Groups.Length; i++)
            {
                if (_settings.IsGroupEnabled(descriptor.Groups[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public List<ToolDescriptor> GetExposedTools()
        {
            var list = new List<ToolDescriptor>();
            foreach (ToolDescriptor descriptor in All())
            {
                if (IsEnabled(descriptor) && descriptor.GetAvailability().Available)
                {
                    list.Add(descriptor);
                }
            }
            return list;
        }

        public string[] GetGroups()
        {
            return All().SelectMany(d => d.Groups ?? new string[0]).Distinct(StringComparer.Ordinal).OrderBy(g => g, StringComparer.Ordinal).ToArray();
        }

        public void SetGroupEnabled(string group, bool enabled)
        {
            if (string.IsNullOrEmpty(group))
            {
                throw new ArgumentException("Group name is required");
            }
            if (group == "core" && !enabled)
            {
                throw new InvalidOperationException("The core tool group cannot be disabled.");
            }
            _settings.SetGroupEnabled(group, enabled);
            NotifyChanged();
        }

        public void SetToolEnabled(string name, bool enabled)
        {
            ToolDescriptor descriptor;
            if (!TryGet(name, out descriptor))
            {
                throw new ArgumentException("Unknown tool: " + name);
            }
            if (descriptor.IsCustom)
            {
                throw new InvalidOperationException("Custom tools are managed by their assembly.");
            }
            _settings.SetToolEnabled(name, enabled);
            NotifyChanged();
        }

        public void NotifyChanged()
        {
            Action handler = Changed;
            if (handler == null)
            {
                return;
            }
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                McpLog.Warn("tools", "Tool change listener failed: " + ex.Message);
            }
        }

        public static bool IsPackageInstalled(string packageName)
        {
            return McpCompat.IsPackageInstalled(packageName);
        }
    }
}
