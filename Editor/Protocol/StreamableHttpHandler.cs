using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Handles Streamable HTTP transport on /mcp: POST messages, GET SSE notification stream, DELETE session.</summary>
    public sealed class StreamableHttpHandler
    {
        private readonly McpServerHost _host;
        public int HeartbeatMs = 15000;

        public StreamableHttpHandler(McpServerHost host)
        {
            _host = host;
        }

        public Task<HttpResponse> HandleAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            HttpResponse unavailable = _host.GetUnavailableResponse();
            if (unavailable != null)
            {
                return Task.FromResult(unavailable);
            }
            if (request.Method == "POST")
            {
                return HandlePostAsync(request, cancellationToken);
            }
            if (request.Method == "GET")
            {
                return Task.FromResult(HandleGet(request));
            }
            if (request.Method == "DELETE")
            {
                return Task.FromResult(HandleDelete(request));
            }
            HttpResponse methodNotAllowed = Error(405, -32600, "Method not allowed");
            methodNotAllowed.Headers["Allow"] = "POST, GET, DELETE";
            return Task.FromResult(methodNotAllowed);
        }

        private static HttpResponse Error(int status, int code, string message, JToken data = null, JToken id = null)
        {
            return HttpResponse.Json(status, McpProtocol.ErrorResponse(id, code, message, data));
        }

        private Task<HttpResponse> HandlePostAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            string contentType = request.GetHeader("Content-Type");
            if (string.IsNullOrEmpty(contentType) || contentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return Task.FromResult(Error(415, -32600, "Content-Type must be application/json"));
            }

            string protocolHeader = request.GetHeader("MCP-Protocol-Version");
            if (!string.IsNullOrEmpty(protocolHeader) && !McpProtocol.IsSupported(protocolHeader))
            {
                return Task.FromResult(Error(400, -32600, "Unsupported MCP-Protocol-Version: " + protocolHeader));
            }

            JToken payload;
            string parseError;
            if (!McpProtocol.TryParseJson(request.BodyText, out payload, out parseError))
            {
                return Task.FromResult(Error(400, -32700, "Parse error: " + parseError));
            }

            JArray batch = payload as JArray;
            if (batch != null)
            {
                return Task.FromResult(HandleBatch(request, batch));
            }

            JObject message = payload as JObject;
            if (message == null)
            {
                return Task.FromResult(Error(400, -32600, "Invalid Request"));
            }

            string sessionHeader = request.GetHeader("Mcp-Session-Id");
            string method = message["method"] != null && message["method"].Type == JTokenType.String ? message["method"].Value<string>() : null;

            if (method == "initialize")
            {
                JObject parameters = message["params"] as JObject;
                string requested = parameters != null ? parameters.Value<string>("protocolVersion") : null;
                string negotiated = McpProtocol.Negotiate(requested);
                string clientName = null;
                string clientVersion = null;
                JObject clientInfo = parameters != null ? parameters["clientInfo"] as JObject : null;
                if (clientInfo != null)
                {
                    clientName = clientInfo.Value<string>("name");
                    clientVersion = clientInfo.Value<string>("version");
                }
                McpSession session = _host.Sessions.Create(negotiated, request.GetHeader("User-Agent"), clientName, clientVersion, false);
                JObject response = _host.Dispatcher.ProcessMessage(message, session, delegate(JObject notification)
                {
                    _host.Sessions.SendToSession(session, notification);
                });
                HttpResponse httpResponse = HttpResponse.Json(200, response ?? McpProtocol.ErrorResponse(message["id"], -32603, "Initialize failed"));
                httpResponse.Headers["Mcp-Session-Id"] = session.Id;
                return Task.FromResult(httpResponse);
            }

            if (string.IsNullOrEmpty(sessionHeader))
            {
                return Task.FromResult(Error(400, -32000, "Missing Mcp-Session-Id header", null, message["id"]));
            }
            McpSession existing = _host.Sessions.Get(sessionHeader);
            if (existing == null)
            {
                return Task.FromResult(Error(404, -32001, "Session not found", null, message["id"]));
            }
            _host.Sessions.Touch(existing);

            Action<JObject> sink = delegate(JObject notification)
            {
                _host.Sessions.SendToSession(existing, notification);
            };
            JObject responseMessage = _host.Dispatcher.ProcessMessage(message, existing, sink);
            if (responseMessage == null)
            {
                return Task.FromResult(HttpResponse.Empty(202));
            }
            return Task.FromResult(HttpResponse.Json(200, responseMessage));
        }

        private HttpResponse HandleBatch(HttpRequest request, JArray batch)
        {
            if (batch.Count == 0)
            {
                return HttpResponse.Json(200, McpProtocol.ErrorResponse(null, -32600, "Invalid Request: empty batch"));
            }
            string sessionHeader = request.GetHeader("Mcp-Session-Id");
            if (string.IsNullOrEmpty(sessionHeader))
            {
                return Error(400, -32000, "Missing Mcp-Session-Id header");
            }
            McpSession session = _host.Sessions.Get(sessionHeader);
            if (session == null)
            {
                return Error(404, -32001, "Session not found");
            }
            if (!McpProtocol.IsBatchAllowed(session.ProtocolVersion))
            {
                return Error(400, -32600, "JSON-RPC batching is not supported in MCP protocol version " + session.ProtocolVersion,
                    new JObject { ["protocolVersion"] = session.ProtocolVersion });
            }
            for (int i = 0; i < batch.Count; i++)
            {
                JObject item = batch[i] as JObject;
                if (item != null && item["method"] != null && item["method"].Type == JTokenType.String && item["method"].Value<string>() == "initialize")
                {
                    var responses = new JArray();
                    for (int j = 0; j < batch.Count; j++)
                    {
                        JObject element = batch[j] as JObject;
                        if (element != null && element["method"] != null && element["method"].Type == JTokenType.String && element["method"].Value<string>() == "initialize")
                        {
                            responses.Add(McpProtocol.ErrorResponse(element["id"], -32600, "initialize must not be sent in a batch"));
                        }
                        else if (element == null)
                        {
                            responses.Add(McpProtocol.ErrorResponse(null, -32600, "Invalid Request"));
                        }
                        else
                        {
                            JObject response = _host.Dispatcher.ProcessMessage(element, session, sinkForSession(session));
                            if (response != null)
                            {
                                responses.Add(response);
                            }
                        }
                    }
                    return HttpResponse.Json(200, responses);
                }
            }
            _host.Sessions.Touch(session);
            JArray batchResponses = _host.Dispatcher.ProcessBatch(batch, session, sinkForSession(session));
            if (batchResponses.Count == 0)
            {
                return HttpResponse.Empty(202);
            }
            return HttpResponse.Json(200, batchResponses);
        }

        private Action<JObject> sinkForSession(McpSession session)
        {
            return delegate(JObject notification)
            {
                _host.Sessions.SendToSession(session, notification);
            };
        }

        private HttpResponse HandleGet(HttpRequest request)
        {
            string sessionHeader = request.GetHeader("Mcp-Session-Id");
            if (string.IsNullOrEmpty(sessionHeader))
            {
                return Error(400, -32000, "Missing Mcp-Session-Id header");
            }
            McpSession session = _host.Sessions.Get(sessionHeader);
            if (session == null)
            {
                return Error(404, -32001, "Session not found");
            }
            if (session.IsLegacy)
            {
                return Error(400, -32000, "Session belongs to the legacy SSE transport");
            }
            string accept = request.GetHeader("Accept");
            if (!string.IsNullOrEmpty(accept) && accept.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) < 0 && accept.IndexOf("*/*", StringComparison.Ordinal) < 0)
            {
                return Error(406, -32600, "Accept must include text/event-stream");
            }
            _host.Sessions.Touch(session);
            var subscriber = new SseSubscriber { SessionId = session.Id };
            _host.Sessions.AddSubscriber(session, subscriber);
            HttpResponse streamResponse = HttpResponse.Stream(async delegate(Stream stream, HttpRequest req, CancellationToken token)
            {
                var writer = new SseWriter(stream);
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token, _host.ShutdownToken))
                {
                    CancellationToken linked = linkedCts.Token;
                    try
                    {
                        await writer.WriteCommentAsync("connected", linked).ConfigureAwait(false);
                        while (!linked.IsCancellationRequested && !subscriber.IsClosed)
                        {
                            string next = await subscriber.WaitNextAsync(HeartbeatMs, linked).ConfigureAwait(false);
                            if (linked.IsCancellationRequested || subscriber.IsClosed)
                            {
                                break;
                            }
                            if (next == null)
                            {
                                await writer.WriteCommentAsync("ping", linked).ConfigureAwait(false);
                            }
                            else
                            {
                                await writer.WriteEventAsync("message", next, linked).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (IOException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    catch (Exception ex)
                    {
                        McpLog.Warn("sse", "Streamable GET stream ended: " + ex.Message);
                    }
                    finally
                    {
                        _host.Sessions.RemoveSubscriber(session, subscriber);
                        subscriber.Close();
                    }
                }
            });
            streamResponse.Headers["Mcp-Session-Id"] = session.Id;
            return streamResponse;
        }

        private HttpResponse HandleDelete(HttpRequest request)
        {
            string sessionHeader = request.GetHeader("Mcp-Session-Id");
            if (string.IsNullOrEmpty(sessionHeader))
            {
                return Error(400, -32000, "Missing Mcp-Session-Id header");
            }
            McpSession session = _host.Sessions.Get(sessionHeader);
            if (session == null)
            {
                return Error(404, -32001, "Session not found");
            }
            _host.Sessions.Remove(session.Id);
            HttpResponse response = HttpResponse.Empty(204);
            response.Headers["Mcp-Session-Id"] = session.Id;
            return response;
        }
    }
}
