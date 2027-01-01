using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Builds JSON Schema fragments for tool inputs and DTO types.</summary>
    public static class ToolSchemaBuilder
    {
        public static JObject String(string description, params string[] enumValues)
        {
            var schema = new JObject { ["type"] = "string" };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            if (enumValues != null && enumValues.Length > 0)
            {
                schema["enum"] = new JArray(enumValues);
            }
            return schema;
        }

        public static JObject Integer(string description)
        {
            var schema = new JObject { ["type"] = "integer" };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject Number(string description)
        {
            var schema = new JObject { ["type"] = "number" };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject Boolean(string description)
        {
            var schema = new JObject { ["type"] = "boolean" };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject Array(JObject items, string description)
        {
            var schema = new JObject
            {
                ["type"] = "array",
                ["items"] = items ?? new JObject()
            };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject AnyObject(string description)
        {
            var schema = new JObject { ["type"] = "object" };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject Freeform(string description)
        {
            var schema = new JObject();
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JObject ObjectSchema(string description, params JProperty[] properties)
        {
            var props = new JObject();
            if (properties != null)
            {
                for (int i = 0; i < properties.Length; i++)
                {
                    props[properties[i].Name] = properties[i].Value;
                }
            }
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = props
            };
            if (!string.IsNullOrEmpty(description))
            {
                schema["description"] = description;
            }
            return schema;
        }

        public static JProperty Prop(string name, JObject schema)
        {
            return new JProperty(name, schema);
        }

        public static JObject Require(JObject schema, params string[] required)
        {
            schema["required"] = new JArray(required);
            return schema;
        }

        public static JObject Tool(string description, string[] actions, params JProperty[] properties)
        {
            var props = new List<JProperty>();
            if (actions != null && actions.Length > 0)
            {
                props.Add(Prop("action", String("Action to perform", actions)));
            }
            if (properties != null)
            {
                props.AddRange(properties);
            }
            JObject schema = ObjectSchema(description, props.ToArray());
            if (actions != null && actions.Length > 0)
            {
                schema["required"] = new JArray("action");
            }
            return schema;
        }

        public static JObject FromType(Type type)
        {
            if (type == null)
            {
                return new JObject { ["type"] = "object", ["properties"] = new JObject() };
            }
            var schema = BuildTypeSchema(type, 0);
            if (schema["type"] == null || schema.Value<string>("type") != "object")
            {
                schema = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject()
                };
            }
            return schema;
        }

        private static JObject BuildTypeSchema(Type type, int depth)
        {
            if (type == null || depth > 6)
            {
                return new JObject();
            }
            Type underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null)
            {
                type = underlying;
            }
            if (type == typeof(string))
            {
                return String(null);
            }
            if (type == typeof(bool))
            {
                return Boolean(null);
            }
            if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
            {
                return Integer(null);
            }
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            {
                return Number(null);
            }
            if (type.IsEnum)
            {
                string[] names = Enum.GetNames(type);
                return String(null, names);
            }
            if (type == typeof(JObject) || type == typeof(JToken) || typeof(JContainer).IsAssignableFrom(type))
            {
                return new JObject { ["type"] = "object" };
            }
            if (typeof(IDictionary).IsAssignableFrom(type))
            {
                return new JObject { ["type"] = "object" };
            }
            if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                Type itemType = typeof(object);
                if (type.IsArray)
                {
                    itemType = type.GetElementType();
                }
                else if (type.IsGenericType)
                {
                    Type[] args = type.GetGenericArguments();
                    if (args.Length > 0)
                    {
                        itemType = args[0];
                    }
                }
                return Array(BuildTypeSchema(itemType, depth + 1), null);
            }
            if (type.IsPrimitive || type == typeof(object))
            {
                return new JObject();
            }
            if (type.IsClass || type.IsValueType)
            {
                var props = new JObject();
                var required = new JArray();
                var members = new List<MemberInfo>();
                members.AddRange(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0));
                members.AddRange(type.GetFields(BindingFlags.Public | BindingFlags.Instance));
                foreach (MemberInfo member in members)
                {
                    McpParamAttribute param = member.GetCustomAttributes(typeof(McpParamAttribute), false).OfType<McpParamAttribute>().FirstOrDefault();
                    string name = param != null && !string.IsNullOrEmpty(param.Name) ? param.Name : ToCamelCase(member.Name);
                    Type memberType = member is PropertyInfo ? ((PropertyInfo)member).PropertyType : ((FieldInfo)member).FieldType;
                    JObject memberSchema = BuildTypeSchema(memberType, depth + 1);
                    if (param != null && !string.IsNullOrEmpty(param.Description))
                    {
                        memberSchema["description"] = param.Description;
                    }
                    props[name] = memberSchema;
                    if (param != null && param.Required)
                    {
                        required.Add(name);
                    }
                }
                var schema = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = props
                };
                if (required.Count > 0)
                {
                    schema["required"] = required;
                }
                return schema;
            }
            return new JObject();
        }

        private static string ToCamelCase(string name)
        {
            if (string.IsNullOrEmpty(name) || char.IsLower(name[0]))
            {
                return name;
            }
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }
    }
}
