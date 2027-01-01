using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor.Tests
{
    internal static class TestHost
    {
        public const string TempFolder = "Assets/UnityMcpTestTemp";
        public const string HiddenFolder = "Assets/UnityMcpTest~";

        public static McpServerHost Host
        {
            get { return McpServerHost.EnsureInitialized(); }
        }

        public static JObject Invoke(string tool, JObject args = null, string sessionId = null, string protocolVersion = null)
        {
            McpServerHost host = Host;
            var context = new McpToolContext
            {
                Host = host,
                SessionId = sessionId,
                ProtocolVersion = protocolVersion ?? McpProtocol.LatestVersion,
                RequestId = "test"
            };
            return host.Invoker.Invoke(tool, args ?? new JObject(), context);
        }

        public static bool IsOk(JObject envelope)
        {
            return envelope != null && envelope["success"] != null && envelope["success"].Value<bool>();
        }

        public static string Code(JObject envelope)
        {
            return envelope != null && envelope["code"] != null ? envelope["code"].Value<string>() : null;
        }

        public static JObject Data(JObject envelope)
        {
            return envelope != null ? envelope["data"] as JObject : null;
        }

        public static void PumpUntil(Func<bool> condition, int timeoutMs = 15000, string description = "condition")
        {
            var sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException("Timed out waiting for " + description);
                }
                MainThreadDispatcher.Pump();
                Thread.Sleep(3);
            }
        }

        public static T WaitWithPump<T>(Task<T> task, int timeoutMs = 20000)
        {
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException("Timed out waiting for background task");
                }
                MainThreadDispatcher.Pump();
                Thread.Sleep(3);
            }
            return task.GetAwaiter().GetResult();
        }

        public static void WaitWithPump(Task task, int timeoutMs = 20000)
        {
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException("Timed out waiting for background task");
                }
                MainThreadDispatcher.Pump();
                Thread.Sleep(3);
            }
            task.GetAwaiter().GetResult();
        }

        public static string ProjectRoot
        {
            get { return Path.GetFullPath(Path.Combine(Application.dataPath, "..")); }
        }

        public static string FullPath(string assetPath)
        {
            return Path.Combine(ProjectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }

        public static void ResetTempFolders()
        {
            try
            {
                if (AssetDatabase.IsValidFolder(TempFolder))
                {
                    AssetDatabase.DeleteAsset(TempFolder);
                }
            }
            catch
            {
            }
            try
            {
                string tempFull = FullPath(TempFolder);
                if (Directory.Exists(tempFull))
                {
                    Directory.Delete(tempFull, true);
                }
                if (File.Exists(tempFull + ".meta"))
                {
                    File.Delete(tempFull + ".meta");
                }
            }
            catch
            {
            }
            try
            {
                string hiddenFull = FullPath(HiddenFolder);
                if (Directory.Exists(hiddenFull))
                {
                    Directory.Delete(hiddenFull, true);
                }
                if (File.Exists(hiddenFull + ".meta"))
                {
                    File.Delete(hiddenFull + ".meta");
                }
            }
            catch
            {
            }
            try
            {
                Directory.CreateDirectory(FullPath(TempFolder));
            }
            catch
            {
            }
            try
            {
                AssetDatabase.Refresh();
            }
            catch
            {
            }
        }

        public static void DestroySceneObjects(params string[] names)
        {
            foreach (string name in names)
            {
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; i < all.Length; i++)
                {
                    GameObject go = all[i];
                    if (go != null && go.name == name && go.scene.IsValid())
                    {
                        UnityEngine.Object.DestroyImmediate(go);
                    }
                }
            }
        }
    }

    internal sealed class HttpTestResult
    {
        public int Status;
        public string Reason;
        public string Body;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Header(string name)
        {
            string value;
            return Headers.TryGetValue(name, out value) ? value : null;
        }

        public JObject Json()
        {
            return JObject.Parse(Body);
        }
    }

    internal static class TestHttp
    {
        public static HttpTestResult SendRaw(int port, string rawRequest)
        {
            byte[] requestBytes = Encoding.UTF8.GetBytes(rawRequest);
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 10000;
                using (NetworkStream stream = client.GetStream())
                {
                    stream.Write(requestBytes, 0, requestBytes.Length);
                    stream.Flush();
                    try
                    {
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                    catch
                    {
                    }
                    return ReadResponse(stream);
                }
            }
        }

        public static HttpTestResult Send(int port, string method, string pathAndQuery, string token = null, string body = null,
            string contentType = "application/json", Dictionary<string, string> extraHeaders = null, bool close = true)
        {
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(pathAndQuery).Append(" HTTP/1.1\r\n");
            bool hasHost = false;
            if (extraHeaders != null && extraHeaders.ContainsKey("Host"))
            {
                hasHost = true;
            }
            if (!hasHost)
            {
                sb.Append("Host: 127.0.0.1:").Append(port).Append("\r\n");
            }
            if (!string.IsNullOrEmpty(token))
            {
                sb.Append("Authorization: Bearer ").Append(token).Append("\r\n");
            }
            byte[] bodyBytes = body != null ? Encoding.UTF8.GetBytes(body) : new byte[0];
            if (body != null)
            {
                if (!string.IsNullOrEmpty(contentType))
                {
                    sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
                }
                sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            }
            if (close)
            {
                sb.Append("Connection: close\r\n");
            }
            if (extraHeaders != null)
            {
                foreach (KeyValuePair<string, string> pair in extraHeaders)
                {
                    if (string.Equals(pair.Key, "Host", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append("Host: ").Append(pair.Value).Append("\r\n");
                    }
                    else if (!string.Equals(pair.Key, "Connection", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(pair.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(pair.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
                    }
                }
            }
            sb.Append("\r\n");
            byte[] head = Encoding.UTF8.GetBytes(sb.ToString());
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 20000;
                client.SendTimeout = 10000;
                using (NetworkStream stream = client.GetStream())
                {
                    stream.Write(head, 0, head.Length);
                    if (bodyBytes.Length > 0)
                    {
                        stream.Write(bodyBytes, 0, bodyBytes.Length);
                    }
                    stream.Flush();
                    try
                    {
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                    catch
                    {
                    }
                    return ReadResponse(stream);
                }
            }
        }

        public static HttpTestResult SendWithPump(int port, string method, string pathAndQuery, string token = null, string body = null,
            string contentType = "application/json", Dictionary<string, string> extraHeaders = null)
        {
            Task<HttpTestResult> task = Task.Run(delegate
            {
                return Send(port, method, pathAndQuery, token, body, contentType, extraHeaders, true);
            });
            return TestHost.WaitWithPump(task, 30000);
        }

        private static HttpTestResult ReadResponse(NetworkStream stream)
        {
            var result = new HttpTestResult();
            var headerBuffer = new MemoryStream();
            var buffer = new byte[4096];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }
                headerBuffer.Write(buffer, 0, read);
                byte[] data = headerBuffer.ToArray();
                headerEnd = FindHeaderEnd(data);
                if (data.Length > 256 * 1024)
                {
                    break;
                }
            }
            byte[] all = headerBuffer.ToArray();
            if (headerEnd < 0)
            {
                result.Status = 0;
                result.Body = "";
                return result;
            }
            string headerText = Encoding.ASCII.GetString(all, 0, headerEnd - 4);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length > 0)
            {
                string[] statusParts = lines[0].Split(new[] { ' ' }, 3);
                if (statusParts.Length >= 2)
                {
                    int.TryParse(statusParts[1], out result.Status);
                }
                if (statusParts.Length >= 3)
                {
                    result.Reason = statusParts[2];
                }
            }
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string key = lines[i].Substring(0, colon).Trim();
                    string value = lines[i].Substring(colon + 1).Trim();
                    result.Headers[key] = value;
                }
            }
            var bodyMs = new MemoryStream();
            int initialBodyStart = headerEnd;
            if (all.Length > initialBodyStart)
            {
                bodyMs.Write(all, initialBodyStart, all.Length - initialBodyStart);
            }
            int contentLength = -1;
            string cl = result.Header("Content-Length");
            if (!string.IsNullOrEmpty(cl))
            {
                int.TryParse(cl, out contentLength);
            }
            if (contentLength >= 0)
            {
                while (bodyMs.Length < contentLength)
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }
                    bodyMs.Write(buffer, 0, read);
                }
                byte[] bodyData = bodyMs.ToArray();
                int len = Math.Min(bodyData.Length, contentLength);
                result.Body = Encoding.UTF8.GetString(bodyData, 0, len);
            }
            else
            {
                while (true)
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }
                    bodyMs.Write(buffer, 0, read);
                }
                result.Body = Encoding.UTF8.GetString(bodyMs.ToArray());
            }
            return result;
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 3; i < data.Length; i++)
            {
                if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n')
                {
                    return i + 1;
                }
            }
            return -1;
        }
    }

    internal sealed class SseTestEvent
    {
        public string EventName;
        public string Data;
        public bool IsComment;
    }

    internal sealed class SseTestStream : IDisposable
    {
        private readonly TcpClient _client;
        private readonly ConcurrentQueue<SseTestEvent> _events = new ConcurrentQueue<SseTestEvent>();
        private volatile bool _headersReady;
        private volatile bool _ended;
        private volatile string _failure;
        public int Status;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool HeadersReady
        {
            get { return _headersReady; }
        }

        public bool Ended
        {
            get { return _ended; }
        }

        public string Failure
        {
            get { return _failure; }
        }

        public SseTestStream(int port, string pathAndQuery, string token = null, string accept = "text/event-stream", Dictionary<string, string> extraHeaders = null)
        {
            _client = new TcpClient();
            _client.Connect(IPAddress.Loopback, port);
            var sb = new StringBuilder();
            sb.Append("GET ").Append(pathAndQuery).Append(" HTTP/1.1\r\n");
            sb.Append("Host: 127.0.0.1:").Append(port).Append("\r\n");
            if (!string.IsNullOrEmpty(token))
            {
                sb.Append("Authorization: Bearer ").Append(token).Append("\r\n");
            }
            if (!string.IsNullOrEmpty(accept))
            {
                sb.Append("Accept: ").Append(accept).Append("\r\n");
            }
            if (extraHeaders != null)
            {
                foreach (KeyValuePair<string, string> pair in extraHeaders)
                {
                    sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
                }
            }
            sb.Append("Connection: close\r\n\r\n");
            byte[] request = Encoding.UTF8.GetBytes(sb.ToString());
            NetworkStream stream = _client.GetStream();
            stream.Write(request, 0, request.Length);
            stream.Flush();
            Task.Run(delegate { ReadLoop(stream); });
        }

        private void ReadLoop(NetworkStream stream)
        {
            try
            {
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, true))
                {
                    string statusLine = reader.ReadLine();
                    if (statusLine == null)
                    {
                        _failure = "No response";
                        _headersReady = true;
                        _ended = true;
                        return;
                    }
                    string[] parts = statusLine.Split(new[] { ' ' }, 3);
                    if (parts.Length >= 2)
                    {
                        int.TryParse(parts[1], out Status);
                    }
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0)
                        {
                            break;
                        }
                        int colon = line.IndexOf(':');
                        if (colon > 0)
                        {
                            lock (Headers)
                            {
                                Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                            }
                        }
                    }
                    _headersReady = true;
                    if (Status != 200)
                    {
                        while ((line = reader.ReadLine()) != null)
                        {
                        }
                        _ended = true;
                        return;
                    }
                    string eventName = null;
                    StringBuilder data = null;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0)
                        {
                            if (eventName != null || data != null)
                            {
                                _events.Enqueue(new SseTestEvent
                                {
                                    EventName = eventName,
                                    Data = data != null ? data.ToString() : string.Empty,
                                    IsComment = false
                                });
                            }
                            eventName = null;
                            data = null;
                            continue;
                        }
                        if (line[0] == ':')
                        {
                            _events.Enqueue(new SseTestEvent { IsComment = true, Data = line });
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
                            if (data == null)
                            {
                                data = new StringBuilder();
                            }
                            else
                            {
                                data.Append('\n');
                            }
                            data.Append(chunk);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _failure = ex.Message;
            }
            finally
            {
                _headersReady = true;
                _ended = true;
            }
        }

        public string Header(string name)
        {
            lock (Headers)
            {
                string value;
                return Headers.TryGetValue(name, out value) ? value : string.Empty;
            }
        }

        public void WaitHeaders(int timeoutMs = 10000)
        {
            TestHost.PumpUntil(delegate { return _headersReady; }, timeoutMs, "SSE response headers");
        }

        public SseTestEvent WaitEvent(int timeoutMs = 15000, Func<SseTestEvent, bool> predicate = null)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                MainThreadDispatcher.Pump();
                SseTestEvent ev;
                while (_events.TryDequeue(out ev))
                {
                    if (predicate == null || predicate(ev))
                    {
                        return ev;
                    }
                }
                if (_ended)
                {
                    while (_events.TryDequeue(out ev))
                    {
                        if (predicate == null || predicate(ev))
                        {
                            return ev;
                        }
                    }
                    throw new InvalidOperationException("SSE stream ended before expected event. Failure=" + (_failure ?? "") + " Status=" + Status);
                }
                Thread.Sleep(5);
            }
            throw new TimeoutException("Timed out waiting for SSE event. Status=" + Status);
        }

        public void Dispose()
        {
            try
            {
                _client.Close();
            }
            catch
            {
            }
        }
    }
}
