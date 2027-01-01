using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace UnityMcp.Relay.Tests
{
    /// <summary>Blocking TextReader fed by tests; Complete() simulates stdin EOF.</summary>
    public sealed class LineChannelReader : TextReader
    {
        private readonly Channel<string> _channel = Channel.CreateUnbounded<string>();

        public void Push(string line)
        {
            _channel.Writer.TryWrite(line);
        }

        public void Complete()
        {
            _channel.Writer.TryComplete();
        }

        public override string ReadLine()
        {
            try
            {
                return _channel.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }
    }

    public sealed class CollectingOutput : IRelayOutput
    {
        private readonly object _sync = new object();
        private readonly List<string> _all = new List<string>();
        private readonly Channel<string> _pending = Channel.CreateUnbounded<string>();

        public void WriteLine(string line)
        {
            lock (_sync)
            {
                _all.Add(line);
            }
            _pending.Writer.TryWrite(line);
        }

        public List<string> All
        {
            get
            {
                lock (_sync)
                {
                    return new List<string>(_all);
                }
            }
        }

        public async Task<string> NextLineAsync(int timeoutMs = 5000)
        {
            using (var timeout = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    return await _pending.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("No relay output within " + timeoutMs + "ms. Captured: " + Dump());
                }
            }
        }

        public async Task<JsonElement> NextJsonAsync(int timeoutMs = 5000)
        {
            string line = await NextLineAsync(timeoutMs).ConfigureAwait(false);
            using (JsonDocument document = JsonDocument.Parse(line))
            {
                return document.RootElement.Clone();
            }
        }

        public async Task<JsonElement> WaitForResponseAsync(string idRaw, int timeoutMs = 5000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                int remaining = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException("No response for id " + idRaw + ". Captured: " + Dump());
                }
                string line = await NextLineAsync(remaining).ConfigureAwait(false);
                using (JsonDocument document = JsonDocument.Parse(line))
                {
                    JsonElement root = document.RootElement;
                    JsonElement id;
                    if (root.TryGetProperty("id", out id) && id.GetRawText() == idRaw)
                    {
                        return root.Clone();
                    }
                }
            }
        }

        public async Task<bool> WaitForLineAsync(Func<JsonElement, bool> predicate, int timeoutMs = 5000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                int remaining = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                try
                {
                    string line = await NextLineAsync(remaining).ConfigureAwait(false);
                    using (JsonDocument document = JsonDocument.Parse(line))
                    {
                        if (predicate(document.RootElement))
                        {
                            return true;
                        }
                    }
                }
                catch (TimeoutException)
                {
                    return false;
                }
            }
            return false;
        }

        public bool Any(Func<JsonElement, bool> predicate)
        {
            foreach (string line in All)
            {
                using (JsonDocument document = JsonDocument.Parse(line))
                {
                    if (predicate(document.RootElement))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public string Dump()
        {
            lock (_sync)
            {
                return "[" + string.Join(" | ", _all) + "]";
            }
        }
    }

    public sealed class RelayHarness : IDisposable
    {
        public LineChannelReader Input = new LineChannelReader();
        public CollectingOutput Output = new CollectingOutput();
        public List<string> Logs = new List<string>();
        public RelayEngine Engine;
        public Task RunTask;

        public RelayHarness(RelayOptions options, string cacheDirectory)
        {
            Engine = new RelayEngine(options, Input, Output, cacheDirectory, message =>
            {
                lock (Logs)
                {
                    Logs.Add(message);
                }
            });
            RunTask = Task.Run(() => Engine.RunAsync());
        }

        public void Send(string json)
        {
            Input.Push(json);
        }

        public string JoinedLogs
        {
            get
            {
                lock (Logs)
                {
                    return string.Join("\n", Logs);
                }
            }
        }

        public void Dispose()
        {
            Input.Complete();
            try
            {
                if (!RunTask.Wait(4000))
                {
                    throw new TimeoutException("Relay did not stop after stdin EOF. Logs: " + JoinedLogs);
                }
            }
            catch (AggregateException)
            {
            }
        }
    }

    public static class Protocol
    {
        public const string InitializeParams = "{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test-client\",\"version\":\"1.0\"}}";

        public static string Initialize(string idRaw = "1")
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"method\":\"initialize\",\"params\":" + InitializeParams + "}";
        }

        public static string InitializedNotification()
        {
            return "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";
        }

        public static string ToolsList(string idRaw = "2")
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"method\":\"tools/list\"}";
        }

        public static string ToolsCall(string idRaw, string name = "ping", string argumentsJson = "{}")
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + argumentsJson + "}}";
        }

        public static string Cancelled(string requestIdRaw, string reason = "user cancelled")
        {
            return "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + requestIdRaw + ",\"reason\":\"" + reason + "\"}}";
        }

        public static RelayOptions OptionsFor(string url, int retrySeconds = 5, bool useCache = false, string token = null)
        {
            var options = new RelayOptions
            {
                Url = url,
                RetrySeconds = retrySeconds,
                UseCache = useCache,
                Token = token ?? string.Empty
            };
            return options;
        }
    }
}
