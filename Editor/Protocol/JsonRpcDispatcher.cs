using System;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Transport-agnostic JSON-RPC 2.0 dispatcher for MCP methods.</summary>
    public sealed class JsonRpcDispatcher
    {
        public McpServerHost Host;

        public JsonRpcDispatcher(McpServerHost host)
        {
            Host = host;
        }

        private McpSessionManager Sessions
        {
            get { return Host != null ? Host.Sessions : null; }
        }

        private ToolInvoker Invoker
        {
            get { return Host != null ? Host.Invoker : null; }
        }

        public JObject ErrorFor(JToken id, int code, string message, JToken data = null)
        {
            return McpProtocol.ErrorResponse(id, code, message, data);
        }

        public JArray ProcessBatch(JArray batch, McpSession session, Action<JObject> notificationSink)
        {
            var responses = new JArray();
            if (batch == null)
            {
                return responses;
            }
            for (int i = 0; i < batch.Count; i++)
            {
                JObject message = batch[i] as JObject;
                if (message == null)
                {
                    responses.Add(McpProtocol.ErrorResponse(null, -32600, "Invalid Request"));
                    continue;
                }
                JObject response = ProcessMessage(message, session, notificationSink);
                if (response != null)
                {
                    responses.Add(response);
                }
            }
            return responses;
        }

        public JObject ProcessMessage(JObject message, McpSession session, Action<JObject> notificationSink)
        {
            if (message == null)
            {
                return McpProtocol.ErrorResponse(null, -32600, "Invalid Request");
            }
            bool hasId = message.Property("id") != null;
            JToken id = message["id"];
            if (hasId && !McpProtocol.IsValidJsonRpcId(id))
            {
                return McpProtocol.ErrorResponse(null, -32600, "Invalid Request: invalid id");
            }
            string jsonrpc = message["jsonrpc"] != null ? message["jsonrpc"].Value<string>() : null;
            JToken methodToken = message["method"];
            string method = methodToken != null && methodToken.Type == JTokenType.String ? methodToken.Value<string>() : null;
            if (jsonrpc != "2.0" || string.IsNullOrEmpty(method))
            {
                return McpProtocol.ErrorResponse(id, -32600, "Invalid Request");
            }

            JObject parameters = message["params"] as JObject;
            if (session != null)
            {
                string detail = method == "tools/call" && parameters != null ? parameters.Value<string>("name") : null;
                session.LastMethod = string.IsNullOrEmpty(detail) ? method : method + ":" + detail;
            }
            if (!hasId)
            {
                try
                {
                    HandleNotification(method, parameters, session);
                }
                catch (Exception ex)
                {
                    McpLog.Warn("rpc", "Notification " + method + " failed: " + ex.Message);
                }
                return null;
            }

            if (Sessions != null && session != null && Sessions.RequireApproval && !session.Approved && method != "initialize" && method != "ping")
            {
                return McpProtocol.ErrorResponse(id, -32002, "Session is pending user approval",
                    new JObject { ["state"] = "pending_approval", ["sessionId"] = session.Id });
            }

            try
            {
                return DispatchRequest(method, id, parameters, session, notificationSink);
            }
            catch (OperationCanceledException)
            {
                McpLog.Warn("rpc", "Request " + method + " cancelled (editor stopping or reloading)");
                return McpProtocol.ErrorResponse(id, -32000, "Request cancelled: Unity Editor is stopping or reloading");
            }
            catch (Exception ex)
            {
                McpLog.Error("rpc", "Request " + method + " failed: " + ex.Message);
                return McpProtocol.ErrorResponse(id, -32603, "Internal error", new JObject { ["detail"] = Truncate(ex.Message, 500) });
            }
        }

        private void HandleNotification(string method, JObject parameters, McpSession session)
        {
            if (method == "notifications/cancelled")
            {
                JToken requestId = parameters != null ? parameters["requestId"] : null;
                string reason = parameters != null ? parameters.Value<string>("reason") : null;
                if (session != null && Sessions != null && requestId != null)
                {
                    bool cancelled = Sessions.CancelRequest(session, McpProtocol.IdKey(requestId));
                    McpLog.Info("rpc", "Cancel " + McpProtocol.IdKey(requestId) + (cancelled ? " (active)" : " (not active)") + (string.IsNullOrEmpty(reason) ? string.Empty : ": " + reason));
                }
                return;
            }
            if (method == "notifications/initialized")
            {
                if (session != null)
                {
                    session.Initialized = true;
                    if (Sessions != null)
                    {
                        Sessions.Touch(session);
                    }
                }
                return;
            }
            if (method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                return;
            }
        }

        private JObject DispatchRequest(string method, JToken id, JObject parameters, McpSession session, Action<JObject> notificationSink)
        {
            switch (method)
            {
                case "initialize":
                    return HandleInitialize(id, parameters, session);
                case "ping":
                    return McpProtocol.SuccessResponse(id, new JObject());
                case "tools/list":
                    return HandleToolsList(id);
                case "tools/call":
                    return HandleToolsCall(id, parameters, session, notificationSink);
                case "resources/list":
                    return McpProtocol.SuccessResponse(id, new JObject { ["resources"] = McpResources.ListResources(Host) });
                case "resources/templates/list":
                    return McpProtocol.SuccessResponse(id, new JObject { ["resourceTemplates"] = McpResources.ListResourceTemplates() });
                case "resources/read":
                    return HandleResourcesRead(id, parameters);
                case "prompts/list":
                    return McpProtocol.SuccessResponse(id, new JObject { ["prompts"] = McpResources.ListPrompts() });
                case "prompts/get":
                    return HandlePromptsGet(id, parameters);
                case "logging/setLevel":
                    return HandleSetLogLevel(id, parameters);
                default:
                    return McpProtocol.ErrorResponse(id, -32601, "Method not found: " + method);
            }
        }

        private JObject HandleInitialize(JToken id, JObject parameters, McpSession session)
        {
            if (session != null)
            {
                JObject clientInfo = parameters != null ? parameters["clientInfo"] as JObject : null;
                if (clientInfo != null)
                {
                    string clientName = clientInfo.Value<string>("name");
                    if (!string.IsNullOrEmpty(clientName))
                    {
                        session.ClientName = clientName;
                    }
                    string clientVersion = clientInfo.Value<string>("version");
                    if (!string.IsNullOrEmpty(clientVersion))
                    {
                        session.ClientVersion = clientVersion;
                    }
                }
                session.Initialized = true;
                if (Sessions != null)
                {
                    Sessions.Touch(session);
                }
                McpLog.Info("mcp", "Client initialized: " + (session.ClientName ?? "unknown") + " protocol " + session.ProtocolVersion + " transport " + (session.IsLegacy ? "sse" : "streamable-http"));
                return McpProtocol.SuccessResponse(id, BuildInitializeResult(session));
            }
            string requested = parameters != null ? parameters.Value<string>("protocolVersion") : null;
            string negotiated = McpProtocol.Negotiate(requested);
            var ephemeral = new McpSession { ProtocolVersion = negotiated };
            return McpProtocol.SuccessResponse(id, BuildInitializeResult(ephemeral));
        }

        public static JObject BuildInitializeResult(McpSession session)
        {
            string version = session != null && !string.IsNullOrEmpty(session.ProtocolVersion) ? session.ProtocolVersion : McpProtocol.LatestVersion;
            return new JObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JObject
                {
                    ["tools"] = new JObject { ["listChanged"] = true },
                    ["resources"] = new JObject { ["subscribe"] = false, ["listChanged"] = false },
                    ["prompts"] = new JObject { ["listChanged"] = false },
                    ["logging"] = new JObject()
                },
                ["serverInfo"] = new JObject
                {
                    ["name"] = "UnityMcp",
                    ["title"] = "Unity MCP Bridge",
                    ["version"] = McpCompat.PackageVersion
                },
                ["instructions"] = "Unity Editor MCP bridge. Call tools/list to see enabled tools, use manage_editor get_state for editor status, and call tools with an action parameter. Tool results use the envelope {success, message, data}."
            };
        }

        private JObject HandleToolsList(JToken id)
        {
            var tools = new JArray();
            if (Host != null && Host.Registry != null)
            {
                foreach (ToolDescriptor descriptor in Host.Registry.GetExposedTools())
                {
                    tools.Add(descriptor.ToToolJson());
                }
            }
            return McpProtocol.SuccessResponse(id, new JObject { ["tools"] = tools });
        }

        private JObject HandleToolsCall(JToken id, JObject parameters, McpSession session, Action<JObject> notificationSink)
        {
            if (parameters == null)
            {
                return McpProtocol.ErrorResponse(id, -32602, "Invalid params: missing tool name");
            }
            JToken nameToken = parameters["name"];
            string name = nameToken != null && nameToken.Type == JTokenType.String ? nameToken.Value<string>() : null;
            if (string.IsNullOrEmpty(name))
            {
                return McpProtocol.ErrorResponse(id, -32602, "Invalid params: missing tool name");
            }
            JToken argsToken = parameters["arguments"];
            JObject arguments;
            if (argsToken == null || argsToken.Type == JTokenType.Null)
            {
                arguments = new JObject();
            }
            else
            {
                arguments = argsToken as JObject;
                if (arguments == null)
                {
                    return McpProtocol.ErrorResponse(id, -32602, "Invalid params: arguments must be an object");
                }
            }
            if (Invoker == null)
            {
                return McpProtocol.ErrorResponse(id, -32603, "Tool invoker not initialized");
            }

            string protocolVersion = session != null && !string.IsNullOrEmpty(session.ProtocolVersion) ? session.ProtocolVersion : McpProtocol.LatestVersion;
            string idKey = McpProtocol.IdKey(id);
            var context = new McpToolContext
            {
                SessionId = session != null ? session.Id : null,
                ProtocolVersion = protocolVersion,
                RequestId = idKey,
                Host = Host
            };

            CancellationToken shutdown = Host != null ? Host.ShutdownToken : CancellationToken.None;
            JToken progressToken = parameters["_meta"] != null ? parameters["_meta"]["progressToken"] : null;
            if (progressToken != null && notificationSink != null)
            {
                context.ProgressSink = delegate(double? progress, double? total, string message)
                {
                    var progressParams = new JObject
                    {
                        ["progressToken"] = progressToken,
                        ["progress"] = progress.HasValue ? new JValue(progress.Value) : new JValue(0)
                    };
                    if (total.HasValue)
                    {
                        progressParams["total"] = new JValue(total.Value);
                    }
                    if (!string.IsNullOrEmpty(message))
                    {
                        progressParams["message"] = message;
                    }
                    var notification = new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "notifications/progress",
                        ["params"] = progressParams
                    };
                    try
                    {
                        notificationSink(notification);
                    }
                    catch
                    {
                    }
                };
            }

            CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            context.CancellationToken = linked.Token;
            if (session != null && Sessions != null)
            {
                Sessions.RegisterRequest(session, idKey, linked);
            }
            try
            {
                JObject envelope = Invoker.Invoke(name, arguments, context);
                if (envelope == null)
                {
                    envelope = ToolResult.Error("Tool returned no result");
                }
                bool ok = ToolResult.IsSuccess(envelope);
                JObject publicEnvelope = (JObject)envelope.DeepClone();
                var imageContents = new JArray();
                ExtractImages(publicEnvelope, imageContents);
                string text = publicEnvelope.ToString(Newtonsoft.Json.Formatting.None);
                var content = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = text
                    }
                };
                for (int i = 0; i < imageContents.Count; i++)
                {
                    content.Add(imageContents[i]);
                }
                var result = new JObject
                {
                    ["content"] = content,
                    ["isError"] = !ok
                };
                if (McpProtocol.SupportsStructuredContent(protocolVersion))
                {
                    result["structuredContent"] = publicEnvelope.DeepClone();
                }
                if (progressToken != null)
                {
                    result["_meta"] = new JObject { ["progressToken"] = progressToken.DeepClone() };
                }
                return McpProtocol.SuccessResponse(id, result);
            }
            finally
            {
                if (session != null && Sessions != null)
                {
                    Sessions.UnregisterRequest(session, idKey, linked);
                }
                try
                {
                    linked.Dispose();
                }
                catch
                {
                }
            }
        }

        private static void ExtractImages(JObject envelope, JArray imageContents)
        {
            JObject data = envelope != null ? envelope["data"] as JObject : null;
            JArray images = data != null ? data["images"] as JArray : null;
            if (images == null)
            {
                return;
            }
            for (int i = images.Count - 1; i >= 0; i--)
            {
                JObject image = images[i] as JObject;
                if (image == null)
                {
                    images.RemoveAt(i);
                    continue;
                }
                string base64 = image.Value<string>("data");
                if (string.IsNullOrEmpty(base64))
                {
                    images.RemoveAt(i);
                    continue;
                }
                string mimeType = image.Value<string>("mimeType");
                if (string.IsNullOrEmpty(mimeType))
                {
                    mimeType = "image/png";
                }
                imageContents.Insert(0, new JObject
                {
                    ["type"] = "image",
                    ["data"] = base64,
                    ["mimeType"] = mimeType
                });
                image.Remove("data");
            }
            if (images.Count == 0)
            {
                data.Remove("images");
            }
        }

        private JObject HandleResourcesRead(JToken id, JObject parameters)
        {
            string uri = parameters != null ? parameters.Value<string>("uri") : null;
            if (string.IsNullOrEmpty(uri))
            {
                return McpProtocol.ErrorResponse(id, -32602, "Invalid params: missing uri");
            }
            string mimeType;
            string text;
            string error;
            if (!McpResources.TryReadResource(uri, Host, out mimeType, out text, out error))
            {
                return McpProtocol.ErrorResponse(id, -32002, string.IsNullOrEmpty(error) ? "Resource not found" : error,
                    new JObject { ["uri"] = uri });
            }
            return McpProtocol.SuccessResponse(id, new JObject
            {
                ["contents"] = new JArray
                {
                    new JObject
                    {
                        ["uri"] = uri,
                        ["mimeType"] = mimeType,
                        ["text"] = text
                    }
                }
            });
        }

        private JObject HandlePromptsGet(JToken id, JObject parameters)
        {
            string name = parameters != null ? parameters.Value<string>("name") : null;
            if (string.IsNullOrEmpty(name))
            {
                return McpProtocol.ErrorResponse(id, -32602, "Invalid params: missing prompt name");
            }
            JObject arguments = parameters != null ? parameters["arguments"] as JObject : null;
            JObject result;
            string error;
            int errorCode;
            if (!McpResources.TryGetPrompt(name, arguments, out result, out error, out errorCode))
            {
                return McpProtocol.ErrorResponse(id, errorCode == 0 ? -32602 : errorCode, error);
            }
            return McpProtocol.SuccessResponse(id, result);
        }

        private JObject HandleSetLogLevel(JToken id, JObject parameters)
        {
            string level = parameters != null ? parameters.Value<string>("level") : null;
            string[] levels = { "debug", "info", "notice", "warning", "error", "critical", "alert", "emergency" };
            if (string.IsNullOrEmpty(level) || Array.IndexOf(levels, level.ToLowerInvariant()) < 0)
            {
                return McpProtocol.ErrorResponse(id, -32602, "Invalid params: unknown log level");
            }
            return McpProtocol.SuccessResponse(id, new JObject());
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max) + "...";
        }
    }
}
