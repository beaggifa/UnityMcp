using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    /// <summary>Handles the legacy HTTP+SSE transport: GET /sse opens the stream, POST /messages sends requests.</summary>
    public sealed class LegacySseHandler
    {
        private readonly McpServerHost _host;
        public int HeartbeatMs = 15000;

        public LegacySseHandler(McpServerHost host)
        {
            _host = host;
        }

        private static HttpResponse Error(int status, int code, string message, JToken data = null, JToken id = null)
        {
            return HttpResponse.Json(status, McpProtocol.ErrorResponse(id, code, message, data));
        }

        public Task<HttpResponse> HandleSseAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            HttpResponse unavailable = _host.GetUnavailableResponse();
            if (unavailable != null)
            {
                return Task.FromResult(unavailable);
            }
            McpSession session = _host.Sessions.Create(McpProtocol.LegacyVersion, request.GetHeader("User-Agent"), null, null, true);
            var subscriber = new SseSubscriber { SessionId = session.Id };
            _host.Sessions.AddSubscriber(session, subscriber);
            string endpoint = "/messages?sessionId=" + Uri.EscapeDataString(session.Id);

            HttpResponse response = HttpResponse.Stream(async delegate(Stream stream, HttpRequest req, CancellationToken ct)
            {
                var writer = new SseWriter(stream);
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _host.ShutdownToken))
                {
                    CancellationToken linked = linkedCts.Token;
                    try
                    {
                        await writer.WriteEventAsync("endpoint", endpoint, linked).ConfigureAwait(false);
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
                        McpLog.Warn("sse", "Legacy SSE stream ended: " + ex.Message);
                    }
                    finally
                    {
                        _host.Sessions.Remove(session.Id);
                        subscriber.Close();
                    }
                }
            });
            response.Headers["Mcp-Session-Id"] = session.Id;
            return Task.FromResult(response);
        }

        public Task<HttpResponse> HandleMessagesAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            HttpResponse unavailable = _host.GetUnavailableResponse();
            if (unavailable != null)
            {
                return Task.FromResult(unavailable);
            }
            string sessionId = request.GetQuery("sessionId");
            if (string.IsNullOrEmpty(sessionId))
            {
                return Task.FromResult(Error(400, -32000, "Missing sessionId query parameter"));
            }
            McpSession session = _host.Sessions.Get(sessionId);
            if (session == null)
            {
                return Task.FromResult(Error(404, -32001, "Session not found"));
            }
            if (!session.IsLegacy)
            {
                return Task.FromResult(Error(400, -32000, "Session does not belong to the SSE transport"));
            }
            JToken payload;
            string parseError;
            if (!McpProtocol.TryParseJson(request.BodyText, out payload, out parseError))
            {
                return Task.FromResult(Error(400, -32700, "Parse error: " + parseError));
            }
            JObject message = payload as JObject;
            if (message == null)
            {
                return Task.FromResult(Error(400, -32600, "Invalid Request: legacy transport accepts a single JSON-RPC message"));
            }
            _host.Sessions.Touch(session);
            Action<JObject> sink = delegate(JObject notification)
            {
                _host.Sessions.SendToSession(session, notification);
            };
            CancellationToken hostToken = _host.ShutdownToken;
            Task.Run(delegate
            {
                try
                {
                    if (hostToken.IsCancellationRequested || _host.IsStopping)
                    {
                        McpLog.Warn("sse", "Legacy dispatch skipped because the server is stopping");
                        return;
                    }
                    JObject response = _host.Dispatcher.ProcessMessage(message, session, sink);
                    if (response != null)
                    {
                        _host.Sessions.SendToSession(session, response);
                    }
                }
                catch (Exception ex)
                {
                    McpLog.Error("sse", "Legacy dispatch failed: " + ex.Message);
                    JObject error = McpProtocol.ErrorResponse(message["id"], -32603, "Internal error", new JObject { ["detail"] = ex.Message });
                    _host.Sessions.SendToSession(session, error);
                }
            });
            return Task.FromResult(HttpResponse.Empty(202));
        }
    }
}
