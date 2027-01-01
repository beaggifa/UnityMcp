using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UnityMcp.Relay.Tests
{
    public sealed class StubRequest
    {
        public string Method;
        public string Path;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = string.Empty;

        public string Header(string name)
        {
            string value;
            return Headers.TryGetValue(name, out value) ? value : null;
        }

        public JsonElement Json()
        {
            using (JsonDocument document = JsonDocument.Parse(Body))
            {
                return document.RootElement.Clone();
            }
        }
    }

    public sealed class StubResponse
    {
        public int Status = 200;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = string.Empty;
        public Func<NetworkStream, CancellationToken, Task> Sse;
        public bool Drop;

        public static StubResponse Json(int status, string body, params string[] headerPairs)
        {
            var response = new StubResponse { Status = status, Body = body };
            for (int i = 0; i + 1 < headerPairs.Length; i += 2)
            {
                response.Headers[headerPairs[i]] = headerPairs[i + 1];
            }
            return response;
        }

        public static StubResponse SseStream(Func<NetworkStream, CancellationToken, Task> writer)
        {
            return new StubResponse { Status = 200, Sse = writer };
        }

        public static StubResponse DropConnection()
        {
            return new StubResponse { Drop = true };
        }
    }

    /// <summary>Minimal HTTP/1.1 test server built on TcpListener (no HttpListener URL ACL requirements).</summary>
    public sealed class StubMcpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Task _acceptTask;

        public Func<StubRequest, CancellationToken, Task<StubResponse>> Handler;
        public ConcurrentQueue<StubRequest> Requests = new ConcurrentQueue<StubRequest>();

        public StubMcpServer(Func<StubRequest, CancellationToken, Task<StubResponse>> handler, int port = 0)
        {
            Handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _acceptTask = Task.Run(AcceptLoopAsync);
        }

        public int Port
        {
            get { return ((IPEndPoint)_listener.LocalEndpoint).Port; }
        }

        public string Url
        {
            get { return "http://127.0.0.1:" + Port + "/mcp"; }
        }

        public int RequestCount
        {
            get { return Requests.Count; }
        }

        public List<StubRequest> Snapshot()
        {
            return new List<StubRequest>(Requests);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (_cts.IsCancellationRequested)
                    {
                        break;
                    }
                    continue;
                }
                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    StubRequest request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                    if (request == null)
                    {
                        return;
                    }
                    Requests.Enqueue(request);
                    StubResponse response = await Handler(request, _cts.Token).ConfigureAwait(false);
                    if (response == null || response.Drop)
                    {
                        return;
                    }
                    if (response.Sse != null)
                    {
                        await WriteHeadAsync(stream, response.Status, "text/event-stream", null, response.Headers).ConfigureAwait(false);
                        await response.Sse(stream, _cts.Token).ConfigureAwait(false);
                        return;
                    }
                    byte[] body = Encoding.UTF8.GetBytes(response.Body ?? string.Empty);
                    await WriteHeadAsync(stream, response.Status, "application/json", body.Length, response.Headers).ConfigureAwait(false);
                    if (body.Length > 0)
                    {
                        await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                    }
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }

        private static async Task WriteHeadAsync(NetworkStream stream, int status, string contentType, int? contentLength, Dictionary<string, string> headers)
        {
            var builder = new StringBuilder();
            builder.Append("HTTP/1.1 ").Append(status).Append(' ').Append(ReasonPhrase(status)).Append("\r\n");
            builder.Append("Content-Type: ").Append(contentType).Append("\r\n");
            if (contentLength.HasValue)
            {
                builder.Append("Content-Length: ").Append(contentLength.Value).Append("\r\n");
            }
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> pair in headers)
                {
                    builder.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
                }
            }
            builder.Append("Connection: close\r\n\r\n");
            byte[] head = Encoding.ASCII.GetBytes(builder.ToString());
            await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static string ReasonPhrase(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 202: return "Accepted";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        private static async Task<StubRequest> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            var buffer = new List<byte>(1024);
            byte[] single = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(single, 0, 1, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }
                buffer.Add(single[0]);
                int count = buffer.Count;
                if (count >= 4 && buffer[count - 4] == 13 && buffer[count - 3] == 10 && buffer[count - 2] == 13 && buffer[count - 1] == 10)
                {
                    break;
                }
                if (count > 1024 * 1024)
                {
                    return null;
                }
            }
            string headerText = Encoding.ASCII.GetString(buffer.ToArray());
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                return null;
            }
            string[] requestLine = lines[0].Split(' ');
            var request = new StubRequest
            {
                Method = requestLine[0],
                Path = requestLine.Length > 1 ? requestLine[1] : "/"
            };
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                }
            }
            int contentLength;
            if (request.Header("Content-Length") != null && int.TryParse(request.Header("Content-Length"), out contentLength) && contentLength > 0)
            {
                byte[] body = new byte[contentLength];
                int offset = 0;
                while (offset < contentLength)
                {
                    int read = await stream.ReadAsync(body, offset, contentLength - offset, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    offset += read;
                }
                request.Body = Encoding.UTF8.GetString(body, 0, offset);
            }
            return request;
        }

        public void Dispose()
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            try
            {
                _listener.Stop();
            }
            catch
            {
            }
            try
            {
                if (!_acceptTask.Wait(2000))
                {
                }
            }
            catch
            {
            }
            _cts.Dispose();
        }
    }
}
