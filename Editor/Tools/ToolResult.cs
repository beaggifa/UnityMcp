using System;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public static class ToolResult
    {
        public static JObject Success(string message, JToken data = null)
        {
            return new JObject
            {
                ["success"] = true,
                ["message"] = message ?? string.Empty,
                ["data"] = data ?? JValue.CreateNull()
            };
        }

        public static JObject Error(string message, JToken data = null, string code = null)
        {
            var obj = new JObject
            {
                ["success"] = false,
                ["message"] = message ?? "Error",
                ["data"] = data ?? JValue.CreateNull()
            };
            if (!string.IsNullOrEmpty(code))
            {
                obj["code"] = code;
            }
            return obj;
        }

        public static bool IsSuccess(JObject envelope)
        {
            if (envelope == null)
            {
                return false;
            }
            JToken token = envelope["success"];
            return token != null && token.Type == JTokenType.Boolean && token.Value<bool>();
        }
    }

    public static class ToolArgs
    {
        public static string GetString(JObject args, string name, string defaultValue = null)
        {
            JToken token = args == null ? null : args[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }
            return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
        }

        public static string RequireString(JObject args, string name)
        {
            string value = GetString(args, name);
            if (string.IsNullOrEmpty(value))
            {
                throw new ArgumentException("Missing required argument: " + name);
            }
            return value;
        }

        public static int GetInt(JObject args, string name, int defaultValue)
        {
            JToken token = args == null ? null : args[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }
            try
            {
                return token.Value<int>();
            }
            catch
            {
                return defaultValue;
            }
        }

        public static bool GetBool(JObject args, string name, bool defaultValue)
        {
            JToken token = args == null ? null : args[name];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }
            try
            {
                return token.Value<bool>();
            }
            catch
            {
                return defaultValue;
            }
        }

        public static JToken GetToken(JObject args, string name)
        {
            return args == null ? null : args[name];
        }
    }
}
