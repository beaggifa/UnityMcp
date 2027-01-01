using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class SseWriter
    {
        private readonly Stream _stream;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        public SseWriter(Stream stream)
        {
            _stream = stream;
        }

        public async Task WriteEventAsync(string eventName, string data, CancellationToken cancellationToken)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(eventName))
            {
                sb.Append("event: ").Append(eventName).Append('\n');
            }
            if (data != null)
            {
                string[] lines = data.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    sb.Append("data: ").Append(lines[i]).Append('\n');
                }
            }
            sb.Append('\n');
            await WriteRawAsync(sb.ToString(), cancellationToken).ConfigureAwait(false);
        }

        public Task WriteJsonEventAsync(JToken json, CancellationToken cancellationToken)
        {
            return WriteEventAsync("message", json == null ? "null" : json.ToString(Formatting.None), cancellationToken);
        }

        public async Task WriteCommentAsync(string comment, CancellationToken cancellationToken)
        {
            await WriteRawAsync(": " + (comment ?? "ping") + "\n\n", cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteRawAsync(string text, CancellationToken cancellationToken)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }

    /// <summary>Queues server-to-client JSON-RPC messages for an SSE stream.</summary>
    public sealed class SseSubscriber
    {
        private const int MaxQueued = 256;
        private readonly object _sync = new object();
        private readonly System.Collections.Generic.Queue<string> _queue = new System.Collections.Generic.Queue<string>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0, int.MaxValue);
        public readonly string Id = Guid.NewGuid().ToString("N");
        public string SessionId;
        private bool _closed;

        public bool IsClosed
        {
            get { lock (_sync) { return _closed; } }
        }

        public void Enqueue(JToken message)
        {
            if (message == null)
            {
                return;
            }
            EnqueueRaw(message.ToString(Formatting.None));
        }

        public void EnqueueRaw(string json)
        {
            lock (_sync)
            {
                if (_closed)
                {
                    return;
                }
                if (_queue.Count >= MaxQueued)
                {
                    _queue.Dequeue();
                }
                _queue.Enqueue(json);
            }
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Close()
        {
            lock (_sync)
            {
                _closed = true;
            }
            try
            {
                _signal.Release();
            }
            catch
            {
            }
        }

        /// <summary>Returns the next queued JSON message, or null on timeout/close/cancel.</summary>
        public async Task<string> WaitNextAsync(int timeoutMs, CancellationToken cancellationToken)
        {
            bool signaled;
            try
            {
                signaled = await _signal.WaitAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            if (IsClosed)
            {
                return null;
            }
            if (!signaled)
            {
                return null;
            }
            lock (_sync)
            {
                if (_queue.Count > 0)
                {
                    return _queue.Dequeue();
                }
            }
            return null;
        }
    }
}
