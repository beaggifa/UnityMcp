using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class HttpParseException : Exception
    {
        public readonly int StatusCode;

        public HttpParseException(int statusCode, string message) : base(message)
        {
            StatusCode = statusCode;
        }
    }

    /// <summary>Minimal HTTP/1.1 server over TcpListener on 127.0.0.1, designed for Mono and CoreCLR alike.</summary>
    public sealed class HttpServer
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 1024 * 1024;
        private const int WriteTimeoutMs = 15000;

        private readonly Router _router;
        private readonly object _lifecycleSync = new object();
        private TcpListener _listener;
        private Thread _acceptThread;
        private CancellationTokenSource _cts;
        private volatile bool _stopping;
        private volatile bool _running;
        private int _port;
        private int _clientSequence;
        private int _activeHandlers;
        private readonly ConcurrentDictionary<int, TcpClient> _clients = new ConcurrentDictionary<int, TcpClient>();

        public int Port
        {
            get { return Volatile.Read(ref _port); }
        }

        public bool IsRunning
        {
            get { return _running; }
        }

        public HttpServer(Router router)
        {
            _router = router;
        }

        private static TcpListener CreateListener(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                // Allows rebinding right after a restart even if previous sockets are in TIME_WAIT.
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            }
            catch
            {
            }
            return listener;
        }

        public int Start(int preferredPort)
        {
            lock (_lifecycleSync)
            {
                if (_running)
                {
                    return Port;
                }
                TcpListener bound;
                if (preferredPort == 0)
                {
                    bound = CreateListener(0);
                    bound.Start();
                }
                else
                {
                    int start = preferredPort;
                    int end = Math.Max(start, McpServerSettings.MaxPort);
                    bound = null;
                    SocketException lastError = null;
                    for (int candidate = start; candidate <= end; candidate++)
                    {
                        TcpListener listener = CreateListener(candidate);
                        try
                        {
                            listener.Start();
                            bound = listener;
                            break;
                        }
                        catch (SocketException ex)
                        {
                            lastError = ex;
                        }
                        catch
                        {
                            try
                            {
                                listener.Stop();
                            }
                            catch
                            {
                            }
                            throw;
                        }
                    }
                    if (bound == null)
                    {
                        throw new InvalidOperationException("No free port between " + start + " and " + end + ": " + (lastError != null ? lastError.Message : "bind failed"));
                    }
                }
                _listener = bound;
                Volatile.Write(ref _port, ((IPEndPoint)bound.LocalEndpoint).Port);
                _stopping = false;
                var cts = new CancellationTokenSource();
                _cts = cts;
                _running = true;
                CancellationToken token = cts.Token;
                _acceptThread = new Thread(() => AcceptLoop(bound, token))
                {
                    IsBackground = true,
                    Name = "UnityMcp.Accept"
                };
                _acceptThread.Start();
                return Port;
            }
        }

        public void Stop()
        {
            Stop(0);
        }

        /// <summary>
        /// Stops listening, cancels in-flight work, waits up to drainMilliseconds for handlers to finish
        /// (so they can return a 503 or a cancelled result), then force-closes remaining sockets.
        /// </summary>
        public void Stop(int drainMilliseconds)
        {
            lock (_lifecycleSync)
            {
                if (!_running && _listener == null && _acceptThread == null)
                {
                    return;
                }
                _stopping = true;
                _running = false;
                TcpListener listener = _listener;
                CancellationTokenSource cts = _cts;
                try
                {
                    if (listener != null)
                    {
                        listener.Stop();
                    }
                }
                catch
                {
                }
                try
                {
                    if (cts != null)
                    {
                        cts.Cancel();
                    }
                }
                catch
                {
                }
                if (drainMilliseconds > 0)
                {
                    var watch = Stopwatch.StartNew();
                    while (Volatile.Read(ref _activeHandlers) > 0 && watch.ElapsedMilliseconds < drainMilliseconds)
                    {
                        Thread.Sleep(5);
                    }
                }
                foreach (var pair in _clients)
                {
                    try
                    {
                        try
                        {
                            // Abortive close avoids leaving server-side sockets in TIME_WAIT on the listen port.
                            pair.Value.Client.LingerState = new LingerOption(true, 0);
                        }
                        catch
                        {
                        }
                        pair.Value.Close();
                    }
                    catch
                    {
                    }
                }
                _clients.Clear();
                Thread acceptThread = _acceptThread;
                if (acceptThread != null && acceptThread.IsAlive && Thread.CurrentThread != acceptThread)
                {
                    try
                    {
                        acceptThread.Join(300);
                    }
                    catch
                    {
                    }
                }
                _acceptThread = null;
                _listener = null;
                _cts = null;
                Volatile.Write(ref _port, 0);
            }
        }

        private void AcceptLoop(TcpListener listener, CancellationToken serverToken)
        {
            while (!_stopping && !serverToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (_stopping)
                    {
                        break;
                    }
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (_stopping)
                    {
                        break;
                    }
                    continue;
                }
                int id = Interlocked.Increment(ref _clientSequence);
                _clients[id] = client;
                Interlocked.Increment(ref _activeHandlers);
                Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(client, serverToken).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        TcpClient removed;
                        _clients.TryRemove(id, out removed);
                        try
                        {
                            client.Close();
                        }
                        catch
                        {
                        }
                        Interlocked.Decrement(ref _activeHandlers);
                    }
                });
            }
            if (!_stopping)
            {
                _running = false;
                McpLog.Error("http", "Listener accept loop stopped unexpectedly; server marked as stopped");
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken serverToken)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 30000;
                NetworkStream stream = client.GetStream();
                int requestCount = 0;
                while (!_stopping && !serverToken.IsCancellationRequested && requestCount < 200)
                {
                    HttpRequest request = ReadRequest(stream);
                    if (request == null)
                    {
                        break;
                    }
                    requestCount++;
                    HttpResponse response;
                    try
                    {
                        response = await _router.RouteAsync(request, serverToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (_stopping || serverToken.IsCancellationRequested)
                        {
                            await TryWriteUnavailableAsync(client, "server_stopping", "Unity MCP server is stopping").ConfigureAwait(false);
                        }
                        break;
                    }
                    catch (Exception ex)
                    {
                        McpLog.Error("http", "Unhandled error routing " + request.Method + " " + request.Path + ": " + ex.Message);
                        response = HttpResponse.Text(500, "Internal Server Error");
                    }
                    if (response == null)
                    {
                        response = HttpResponse.Empty(202);
                    }
                    if (response.IsStreaming)
                    {
                        using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
                        {
                            Task monitor = MonitorDisconnectAsync(stream, linkedCts);
                            try
                            {
                                await WriteStreamingAsync(stream, response, request, linkedCts.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                linkedCts.Cancel();
                                try
                                {
                                    await Task.WhenAny(monitor, Task.Delay(250)).ConfigureAwait(false);
                                }
                                catch
                                {
                                }
                            }
                        }
                        break;
                    }
                    bool keepAlive = request.KeepAlive && response.KeepAlive;
                    using (var writeCts = new CancellationTokenSource(WriteTimeoutMs))
                    {
                        await WriteResponseAsync(stream, response, keepAlive, writeCts.Token).ConfigureAwait(false);
                    }
                    if (!keepAlive)
                    {
                        break;
                    }
                }
            }
            catch (HttpParseException parseError)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    HttpResponse error = HttpResponse.Text(parseError.StatusCode, parseError.Message);
                    error.KeepAlive = false;
                    using (var writeCts = new CancellationTokenSource(5000))
                    {
                        await WriteResponseAsync(stream, error, false, writeCts.Token).ConfigureAwait(false);
                    }
                }
                catch
                {
                }
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                McpLog.Warn("http", "Client connection error: " + ex.Message);
            }
        }

        private static async Task TryWriteUnavailableAsync(TcpClient client, string code, string message)
        {
            try
            {
                var body = new JObject
                {
                    ["error"] = message,
                    ["code"] = code
                };
                HttpResponse response = HttpResponse.Json(503, body);
                response.KeepAlive = false;
                response.Headers["Retry-After"] = "1";
                NetworkStream stream = client.GetStream();
                using (var writeCts = new CancellationTokenSource(2000))
                {
                    await WriteResponseAsync(stream, response, false, writeCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }

        private static HttpRequest ReadRequest(NetworkStream stream)
        {
            var headerBuffer = new MemoryStream();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    if (headerBuffer.Length == 0)
                    {
                        return null;
                    }
                    throw new HttpParseException(400, "Unexpected end of request headers");
                }
                headerBuffer.WriteByte((byte)b);
                if (headerBuffer.Length > MaxHeaderBytes)
                {
                    throw new HttpParseException(431, "Request headers too large");
                }
                if (b == '\n')
                {
                    int length = (int)headerBuffer.Length;
                    byte[] raw = headerBuffer.GetBuffer();
                    if (length >= 4 && raw[length - 4] == '\r' && raw[length - 3] == '\n' && raw[length - 2] == '\r' && raw[length - 1] == '\n')
                    {
                        break;
                    }
                    if (length >= 2 && raw[length - 2] == '\n')
                    {
                        break;
                    }
                }
            }

            string headerText = Encoding.UTF8.GetString(headerBuffer.ToArray());
            string[] lines = headerText.Replace("\r\n", "\n").Split('\n');
            var requestLine = lines[0].Trim();
            if (requestLine.Length == 0)
            {
                throw new HttpParseException(400, "Empty request line");
            }
            string[] parts = requestLine.Split(' ');
            if (parts.Length != 3 || !parts[2].StartsWith("HTTP/", StringComparison.Ordinal))
            {
                throw new HttpParseException(400, "Malformed request line");
            }

            var request = new HttpRequest
            {
                Method = parts[0].ToUpperInvariant(),
                Target = parts[1],
                Version = parts[2]
            };

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length == 0)
                {
                    continue;
                }
                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                string existing;
                if (request.Headers.TryGetValue(name, out existing))
                {
                    request.Headers[name] = existing + ", " + value;
                }
                else
                {
                    request.Headers[name] = value;
                }
            }

            ParseTarget(request);
            string connection = request.GetHeader("Connection");
            request.KeepAlive = request.Version == "HTTP/1.1"
                ? !string.Equals(connection, "close", StringComparison.OrdinalIgnoreCase)
                : string.Equals(connection, "keep-alive", StringComparison.OrdinalIgnoreCase);

            string expect = request.GetHeader("Expect");
            if (!string.IsNullOrEmpty(expect) && expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(cont, 0, cont.Length);
                stream.Flush();
            }

            string transferEncoding = request.GetHeader("Transfer-Encoding");
            if (!string.IsNullOrEmpty(transferEncoding) && transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                request.BodyBytes = ReadChunkedBody(stream);
            }
            else
            {
                string contentLengthHeader = request.GetHeader("Content-Length");
                if (!string.IsNullOrEmpty(contentLengthHeader))
                {
                    long length;
                    if (!long.TryParse(contentLengthHeader, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0)
                    {
                        throw new HttpParseException(400, "Invalid Content-Length");
                    }
                    if (length > MaxBodyBytes)
                    {
                        throw new HttpParseException(413, "Request body too large");
                    }
                    byte[] body = new byte[(int)length];
                    int read = 0;
                    while (read < body.Length)
                    {
                        int n = stream.Read(body, read, body.Length - read);
                        if (n <= 0)
                        {
                            throw new HttpParseException(400, "Unexpected end of request body");
                        }
                        read += n;
                    }
                    request.BodyBytes = body;
                }
            }
            return request;
        }

        private static byte[] ReadChunkedBody(NetworkStream stream)
        {
            var output = new MemoryStream();
            while (true)
            {
                string sizeLine = ReadHeaderLine(stream);
                if (sizeLine == null)
                {
                    throw new HttpParseException(400, "Unexpected end of chunked body");
                }
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0)
                {
                    sizeLine = sizeLine.Substring(0, semi);
                }
                int size;
                if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out size) || size < 0)
                {
                    throw new HttpParseException(400, "Invalid chunk size");
                }
                if (size == 0)
                {
                    while (true)
                    {
                        string trailer = ReadHeaderLine(stream);
                        if (string.IsNullOrEmpty(trailer))
                        {
                            break;
                        }
                    }
                    break;
                }
                if (output.Length + size > MaxBodyBytes)
                {
                    throw new HttpParseException(413, "Request body too large");
                }
                byte[] buffer = new byte[size];
                int read = 0;
                while (read < size)
                {
                    int n = stream.Read(buffer, read, size - read);
                    if (n <= 0)
                    {
                        throw new HttpParseException(400, "Unexpected end of chunk");
                    }
                    read += n;
                }
                output.Write(buffer, 0, size);
                ReadHeaderLine(stream);
            }
            return output.ToArray();
        }

        private static string ReadHeaderLine(NetworkStream stream)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    return sb.Length == 0 ? null : sb.ToString();
                }
                if (b == '\n')
                {
                    return sb.ToString().TrimEnd('\r');
                }
                sb.Append((char)b);
                if (sb.Length > 8192)
                {
                    throw new HttpParseException(400, "Chunk header too long");
                }
            }
        }

        private static void ParseTarget(HttpRequest request)
        {
            string target = request.Target ?? "/";
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(target, UriKind.Absolute, out uri))
                {
                    target = uri.PathAndQuery;
                }
            }
            int q = target.IndexOf('?');
            string path = q >= 0 ? target.Substring(0, q) : target;
            string query = q >= 0 ? target.Substring(q + 1) : string.Empty;
            request.Path = path.Length == 0 ? "/" : path;
            if (query.Length > 0)
            {
                string[] pairs = query.Split('&');
                for (int i = 0; i < pairs.Length; i++)
                {
                    string pair = pairs[i];
                    if (pair.Length == 0)
                    {
                        continue;
                    }
                    int eq = pair.IndexOf('=');
                    string key = eq >= 0 ? pair.Substring(0, eq) : pair;
                    string value = eq >= 0 ? pair.Substring(eq + 1) : string.Empty;
                    request.Query[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
                }
            }
        }

        private static async Task WriteResponseAsync(NetworkStream stream, HttpResponse response, bool keepAlive, CancellationToken token)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(response.StatusCode).Append(' ').Append(response.Reason ?? HttpResponse.ReasonFor(response.StatusCode)).Append("\r\n");
            sb.Append("Date: ").Append(DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
            foreach (var pair in response.Headers)
            {
                if (string.Equals(pair.Key, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(pair.Key, "Connection", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
            sb.Append("Content-Length: ").Append(response.Body != null ? response.Body.Length : 0).Append("\r\n");
            sb.Append("Connection: ").Append(keepAlive ? "keep-alive" : "close").Append("\r\n");
            sb.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, token).ConfigureAwait(false);
            if (response.Body != null && response.Body.Length > 0)
            {
                await stream.WriteAsync(response.Body, 0, response.Body.Length, token).ConfigureAwait(false);
            }
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        private static async Task MonitorDisconnectAsync(NetworkStream stream, CancellationTokenSource cts)
        {
            byte[] buffer = new byte[1];
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    int read = await stream.ReadAsync(buffer, 0, 1, cts.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                }
            }
            catch
            {
            }
            try
            {
                if (!cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static async Task WriteStreamingAsync(NetworkStream stream, HttpResponse response, HttpRequest request, CancellationToken token)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(response.StatusCode).Append(' ').Append(response.Reason ?? "OK").Append("\r\n");
            sb.Append("Date: ").Append(DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
            foreach (var pair in response.Headers)
            {
                if (string.Equals(pair.Key, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(pair.Key, "Connection", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
            sb.Append("Connection: close\r\n");
            sb.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
            await response.StreamingHandler(stream, request, token).ConfigureAwait(false);
        }
    }
}
