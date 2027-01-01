using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace UnityMcp.Relay.Tests
{
    /// <summary>Behaves like the Unity Editor MCP Streamable HTTP endpoint for relay tests.</summary>
    public sealed class FakeMcp : IDisposable
    {
        private readonly object _sync = new object();
        private readonly List<Channel<string>> _sseChannels = new List<Channel<string>>();
        private int _sessionCounter;
        private int _toolsListCount;

        public StubMcpServer Server;
        public string ActiveSessionId;
        public string ProtocolVersionResult = "2025-06-18";
        public Func<StubRequest, Task<StubResponse>> OnToolsCall;
        public Func<StubRequest, Task<StubResponse>> OnToolsList;
        public Func<StubRequest, Task<StubResponse>> OnOtherRequest;
        public Action<string> OnEvent;
        public TaskCompletionSource<bool> SseConnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeMcp(int port = 0)
        {
            Server = new StubMcpServer(HandleAsync, port);
        }

        public string Url
        {
            get { return Server.Url; }
        }

        public int InitializeCount { get; private set; }
        public int ToolsCallCount { get; private set; }
        public int ToolsListCount
        {
            get { return _toolsListCount; }
        }
        public List<string> InitializeSessionIds { get; private set; } = new List<string>();

        public void Record(string text)
        {
            OnEvent?.Invoke(text);
        }

        public int PushNotification(string jsonRpcMessage)
        {
            int delivered = 0;
            lock (_sync)
            {
                foreach (Channel<string> channel in _sseChannels)
                {
                    if (channel.Writer.TryWrite(jsonRpcMessage))
                    {
                        delivered++;
                    }
                }
            }
            return delivered;
        }

        public int SseClientCount
        {
            get
            {
                lock (_sync)
                {
                    return _sseChannels.Count;
                }
            }
        }

        public List<JsonElement> RequestsOfMethod(string method)
        {
            var list = new List<JsonElement>();
            foreach (StubRequest request in Server.Snapshot())
            {
                if (request.Method == "POST" && request.Body.IndexOf("\"" + method + "\"", StringComparison.Ordinal) >= 0)
                {
                    list.Add(request.Json());
                }
            }
            return list;
        }

        private async Task<StubResponse> HandleAsync(StubRequest request, CancellationToken cancellationToken)
        {
            if (request.Method == "GET")
            {
                return HandleSse(request);
            }
            if (request.Method == "DELETE")
            {
                OnEvent?.Invoke("DELETE:" + (request.Header("Mcp-Session-Id") ?? string.Empty));
                return new StubResponse { Status = 202 };
            }
            JsonElement root = request.Json();
            if (root.ValueKind == JsonValueKind.Array)
            {
                return JsonRpc(200, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32600,\"message\":\"batch not supported in stub\"}}");
            }
            string method = root.GetProperty("method").GetString();
            bool hasId = root.TryGetProperty("id", out JsonElement idElement) && idElement.ValueKind != JsonValueKind.Null;
            string idRaw = hasId ? idElement.GetRawText() : "null";

            if (method == "initialize")
            {
                string sessionId;
                lock (_sync)
                {
                    InitializeCount++;
                    sessionId = "session-" + (++_sessionCounter).ToString();
                    ActiveSessionId = sessionId;
                    InitializeSessionIds.Add(sessionId);
                }
                OnEvent?.Invoke("initialize:" + sessionId);
                string body = "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":{\"protocolVersion\":\"" + ProtocolVersionResult
                    + "\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"UnityMcp\",\"version\":\"test\"}}}";
                return JsonRpc(200, body, "Mcp-Session-Id", sessionId);
            }
            if (method == "notifications/initialized")
            {
                OnEvent?.Invoke("initialized:" + (request.Header("Mcp-Session-Id") ?? string.Empty));
                return new StubResponse { Status = 202 };
            }

            string session = request.Header("Mcp-Session-Id");
            if (string.IsNullOrEmpty(session) || session != ActiveSessionId)
            {
                OnEvent?.Invoke("session-invalid:" + method + ":" + (session ?? string.Empty));
                return JsonRpc(404, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32001,\"message\":\"Mcp-Session-Id not found\"}}");
            }

            if (!hasId)
            {
                OnEvent?.Invoke("notification:" + method + ":" + session);
                return new StubResponse { Status = 202 };
            }
            if (method == "tools/list")
            {
                if (OnToolsList != null)
                {
                    return await OnToolsList(request).ConfigureAwait(false);
                }
                int count;
                lock (_sync)
                {
                    count = ++_toolsListCount;
                }
                OnEvent?.Invoke("tools/list:" + count);
                return JsonRpc(200, "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":{\"tools\":[{\"name\":\"ping\",\"generation\":" + count + "}]}}");
            }
            if (method == "tools/call")
            {
                lock (_sync)
                {
                    ToolsCallCount++;
                }
                OnEvent?.Invoke("tools/call:" + session);
                if (OnToolsCall != null)
                {
                    return await OnToolsCall(request).ConfigureAwait(false);
                }
                return JsonRpc(200, "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}}");
            }
            if (OnOtherRequest != null)
            {
                return await OnOtherRequest(request).ConfigureAwait(false);
            }
            return JsonRpc(200, "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":{}}");
        }

        private StubResponse HandleSse(StubRequest request)
        {
            string session = request.Header("Mcp-Session-Id");
            if (string.IsNullOrEmpty(session) || session != ActiveSessionId)
            {
                return StubResponse.Json(404, "{\"error\":\"session not found\"}");
            }
            var channel = Channel.CreateUnbounded<string>();
            lock (_sync)
            {
                _sseChannels.Add(channel);
            }
            SseConnected.TrySetResult(true);
            return StubResponse.SseStream(async (stream, token) =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        string payload = await channel.Reader.ReadAsync(token).ConfigureAwait(false);
                        byte[] bytes = Encoding.UTF8.GetBytes("event: message\ndata: " + payload + "\n\n");
                        await stream.WriteAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false);
                        await stream.FlushAsync(token).ConfigureAwait(false);
                    }
                }
                catch
                {
                }
                finally
                {
                    lock (_sync)
                    {
                        _sseChannels.Remove(channel);
                    }
                }
            });
        }

        public static StubResponse JsonRpc(int status, string body, params string[] headerPairs)
        {
            return StubResponse.Json(status, body, headerPairs);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                foreach (Channel<string> channel in _sseChannels)
                {
                    channel.Writer.TryComplete();
                }
                _sseChannels.Clear();
            }
            Server.Dispose();
        }
    }
}
