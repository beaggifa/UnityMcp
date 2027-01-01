using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public static class McpProtocol
    {
        public const string LatestVersion = "2025-11-25";
        public const string Version20250618 = "2025-06-18";
        public const string Version20250326 = "2025-03-26";
        public const string LegacyVersion = "2024-11-05";

        public static readonly string[] SupportedVersions = { LatestVersion, Version20250618, Version20250326 };

        public static readonly string[] AllKnownVersions = { LatestVersion, Version20250618, Version20250326, LegacyVersion };

        public static bool IsSupported(string version)
        {
            return !string.IsNullOrEmpty(version) && Array.IndexOf(SupportedVersions, version) >= 0;
        }

        public static string Negotiate(string requested)
        {
            return IsSupported(requested) ? requested : LatestVersion;
        }

        public static int CompareVersions(string a, string b)
        {
            int[] left = ParseParts(a);
            int[] right = ParseParts(b);
            for (int i = 0; i < 3; i++)
            {
                if (left[i] != right[i])
                {
                    return left[i] < right[i] ? -1 : 1;
                }
            }
            return 0;
        }

        private static int[] ParseParts(string version)
        {
            int[] parts = new int[3];
            if (string.IsNullOrEmpty(version))
            {
                return parts;
            }
            string[] split = version.Split('-', '.');
            for (int i = 0; i < split.Length && i < 3; i++)
            {
                int value;
                int.TryParse(split[i], out value);
                parts[i] = value;
            }
            return parts;
        }

        public static bool IsBatchAllowed(string protocolVersion)
        {
            if (string.IsNullOrEmpty(protocolVersion))
            {
                return false;
            }
            return CompareVersions(protocolVersion, Version20250618) < 0;
        }

        public static bool SupportsStructuredContent(string protocolVersion)
        {
            if (string.IsNullOrEmpty(protocolVersion))
            {
                return false;
            }
            return CompareVersions(protocolVersion, Version20250618) >= 0;
        }

        public static bool TryParseJson(string text, out JToken token, out string error)
        {
            token = null;
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "Empty body";
                return false;
            }
            try
            {
                var settings = new JsonLoadSettings
                {
                    CommentHandling = CommentHandling.Ignore,
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace,
                    LineInfoHandling = LineInfoHandling.Ignore
                };
                using (var stringReader = new StringReader(text))
                using (var reader = new JsonTextReader(stringReader))
                {
                    reader.MaxDepth = 64;
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.FloatParseHandling = FloatParseHandling.Double;
                    token = JToken.ReadFrom(reader, settings);
                    bool hasTrailing;
                    try
                    {
                        hasTrailing = reader.Read();
                    }
                    catch (JsonException)
                    {
                        token = null;
                        error = "Unexpected trailing content";
                        return false;
                    }
                    if (hasTrailing)
                    {
                        token = null;
                        error = "Unexpected trailing content";
                        return false;
                    }
                }
                return true;
            }
            catch (JsonException ex)
            {
                token = null;
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                token = null;
                error = ex.Message;
                return false;
            }
        }

        public static JObject SuccessResponse(JToken id, JToken result)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id == null ? JValue.CreateNull() : id.DeepClone(),
                ["result"] = result ?? new JObject()
            };
        }

        public static JObject ErrorResponse(JToken id, int code, string message, JToken data = null)
        {
            var error = new JObject
            {
                ["code"] = code,
                ["message"] = message ?? string.Empty
            };
            if (data != null && data.Type != JTokenType.Null)
            {
                error["data"] = data;
            }
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id == null ? JValue.CreateNull() : id.DeepClone(),
                ["error"] = error
            };
        }

        public static string IdKey(JToken id)
        {
            if (id == null || id.Type == JTokenType.Null || id.Type == JTokenType.Undefined)
            {
                return "null";
            }
            return id.ToString(Formatting.None);
        }

        public static bool IsValidJsonRpcId(JToken id)
        {
            if (id == null)
            {
                return false;
            }
            return id.Type == JTokenType.String || id.Type == JTokenType.Integer || id.Type == JTokenType.Float || id.Type == JTokenType.Null;
        }
    }
}
