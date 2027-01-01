using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class AssetGenTools
    {
        private sealed class HttpResult
        {
            public bool Completed;
            public int StatusCode;
            public string Body;
            public string ContentType;
            public string Error;
            public byte[] RawBytes;
        }

        [McpTool("manage_asset_gen", Description = "Configure and call an external asset generation service (text/image/audio). The API key is never returned.", Groups = new[] { "asset_gen" }, TimeoutSeconds = 180)]
        public static JObject manage_asset_gen(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "get_config":
                case "":
                    return GetConfig(ctx);
                case "set_config":
                    return SetConfig(args, ctx);
                case "generate":
                    return Generate(args, ctx);
                case "test_connection":
                    return TestConnection(ctx);
                default:
                    return ToolResult.Error("Unknown action for manage_asset_gen: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_asset_gen_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Configure and call an asset generation provider.",
                new[] { "get_config", "set_config", "generate", "test_connection" },
                ToolSchemaBuilder.Prop("endpoint", ToolSchemaBuilder.String("Provider HTTP endpoint (http/https)")),
                ToolSchemaBuilder.Prop("model", ToolSchemaBuilder.String("Model name")),
                ToolSchemaBuilder.Prop("apiKey", ToolSchemaBuilder.String("API key (stored in EditorPrefs, never returned)")),
                ToolSchemaBuilder.Prop("clearApiKey", ToolSchemaBuilder.Boolean("Clear stored API key")),
                ToolSchemaBuilder.Prop("sketchfabToken", ToolSchemaBuilder.String("Sketchfab API token (stored in EditorPrefs, never returned)")),
                ToolSchemaBuilder.Prop("clearSketchfabToken", ToolSchemaBuilder.Boolean("Clear stored Sketchfab token")),
                ToolSchemaBuilder.Prop("prompt", ToolSchemaBuilder.String("Generation prompt")),
                ToolSchemaBuilder.Prop("kind", ToolSchemaBuilder.String("Asset kind: image (default), text, audio, model")),
                ToolSchemaBuilder.Prop("size", ToolSchemaBuilder.String("Optional size hint, e.g. 1024x1024")),
                ToolSchemaBuilder.Prop("save_path", ToolSchemaBuilder.String("Optional Assets/... path to save the generated result")),
                ToolSchemaBuilder.Prop("options", ToolSchemaBuilder.AnyObject("Additional provider-specific request fields merged into the request body")));
        }

        private static McpServerHost ResolveHost(McpToolContext ctx)
        {
            return ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
        }

        public const string SketchfabTokenPrefKey = "UnityMcp.AssetGen.SketchfabToken";

        private static JObject BuildConfigData(McpServerSettings settings)
        {
            return new JObject
            {
                ["endpoint"] = settings.AssetGenEndpoint ?? string.Empty,
                ["model"] = settings.AssetGenModel ?? string.Empty,
                ["hasApiKey"] = !string.IsNullOrEmpty(settings.AssetGenApiKey),
                ["hasSketchfabToken"] = !string.IsNullOrEmpty(EditorPrefs.GetString(SketchfabTokenPrefKey, string.Empty)),
                ["configured"] = !string.IsNullOrEmpty(settings.AssetGenEndpoint) && !string.IsNullOrEmpty(settings.AssetGenModel) && !string.IsNullOrEmpty(settings.AssetGenApiKey),
                ["storage"] = "EditorPrefs (per project)"
            };
        }

        private static JObject GetConfig(McpToolContext ctx)
        {
            McpServerHost host = ResolveHost(ctx);
            McpServerSettings settings = host != null ? host.Settings : McpServerSettings.Load();
            return ToolResult.Success("Asset generation configuration", BuildConfigData(settings));
        }

        private static JObject SetConfig(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ResolveHost(ctx);
            McpServerSettings settings = host != null ? host.Settings : McpServerSettings.Load();
            if (args != null && args["endpoint"] != null)
            {
                string endpoint = (ToolArgs.GetString(args, "endpoint", string.Empty) ?? string.Empty).Trim();
                if (endpoint.Length > 0)
                {
                    Uri uri;
                    if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    {
                        return ToolResult.Error("Invalid endpoint: must be an absolute http or https URL", new JObject { ["endpoint"] = endpoint }, "invalid_params");
                    }
                }
                settings.AssetGenEndpoint = endpoint;
            }
            if (args != null && args["model"] != null)
            {
                settings.AssetGenModel = (ToolArgs.GetString(args, "model", string.Empty) ?? string.Empty).Trim();
            }
            if (ToolArgs.GetBool(args, "clearApiKey", false))
            {
                settings.AssetGenApiKey = string.Empty;
            }
            else
            {
                JToken keyToken = args != null ? args["apiKey"] ?? args["api_key"] : null;
                if (keyToken != null && keyToken.Type != JTokenType.Null && keyToken.Type != JTokenType.Undefined)
                {
                    settings.AssetGenApiKey = keyToken.Value<string>() ?? string.Empty;
                }
            }
            if (ToolArgs.GetBool(args, "clearSketchfabToken", false))
            {
                EditorPrefs.DeleteKey(SketchfabTokenPrefKey);
            }
            else
            {
                JToken sketchfabToken = args != null ? args["sketchfabToken"] ?? args["sketchfab_token"] : null;
                if (sketchfabToken != null && sketchfabToken.Type != JTokenType.Null && sketchfabToken.Type != JTokenType.Undefined)
                {
                    string value = sketchfabToken.Value<string>() ?? string.Empty;
                    if (value.Length > 0)
                    {
                        EditorPrefs.SetString(SketchfabTokenPrefKey, value);
                    }
                }
            }
            if (host != null && host.Settings == settings)
            {
                host.SaveSettings();
            }
            else
            {
                settings.Save();
            }
            return ToolResult.Success("Asset generation configuration updated", BuildConfigData(settings));
        }

        private static JObject Generate(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ResolveHost(ctx);
            McpServerSettings settings = host != null ? host.Settings : McpServerSettings.Load();
            string endpoint = settings.AssetGenEndpoint ?? string.Empty;
            string model = settings.AssetGenModel ?? string.Empty;
            string apiKey = settings.AssetGenApiKey ?? string.Empty;
            string modelOverride = ToolArgs.GetString(args, "model_override", ToolArgs.GetString(args, "model", null));
            if (!string.IsNullOrEmpty(modelOverride))
            {
                model = modelOverride.Trim();
            }
            var missing = new JArray();
            if (string.IsNullOrEmpty(endpoint))
            {
                missing.Add("endpoint");
            }
            if (string.IsNullOrEmpty(model))
            {
                missing.Add("model");
            }
            if (string.IsNullOrEmpty(apiKey))
            {
                missing.Add("apiKey");
            }
            if (missing.Count > 0)
            {
                return ToolResult.Error("Asset generation service is not configured", new JObject
                {
                    ["missing"] = missing,
                    ["hint"] = "Call manage_asset_gen with action=set_config and endpoint/model/apiKey, or configure it in Tools/Unity MCP."
                }, "asset_gen_not_configured");
            }
            string prompt = ToolArgs.GetString(args, "prompt", null);
            if (string.IsNullOrEmpty(prompt))
            {
                return ToolResult.Error("Missing required argument: prompt", null, "invalid_params");
            }
            string kind = (ToolArgs.GetString(args, "kind", "image") ?? "image").Trim().ToLowerInvariant();
            if (kind != "image" && kind != "text" && kind != "audio" && kind != "model")
            {
                return ToolResult.Error("Invalid kind: " + kind + " (expected image, text, audio or model)", new JObject { ["kind"] = kind }, "invalid_params");
            }
            string savePath = ToolArgs.GetString(args, "save_path", ToolArgs.GetString(args, "savePath", null));
            if (!string.IsNullOrEmpty(savePath))
            {
                savePath = ToolHelpers.NormalizeAssetPath(savePath);
                if (savePath == null)
                {
                    return ToolResult.Error("Invalid save_path: must be under Assets/", null, "invalid_path");
                }
            }
            var body = new JObject
            {
                ["model"] = model,
                ["prompt"] = prompt,
                ["type"] = kind
            };
            string size = ToolArgs.GetString(args, "size", null);
            if (!string.IsNullOrEmpty(size))
            {
                body["size"] = size;
            }
            JObject options = args != null ? args["options"] as JObject : null;
            if (options != null)
            {
                foreach (JProperty property in options.Properties())
                {
                    if (property.Name == "model" || property.Name == "prompt" || property.Name == "type")
                    {
                        continue;
                    }
                    body[property.Name] = property.Value;
                }
            }
            int timeoutSeconds = ToolArgs.GetInt(args, "timeoutSeconds", 120);
            if (timeoutSeconds < 1 || timeoutSeconds > 170)
            {
                timeoutSeconds = 120;
            }
            CancellationToken token = ctx != null ? ctx.CancellationToken : CancellationToken.None;
            HttpResult result = SendHttp("POST", endpoint, apiKey, body.ToString(Newtonsoft.Json.Formatting.None), timeoutSeconds, token);
            if (!result.Completed)
            {
                return ToolResult.Error("Asset generation request failed: " + result.Error, new JObject
                {
                    ["endpoint"] = endpoint,
                    ["model"] = model
                }, "http_error");
            }
            if (result.StatusCode < 200 || result.StatusCode >= 300)
            {
                return ToolResult.Error("Asset generation service returned HTTP " + result.StatusCode, new JObject
                {
                    ["statusCode"] = result.StatusCode,
                    ["responsePreview"] = ToolHelpers.Truncate(result.Body ?? string.Empty, 1000)
                }, "http_error");
            }
            JToken parsed = null;
            try
            {
                parsed = string.IsNullOrEmpty(result.Body) ? null : JToken.Parse(result.Body);
            }
            catch
            {
                parsed = null;
            }
            string payloadUrl;
            string payloadBase64;
            string payloadText;
            ExtractPayload(parsed, out payloadUrl, out payloadBase64, out payloadText);
            var data = new JObject
            {
                ["statusCode"] = result.StatusCode,
                ["model"] = model,
                ["kind"] = kind,
                ["json"] = parsed != null ? (parsed.DeepClone()) : JValue.CreateNull(),
                ["rawPreview"] = parsed == null ? ToolHelpers.Truncate(result.Body ?? string.Empty, 4000) : null
            };
            if (!string.IsNullOrEmpty(payloadUrl))
            {
                data["url"] = payloadUrl;
            }
            if (!string.IsNullOrEmpty(savePath))
            {
                try
                {
                    byte[] bytes = null;
                    if (!string.IsNullOrEmpty(payloadBase64))
                    {
                        bytes = Convert.FromBase64String(StripDataUri(payloadBase64));
                    }
                    else if (!string.IsNullOrEmpty(payloadText) && kind != "image")
                    {
                        bytes = Encoding.UTF8.GetBytes(payloadText);
                    }
                    else if (!string.IsNullOrEmpty(payloadUrl))
                    {
                        HttpResult download = SendHttp("GET", payloadUrl, string.Empty, null, Math.Min(timeoutSeconds, 60), token);
                        if (!download.Completed || download.StatusCode < 200 || download.StatusCode >= 300)
                        {
                            return ToolResult.Error("Failed to download generated asset from URL", new JObject
                            {
                                ["url"] = payloadUrl,
                                ["statusCode"] = download.StatusCode,
                                ["error"] = download.Error
                            }, "http_error");
                        }
                        bytes = download.RawBytes;
                    }
                    if (bytes == null || bytes.Length == 0)
                    {
                        return ToolResult.Error("Generation response contained no downloadable payload", data, "no_payload");
                    }
                    if (!savePath.Contains("."))
                    {
                        savePath += kind == "image" ? ".png" : (kind == "audio" ? ".wav" : (kind == "model" ? ".glb" : ".txt"));
                    }
                    string fullPath = ToolHelpers.AssetPathToFullPath(savePath);
                    if (fullPath == null)
                    {
                        return ToolResult.Error("Invalid save_path", null, "invalid_path");
                    }
                    ToolHelpers.EnsureAssetFolderForFile(savePath);
                    File.WriteAllBytes(fullPath, bytes);
                    AssetDatabase.ImportAsset(savePath, ImportAssetOptions.ForceUpdate);
                    data["savedPath"] = savePath;
                    data["bytes"] = bytes.Length;
                }
                catch (Exception ex)
                {
                    return ToolResult.Error("Failed to save generated asset: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
                }
            }
            return ToolResult.Success("Asset generation completed", data);
        }

        private static string StripDataUri(string value)
        {
            string trimmed = value.Trim();
            int comma = trimmed.IndexOf(',');
            if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            {
                return trimmed.Substring(comma + 1);
            }
            return trimmed;
        }

        private static void ExtractPayload(JToken root, out string url, out string base64, out string text)
        {
            url = null;
            base64 = null;
            text = null;
            if (root == null)
            {
                return;
            }
            var candidates = new System.Collections.Generic.List<JToken>();
            candidates.Add(root);
            if (root.Type == JTokenType.Object)
            {
                JObject obj = (JObject)root;
                AddCandidate(candidates, obj["data"]);
                AddCandidate(candidates, obj["images"]);
                AddCandidate(candidates, obj["output"]);
                AddCandidate(candidates, obj["result"]);
                AddCandidate(candidates, obj["choices"]);
            }
            foreach (JToken candidate in candidates)
            {
                if (TryReadPayloadObject(candidate, ref url, ref base64, ref text))
                {
                    return;
                }
            }
        }

        private static void AddCandidate(System.Collections.Generic.List<JToken> candidates, JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
            {
                return;
            }
            if (token.Type == JTokenType.Array)
            {
                JArray array = (JArray)token;
                if (array.Count > 0)
                {
                    candidates.Add(array[0]);
                }
            }
            else
            {
                candidates.Add(token);
            }
        }

        private static bool TryReadPayloadObject(JToken candidate, ref string url, ref string base64, ref string text)
        {
            if (candidate == null)
            {
                return false;
            }
            if (candidate.Type == JTokenType.String)
            {
                string value = candidate.Value<string>() ?? string.Empty;
                if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    url = value;
                    return true;
                }
                if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && value.Contains(";base64,"))
                {
                    base64 = StripDataUri(value);
                    return true;
                }
                if (value.Length > 64)
                {
                    base64 = value;
                    return true;
                }
                return false;
            }
            if (candidate.Type != JTokenType.Object)
            {
                return false;
            }
            JObject obj = (JObject)candidate;
            string[] urlKeys = { "url", "image_url", "imageUrl", "image", "image_urls", "model_url", "modelUrl", "glb_url", "gltf_url" };
            for (int i = 0; i < urlKeys.Length; i++)
            {
                JToken token = obj[urlKeys[i]];
                if (token != null && token.Type == JTokenType.String)
                {
                    string value = token.Value<string>() ?? string.Empty;
                    if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = value;
                        return true;
                    }
                }
            }
            string[] base64Keys = { "b64_json", "base64", "image_base64", "audio_base64", "model_base64", "glb_base64" };
            for (int i = 0; i < base64Keys.Length; i++)
            {
                JToken token = obj[base64Keys[i]];
                if (token != null && token.Type == JTokenType.String)
                {
                    string value = token.Value<string>() ?? string.Empty;
                    if (value.Length > 0)
                    {
                        base64 = StripDataUri(value);
                        return true;
                    }
                }
            }
            string[] textKeys = { "text", "content", "output_text" };
            for (int i = 0; i < textKeys.Length; i++)
            {
                JToken token = obj[textKeys[i]];
                if (token != null && token.Type == JTokenType.String)
                {
                    text = token.Value<string>() ?? string.Empty;
                    return true;
                }
            }
            JToken message = obj["message"];
            if (message != null && message.Type == JTokenType.Object)
            {
                JToken content = message["content"];
                if (content != null && content.Type == JTokenType.String)
                {
                    text = content.Value<string>() ?? string.Empty;
                    return true;
                }
            }
            return false;
        }

        private static JObject TestConnection(McpToolContext ctx)
        {
            McpServerHost host = ResolveHost(ctx);
            McpServerSettings settings = host != null ? host.Settings : McpServerSettings.Load();
            string endpoint = settings.AssetGenEndpoint ?? string.Empty;
            if (string.IsNullOrEmpty(endpoint))
            {
                return ToolResult.Error("Asset generation endpoint is not configured", new JObject
                {
                    ["hint"] = "Set endpoint, model and apiKey via manage_asset_gen set_config or Tools/Unity MCP."
                }, "asset_gen_not_configured");
            }
            string apiKey = settings.AssetGenApiKey ?? string.Empty;
            CancellationToken token = ctx != null ? ctx.CancellationToken : CancellationToken.None;
            HttpResult result = SendHttp("GET", endpoint, apiKey, null, 15, token);
            if (!result.Completed)
            {
                return ToolResult.Error("Connection failed: " + result.Error, new JObject
                {
                    ["reachable"] = false,
                    ["endpoint"] = endpoint
                }, "connection_failed");
            }
            bool reachable = result.StatusCode > 0;
            return ToolResult.Success(reachable ? "Endpoint reachable (HTTP " + result.StatusCode + ")" : "Endpoint did not respond", new JObject
            {
                ["reachable"] = reachable,
                ["statusCode"] = result.StatusCode,
                ["endpoint"] = endpoint,
                ["responsePreview"] = ToolHelpers.Truncate(result.Body ?? string.Empty, 500)
            });
        }

        private static HttpResult SendHttp(string method, string url, string apiKey, string jsonBody, int timeoutSeconds, CancellationToken token)
        {
            var result = new HttpResult();
            try
            {
                Task<HttpResult> task = Task.Run(() =>
                {
                    var local = new HttpResult();
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    using (var client = new HttpClient())
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
                        client.Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds) + 5);
                        using (var request = new HttpRequestMessage(new HttpMethod(method), url))
                        {
                            if (!string.IsNullOrEmpty(apiKey))
                            {
                                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                            }
                            if (jsonBody != null && method != "GET")
                            {
                                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                            }
                            using (HttpResponseMessage response = client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult())
                            {
                                local.StatusCode = (int)response.StatusCode;
                                local.ContentType = response.Content != null && response.Content.Headers.ContentType != null
                                    ? response.Content.Headers.ContentType.ToString()
                                    : null;
                                local.RawBytes = response.Content != null
                                    ? response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                                    : new byte[0];
                                local.Body = response.Content != null && response.Content.Headers.ContentType != null &&
                                             response.Content.Headers.ContentType.MediaType != null &&
                                             response.Content.Headers.ContentType.MediaType.StartsWith("text", StringComparison.OrdinalIgnoreCase)
                                    ? Encoding.UTF8.GetString(local.RawBytes)
                                    : null;
                                if (local.Body == null)
                                {
                                    string decoded = Encoding.UTF8.GetString(local.RawBytes);
                                    local.Body = decoded;
                                }
                                local.Completed = true;
                            }
                        }
                    }
                    return local;
                });
                if (!task.Wait(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds) + 3)))
                {
                    result.Completed = false;
                    result.Error = "Request timed out";
                    return result;
                }
                return task.Result;
            }
            catch (AggregateException ex)
            {
                Exception inner = ex.Flatten().InnerException ?? ex;
                result.Completed = false;
                result.Error = inner.Message;
                return result;
            }
            catch (Exception ex)
            {
                result.Completed = false;
                result.Error = ex.Message;
                return result;
            }
        }
    }
}
