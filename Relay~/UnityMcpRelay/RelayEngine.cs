using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace UnityMcp.Relay
{
    /// <summary>
    /// stdio &lt;-&gt; Streamable HTTP relay engine. Reads newline-delimited JSON-RPC messages, forwards
    /// them to the Unity Editor's /mcp endpoint and writes responses/notifications back to stdout.
    /// </summary>
    public sealed class RelayEngine : IDisposable
    {
        private const int CacheProbeSeconds = 2;

        private readonly RelayOptions _options;
        private readonly TextReader _input;
        private readonly IRelayOutput _output;
        private readonly EndpointResolver _resolver;
        private readonly RelayCache _cache;
        private readonly Action<string> _log;
        private readonly HttpClient _http;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly SemaphoreSlim _handshakeGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, PendingRequest> _pending = new ConcurrentDictionary<string, PendingRequest>();
        private readonly ConcurrentDictionary<int, Task> _tasks = new ConcurrentDictionary<int, Task>();

        private readonly object _sessionSync = new object();
        private string _sessionId;
        private string _protocolVersion;
        private string _initParamsJson;
        private long _sessionGeneration;
        private bool _notificationLoopStarted;
        private Task _notificationTask;
        private int _handshakeCounter;
        private int _taskSequence;
        private int _shutdownDone;

        private enum UpstreamOutcome
        {
            Response,
            Empty,
            SessionInvalid,
            Unavailable,
            ConnectionLost,
            Failed,
            Cancelled
        }

        private sealed class UpstreamResult
        {
            public UpstreamOutcome Outcome;
            public int Status;
            public string Body;
            public string SessionId;
            public string ProtocolVersion;
            public string UsedSessionId;
            public string Detail;

            public bool IsOk
            {
                get { return Outcome == UpstreamOutcome.Response && !string.IsNullOrEmpty(SessionId); }
            }

            public static UpstreamResult Failure(string detail)
            {
                return new UpstreamResult { Outcome = UpstreamOutcome.Unavailable, Detail = detail };
            }
        }

        private sealed class PendingRequest
        {
            public CancellationTokenSource Cts;
        }

        public RelayEngine(RelayOptions options, TextReader input, IRelayOutput output, string cacheDirectory = null, Action<string> log = null)
        {
            _options = options ?? new RelayOptions();
            _input = input;
            _output = output;
            _resolver = new EndpointResolver(_options);
            string directory = cacheDirectory ?? RelayCache.DefaultDirectory();
            _cache = new RelayCache(_options.UseCache ? directory : null, RelayCache.Key(_options));
            _log = log ?? delegate { };
            _http = CreateHttpClient();
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(4),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
                AutomaticDecompression = DecompressionMethods.None
            };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        private string CurrentSessionId
        {
            get
            {
                lock (_sessionSync)
                {
                    return _sessionId;
                }
            }
        }

        private string CurrentProtocolVersion
        {
            get
            {
                lock (_sessionSync)
                {
                    return _protocolVersion;
                }
            }
        }

        public async Task RunAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using (cancellationToken.Register(delegate { _shutdown.Cancel(); }))
                {
                    string line;
                    while ((line = _input.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }
                        string message = line.Trim();
                        if (IsInitializeRequest(message))
                        {
                            // Keep initialize in order with everything that follows on stdin.
                            await HandleMessageAsync(message).ConfigureAwait(false);
                        }
                        else
                        {
                            int sequence = Interlocked.Increment(ref _taskSequence);
                            Task task = Task.Run(() => HandleMessageAsync(message));
                            _tasks[sequence] = task;
                            _ = task.ContinueWith(
                                delegate(Task finished)
                                {
                                    Task ignored;
                                    _tasks.TryRemove(sequence, out ignored);
                                    if (finished.IsFaulted)
                                    {
                                        Log("Unhandled relay error: " + finished.Exception);
                                    }
                                },
                                CancellationToken.None,
                                TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                        }
                    }
                }
            }
            finally
            {
                await ShutdownAsync().ConfigureAwait(false);
            }
        }

        private static bool IsInitializeRequest(string message)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(message))
                {
                    JsonElement root = document.RootElement;
                    JsonElement method;
                    return root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("method", out method)
                        && method.ValueKind == JsonValueKind.String
                        && method.GetString() == "initialize";
                }
            }
            catch
            {
                return false;
            }
        }

        private async Task HandleMessageAsync(string message)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(message);
            }
            catch
            {
                WriteError(null, -32700, "Parse error");
                return;
            }
            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    await HandleOpaqueAsync(message).ConfigureAwait(false);
                    return;
                }
                if (root.ValueKind != JsonValueKind.Object)
                {
                    WriteError(null, -32600, "Invalid Request");
                    return;
                }
                JsonElement methodElement;
                string method = root.TryGetProperty("method", out methodElement) && methodElement.ValueKind == JsonValueKind.String
                    ? methodElement.GetString()
                    : null;
                JsonElement idElement;
                bool hasId = root.TryGetProperty("id", out idElement) && idElement.ValueKind != JsonValueKind.Null;
                string idRaw = hasId ? idElement.GetRawText() : null;
                string idKey = hasId ? idRaw : null;
                JsonElement paramsElement;
                string paramsRaw = root.TryGetProperty("params", out paramsElement) && paramsElement.ValueKind != JsonValueKind.Null
                    ? paramsElement.GetRawText()
                    : null;

                if (method == "initialize" && hasId)
                {
                    await HandleInitializeAsync(message, paramsRaw, idRaw, idKey).ConfigureAwait(false);
                }
                else if (method == "notifications/cancelled" && !hasId)
                {
                    await HandleCancelledAsync(paramsRaw).ConfigureAwait(false);
                }
                else if (hasId)
                {
                    if (string.IsNullOrEmpty(method))
                    {
                        WriteError(idRaw, -32600, "Invalid Request");
                        return;
                    }
                    await HandleRequestAsync(message, method, idRaw, idKey).ConfigureAwait(false);
                }
                else
                {
                    await HandleNotificationAsync(message, method).ConfigureAwait(false);
                }
            }
        }

        private async Task HandleInitializeAsync(string json, string paramsRaw, string idRaw, string idKey)
        {
            lock (_sessionSync)
            {
                _initParamsJson = string.IsNullOrEmpty(paramsRaw) ? "{}" : paramsRaw;
            }
            var pending = new PendingRequest { Cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token) };
            _pending[idKey] = pending;
            try
            {
                string cached = _cache.LoadInitialize();
                int window = cached != null ? Math.Min(_options.RetrySeconds, CacheProbeSeconds) : _options.RetrySeconds;
                UpstreamResult result = await SendToUpstreamAsync(json, false, window, pending.Cts.Token).ConfigureAwait(false);
                if (result.Outcome == UpstreamOutcome.Response)
                {
                    if (!string.IsNullOrEmpty(result.Body))
                    {
                        string compact = Compact(result.Body);
                        WriteLine(compact);
                        CacheInitialize(compact);
                    }
                    if (!string.IsNullOrEmpty(result.SessionId))
                    {
                        SetSession(result.SessionId, result.ProtocolVersion);
                    }
                    return;
                }
                if (result.Outcome == UpstreamOutcome.Empty || result.Outcome == UpstreamOutcome.Cancelled)
                {
                    return;
                }
                if (cached != null)
                {
                    Log("Unity Editor is unreachable (" + Describe(result) + "); answering initialize from cache");
                    WriteRawJson("{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":" + cached + "}");
                    return;
                }
                WriteError(idRaw, -32000, "Unity Editor is unreachable: " + Describe(result));
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                PendingRequest ignored;
                _pending.TryRemove(idKey, out ignored);
                pending.Cts.Dispose();
            }
        }

        private async Task HandleRequestAsync(string json, string method, string idRaw, string idKey)
        {
            var pending = new PendingRequest { Cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token) };
            _pending[idKey] = pending;
            try
            {
                if (CurrentSessionId == null)
                {
                    UpstreamResult handshake = await EnsureSessionAsync(null, pending.Cts.Token).ConfigureAwait(false);
                    if (!handshake.IsOk)
                    {
                        if (method == "tools/list" && TryServeCachedToolsList(idRaw))
                        {
                            return;
                        }
                        WriteError(idRaw, -32000, "Unity Editor is unreachable: " + Describe(handshake));
                        return;
                    }
                }

                string cachedTools = method == "tools/list" ? _cache.LoadToolsList() : null;
                int window = cachedTools != null ? Math.Min(_options.RetrySeconds, CacheProbeSeconds) : _options.RetrySeconds;
                UpstreamResult result = await SendToUpstreamAsync(json, true, window, pending.Cts.Token).ConfigureAwait(false);
                if (result.Outcome == UpstreamOutcome.SessionInvalid)
                {
                    UpstreamResult handshake = await EnsureSessionAsync(result.UsedSessionId, pending.Cts.Token).ConfigureAwait(false);
                    if (handshake.IsOk)
                    {
                        result = await SendToUpstreamAsync(json, true, window, pending.Cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        if (method == "tools/list" && TryServeCachedToolsList(idRaw))
                        {
                            return;
                        }
                        WriteError(idRaw, -32000, "Unity Editor session was lost and could not be re-established: " + Describe(handshake));
                        return;
                    }
                }
                if (result.Outcome == UpstreamOutcome.Response)
                {
                    if (!string.IsNullOrEmpty(result.Body))
                    {
                        string compact = Compact(result.Body);
                        WriteLine(compact);
                        if (method == "tools/list")
                        {
                            CacheToolsList(compact);
                        }
                    }
                    return;
                }
                if (result.Outcome == UpstreamOutcome.Empty || result.Outcome == UpstreamOutcome.Cancelled)
                {
                    return;
                }
                if (result.Outcome == UpstreamOutcome.Unavailable)
                {
                    if (method == "tools/list" && TryServeCachedToolsList(idRaw))
                    {
                        return;
                    }
                    WriteError(idRaw, -32000, "Unity Editor is unreachable: " + Describe(result));
                    return;
                }
                if (result.Outcome == UpstreamOutcome.Failed)
                {
                    string passthrough = TryPassThroughError(result.Body, idRaw);
                    if (passthrough != null)
                    {
                        WriteLine(passthrough);
                    }
                    else
                    {
                        WriteError(idRaw, -32000, Describe(result));
                    }
                    return;
                }
                WriteError(idRaw, -32000, Describe(result));
            }
            catch (OperationCanceledException)
            {
                // Cancelled by the client or by shutdown; MCP clients ignore late responses for cancelled requests.
            }
            finally
            {
                PendingRequest ignored;
                _pending.TryRemove(idKey, out ignored);
                pending.Cts.Dispose();
            }
        }

        private async Task HandleOpaqueAsync(string json)
        {
            try
            {
                if (CurrentSessionId == null)
                {
                    UpstreamResult handshake = await EnsureSessionAsync(null, _shutdown.Token).ConfigureAwait(false);
                    if (!handshake.IsOk)
                    {
                        return;
                    }
                }
                UpstreamResult result = await SendToUpstreamAsync(json, true, _options.RetrySeconds, _shutdown.Token).ConfigureAwait(false);
                if (result.Outcome == UpstreamOutcome.SessionInvalid)
                {
                    UpstreamResult handshake = await EnsureSessionAsync(result.UsedSessionId, _shutdown.Token).ConfigureAwait(false);
                    if (!handshake.IsOk)
                    {
                        return;
                    }
                    result = await SendToUpstreamAsync(json, true, _options.RetrySeconds, _shutdown.Token).ConfigureAwait(false);
                }
                if (result.Outcome == UpstreamOutcome.Response && !string.IsNullOrEmpty(result.Body))
                {
                    WriteLine(Compact(result.Body));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task HandleNotificationAsync(string json, string method)
        {
            if (string.IsNullOrEmpty(method))
            {
                return;
            }
            if (CurrentSessionId == null)
            {
                // e.g. notifications/initialized after initialize was answered from cache: no upstream session yet.
                return;
            }
            try
            {
                UpstreamResult result = await SendToUpstreamAsync(json, true, _options.RetrySeconds, _shutdown.Token).ConfigureAwait(false);
                if (result.Outcome != UpstreamOutcome.Response && result.Outcome != UpstreamOutcome.Empty && result.Outcome != UpstreamOutcome.Cancelled)
                {
                    Log("Notification " + method + " was not delivered: " + Describe(result));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task HandleCancelledAsync(string paramsRaw)
        {
            if (string.IsNullOrEmpty(paramsRaw))
            {
                return;
            }
            string requestIdKey = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(paramsRaw))
                {
                    JsonElement requestId;
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("requestId", out requestId)
                        && requestId.ValueKind != JsonValueKind.Null)
                    {
                        requestIdKey = requestId.GetRawText();
                    }
                }
            }
            catch
            {
            }
            if (!string.IsNullOrEmpty(requestIdKey))
            {
                PendingRequest pending;
                if (_pending.TryRemove(requestIdKey, out pending))
                {
                    try
                    {
                        pending.Cts.Cancel();
                    }
                    catch
                    {
                    }
                }
            }
            if (CurrentSessionId == null)
            {
                return;
            }
            try
            {
                string forward = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":" + paramsRaw + "}";
                await SendToUpstreamAsync(forward, true, 0, _shutdown.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        private async Task<UpstreamResult> EnsureSessionAsync(string staleSessionId, CancellationToken cancellationToken)
        {
            await _handshakeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string current = CurrentSessionId;
                if (staleSessionId == null)
                {
                    if (current != null)
                    {
                        return new UpstreamResult { Outcome = UpstreamOutcome.Response, SessionId = current };
                    }
                }
                else if (current != null && current != staleSessionId)
                {
                    // Another request already re-established the session.
                    return new UpstreamResult { Outcome = UpstreamOutcome.Response, SessionId = current };
                }

                string initParams;
                lock (_sessionSync)
                {
                    initParams = _initParamsJson;
                }
                if (string.IsNullOrEmpty(initParams))
                {
                    return UpstreamResult.Failure("no initialize parameters are available for re-handshake");
                }
                string requestId = "unity-mcp-relay-init-" + Interlocked.Increment(ref _handshakeCounter).ToString(CultureInfo.InvariantCulture);
                string body = "{\"jsonrpc\":\"2.0\",\"id\":\"" + requestId + "\",\"method\":\"initialize\",\"params\":" + initParams + "}";
                UpstreamResult result = await SendToUpstreamAsync(body, false, _options.RetrySeconds, cancellationToken).ConfigureAwait(false);
                if (!result.IsOk)
                {
                    return UpstreamResult.Failure(Describe(result));
                }
                SetSession(result.SessionId, result.ProtocolVersion);
                const string initialized = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";
                await SendToUpstreamAsync(initialized, true, 0, cancellationToken).ConfigureAwait(false);
                return new UpstreamResult { Outcome = UpstreamOutcome.Response, SessionId = result.SessionId };
            }
            finally
            {
                _handshakeGate.Release();
            }
        }

        private void SetSession(string sessionId, string protocolVersion)
        {
            bool changed;
            lock (_sessionSync)
            {
                if (!string.IsNullOrEmpty(protocolVersion))
                {
                    _protocolVersion = protocolVersion;
                }
                changed = !string.Equals(_sessionId, sessionId, StringComparison.Ordinal);
                _sessionId = sessionId;
                if (changed)
                {
                    _sessionGeneration++;
                }
            }
            if (changed)
            {
                EnsureNotificationLoop();
            }
        }

        private async Task<UpstreamResult> SendToUpstreamAsync(string body, bool includeSession, int retrySeconds, CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, retrySeconds));
            int attempt = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string url = _resolver.Resolve();
                string session = includeSession ? CurrentSessionId : null;
                using (HttpRequestMessage request = BuildRequest(HttpMethod.Post, url, body, session, false))
                {
                    try
                    {
                        using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                            if (status == 503)
                            {
                                if (DateTime.UtcNow >= deadline)
                                {
                                    return new UpstreamResult { Outcome = UpstreamOutcome.Unavailable, Status = status, Body = responseBody, UsedSessionId = session, Detail = "HTTP 503 (Editor busy or compiling)" };
                                }
                                int delayMs = RetryAfterDelayMs(response, attempt);
                                if (!await DelayWithinDeadlineAsync(delayMs, deadline, cancellationToken).ConfigureAwait(false))
                                {
                                    return new UpstreamResult { Outcome = UpstreamOutcome.Unavailable, Status = status, Body = responseBody, UsedSessionId = session, Detail = "HTTP 503 (Editor busy or compiling)" };
                                }
                                attempt++;
                                continue;
                            }
                            if (status == 404 && includeSession)
                            {
                                return new UpstreamResult { Outcome = UpstreamOutcome.SessionInvalid, Status = status, Body = responseBody, UsedSessionId = session };
                            }
                            if (status == 200 || status == 202)
                            {
                                return new UpstreamResult
                                {
                                    Outcome = status == 202 ? UpstreamOutcome.Empty : UpstreamOutcome.Response,
                                    Status = status,
                                    Body = responseBody,
                                    SessionId = GetHeader(response, "Mcp-Session-Id"),
                                    ProtocolVersion = ExtractProtocolVersion(responseBody),
                                    UsedSessionId = session
                                };
                            }
                            return new UpstreamResult { Outcome = UpstreamOutcome.Failed, Status = status, Body = responseBody, UsedSessionId = session };
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return new UpstreamResult { Outcome = UpstreamOutcome.Cancelled, UsedSessionId = session };
                    }
                    catch (OperationCanceledException)
                    {
                        // Connect timeout from the handler: the request never reached the Editor.
                        if (DateTime.UtcNow >= deadline || !await DelayWithinDeadlineAsync(BackoffMs(attempt), deadline, cancellationToken).ConfigureAwait(false))
                        {
                            return new UpstreamResult { Outcome = UpstreamOutcome.Unavailable, UsedSessionId = session, Detail = "connection timed out" };
                        }
                        attempt++;
                        continue;
                    }
                    catch (HttpRequestException ex) when (IsRetryableConnectError(ex))
                    {
                        if (DateTime.UtcNow >= deadline || !await DelayWithinDeadlineAsync(BackoffMs(attempt), deadline, cancellationToken).ConfigureAwait(false))
                        {
                            return new UpstreamResult { Outcome = UpstreamOutcome.Unavailable, UsedSessionId = session, Detail = ex.Message };
                        }
                        attempt++;
                        continue;
                    }
                    catch (HttpRequestException ex)
                    {
                        // The request may already have reached the Editor; do not replay it.
                        return new UpstreamResult { Outcome = UpstreamOutcome.ConnectionLost, UsedSessionId = session, Detail = ex.Message };
                    }
                    catch (IOException ex)
                    {
                        return new UpstreamResult { Outcome = UpstreamOutcome.ConnectionLost, UsedSessionId = session, Detail = ex.Message };
                    }
                }
            }
        }

        private HttpRequestMessage BuildRequest(HttpMethod method, string url, string body, string sessionId, bool sse)
        {
            var request = new HttpRequestMessage(method, url);
            if (body != null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }
            request.Headers.TryAddWithoutValidation("Accept", sse ? "text/event-stream" : "application/json, text/event-stream");
            if (!string.IsNullOrEmpty(_options.Token))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.Token);
            }
            if (!string.IsNullOrEmpty(sessionId))
            {
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
            }
            string protocol = CurrentProtocolVersion;
            if (!string.IsNullOrEmpty(protocol))
            {
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocol);
            }
            return request;
        }

        private static bool IsRetryableConnectError(HttpRequestException exception)
        {
            if (exception.HttpRequestError == HttpRequestError.ConnectionError
                || exception.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                return true;
            }
            SocketException socket = exception.InnerException as SocketException;
            if (socket != null)
            {
                return socket.SocketErrorCode == SocketError.ConnectionRefused
                    || socket.SocketErrorCode == SocketError.HostNotFound
                    || socket.SocketErrorCode == SocketError.NetworkUnreachable
                    || socket.SocketErrorCode == SocketError.TimedOut;
            }
            return false;
        }

        private static int BackoffMs(int attempt)
        {
            int shift = Math.Min(attempt, 4);
            return Math.Min(1000, 100 << shift);
        }

        private static int RetryAfterDelayMs(HttpResponseMessage response, int attempt)
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue)
                {
                    return (int)Math.Max(100, Math.Min(5000, retryAfter.Delta.Value.TotalMilliseconds));
                }
                if (retryAfter.Date.HasValue)
                {
                    double ms = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
                    return (int)Math.Max(100, Math.Min(5000, ms));
                }
            }
            return BackoffMs(attempt);
        }

        private static async Task<bool> DelayWithinDeadlineAsync(int delayMs, DateTime deadline, CancellationToken cancellationToken)
        {
            DateTime now = DateTime.UtcNow;
            if (now >= deadline)
            {
                return false;
            }
            double remainingMs = (deadline - now).TotalMilliseconds;
            int wait = (int)Math.Max(1, Math.Min(delayMs, remainingMs));
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            return DateTime.UtcNow <= deadline;
        }

        private static string GetHeader(HttpResponseMessage response, string name)
        {
            IEnumerable<string> values;
            if (response.Headers.TryGetValues(name, out values))
            {
                foreach (string value in values)
                {
                    return value;
                }
            }
            return null;
        }

        private void EnsureNotificationLoop()
        {
            lock (_sessionSync)
            {
                if (_notificationLoopStarted)
                {
                    return;
                }
                _notificationLoopStarted = true;
            }
            _notificationTask = Task.Run(NotificationLoopAsync);
        }

        private async Task NotificationLoopAsync()
        {
            int failures = 0;
            while (!_shutdown.IsCancellationRequested)
            {
                long generation;
                string session;
                lock (_sessionSync)
                {
                    generation = _sessionGeneration;
                    session = _sessionId;
                }
                if (string.IsNullOrEmpty(session))
                {
                    await DelaySafeAsync(200).ConfigureAwait(false);
                    continue;
                }
                try
                {
                    string url = _resolver.Resolve();
                    using (HttpRequestMessage request = BuildRequest(HttpMethod.Get, url, null, session, true))
                    using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _shutdown.Token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode == 200)
                        {
                            failures = 0;
                            await ReadSseAsync(response, _shutdown.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            try
                            {
                                await response.Content.ReadAsStringAsync(_shutdown.Token).ConfigureAwait(false);
                            }
                            catch
                            {
                            }
                            failures++;
                        }
                    }
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    failures++;
                    Log("Notification stream error: " + ex.Message);
                }
                long currentGeneration;
                lock (_sessionSync)
                {
                    currentGeneration = _sessionGeneration;
                }
                if (currentGeneration != generation)
                {
                    continue;
                }
                await DelaySafeAsync(Math.Min(5000, 250 * (1 << Math.Min(failures, 4)))).ConfigureAwait(false);
            }
        }

        private async Task ReadSseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            {
                string eventName = null;
                var data = new StringBuilder();
                while (true)
                {
                    string line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line == null)
                    {
                        break;
                    }
                    if (line.Length == 0)
                    {
                        DispatchSseEvent(eventName, data);
                        eventName = null;
                        data.Length = 0;
                        continue;
                    }
                    if (line[0] == ':')
                    {
                        continue;
                    }
                    if (line.StartsWith("event:", StringComparison.Ordinal))
                    {
                        eventName = line.Substring(6).Trim();
                    }
                    else if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        string chunk = line.Substring(5);
                        if (chunk.StartsWith(" ", StringComparison.Ordinal))
                        {
                            chunk = chunk.Substring(1);
                        }
                        if (data.Length > 0)
                        {
                            data.Append('\n');
                        }
                        data.Append(chunk);
                    }
                }
                DispatchSseEvent(eventName, data);
            }
        }

        private void DispatchSseEvent(string eventName, StringBuilder data)
        {
            if (data.Length == 0)
            {
                return;
            }
            if (!string.IsNullOrEmpty(eventName) && eventName != "message")
            {
                return;
            }
            string payload = data.ToString().Trim();
            if (payload.Length == 0)
            {
                return;
            }
            string compact = Compact(payload);
            if (compact.Length > 0)
            {
                WriteLine(compact);
            }
        }

        private async Task DelaySafeAsync(int milliseconds)
        {
            try
            {
                await Task.Delay(milliseconds, _shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void WriteLine(string line)
        {
            if (!string.IsNullOrEmpty(line))
            {
                _output.WriteLine(line);
            }
        }

        private void WriteRawJson(string json)
        {
            _output.WriteLine(json);
        }

        private void WriteError(string idRaw, int code, string message)
        {
            string id = string.IsNullOrEmpty(idRaw) ? "null" : idRaw;
            _output.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":" + code.ToString(CultureInfo.InvariantCulture) + ",\"message\":" + Quote(message) + "}}");
        }

        private static string Quote(string text)
        {
            return "\"" + JsonEncodedText.Encode(text ?? string.Empty).Value + "\"";
        }

        private static string Compact(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return string.Empty;
            }
            string trimmed = json.Trim();
            if (trimmed.IndexOf('\n') < 0 && trimmed.IndexOf('\r') < 0)
            {
                return trimmed;
            }
            try
            {
                JsonNode node = JsonNode.Parse(trimmed);
                return node == null ? trimmed : node.ToJsonString();
            }
            catch
            {
                return trimmed.Replace("\r", string.Empty).Replace("\n", string.Empty);
            }
        }

        private static string ExtractProtocolVersion(string body)
        {
            if (string.IsNullOrEmpty(body))
            {
                return null;
            }
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    JsonElement result;
                    JsonElement version;
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("result", out result)
                        && result.ValueKind == JsonValueKind.Object
                        && result.TryGetProperty("protocolVersion", out version)
                        && version.ValueKind == JsonValueKind.String)
                    {
                        return version.GetString();
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string TryPassThroughError(string body, string idRaw)
        {
            if (string.IsNullOrEmpty(body))
            {
                return null;
            }
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    JsonElement root = document.RootElement;
                    JsonElement error;
                    if (root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("error", out error)
                        && error.ValueKind == JsonValueKind.Object)
                    {
                        return "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"error\":" + error.GetRawText() + "}";
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private void CacheInitialize(string responseJson)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(responseJson))
                {
                    JsonElement result;
                    if (document.RootElement.TryGetProperty("result", out result) && result.ValueKind == JsonValueKind.Object)
                    {
                        _cache.SaveInitialize(result.GetRawText());
                    }
                }
            }
            catch
            {
            }
        }

        private void CacheToolsList(string responseJson)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(responseJson))
                {
                    JsonElement result;
                    if (document.RootElement.TryGetProperty("result", out result) && result.ValueKind == JsonValueKind.Object)
                    {
                        _cache.SaveToolsList(result.GetRawText());
                    }
                }
            }
            catch
            {
            }
        }

        private bool TryServeCachedToolsList(string idRaw)
        {
            string cached = _cache.LoadToolsList();
            if (cached == null)
            {
                return false;
            }
            Log("Unity Editor is unreachable; answering tools/list from cache");
            WriteRawJson("{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":" + cached + "}");
            return true;
        }

        private static string Describe(UpstreamResult result)
        {
            if (result == null)
            {
                return "unknown error";
            }
            if (!string.IsNullOrEmpty(result.Detail))
            {
                return result.Detail;
            }
            if (result.Status != 0)
            {
                string snippet = result.Body ?? string.Empty;
                snippet = snippet.Replace("\r", " ").Replace("\n", " ").Trim();
                if (snippet.Length > 200)
                {
                    snippet = snippet.Substring(0, 200);
                }
                return "HTTP " + result.Status.ToString(CultureInfo.InvariantCulture) + (snippet.Length > 0 ? ": " + snippet : string.Empty);
            }
            return result.Outcome.ToString();
        }

        private void Log(string message)
        {
            try
            {
                _log("[unity-mcp-relay] " + message);
            }
            catch
            {
            }
        }

        public async Task ShutdownAsync()
        {
            if (Interlocked.Exchange(ref _shutdownDone, 1) != 0)
            {
                return;
            }
            try
            {
                _shutdown.Cancel();
            }
            catch
            {
            }
            foreach (KeyValuePair<string, PendingRequest> pair in _pending)
            {
                try
                {
                    pair.Value.Cts.Cancel();
                }
                catch
                {
                }
            }
            string session = CurrentSessionId;
            if (!string.IsNullOrEmpty(session))
            {
                try
                {
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
                    using (HttpRequestMessage request = BuildRequest(HttpMethod.Delete, _resolver.Resolve(), null, session, false))
                    using (await _http.SendAsync(request, timeout.Token).ConfigureAwait(false))
                    {
                    }
                }
                catch
                {
                }
            }
            Task notification = _notificationTask;
            if (notification != null)
            {
                await Task.WhenAny(notification, Task.Delay(300)).ConfigureAwait(false);
            }
            Task[] tasks = new Task[_tasks.Count];
            _tasks.Values.CopyTo(tasks, 0);
            if (tasks.Length > 0)
            {
                await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(1000)).ConfigureAwait(false);
            }
            _http.Dispose();
        }

        public void Dispose()
        {
            try
            {
                ShutdownAsync().GetAwaiter().GetResult();
            }
            catch
            {
            }
            _shutdown.Dispose();
            _handshakeGate.Dispose();
        }
    }
}
