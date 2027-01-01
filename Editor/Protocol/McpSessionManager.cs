using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class McpSession
    {
        public string Id;
        public string ProtocolVersion;
        public string ClientName;
        public string ClientVersion;
        public string UserAgent;
        public bool Approved;
        public bool IsLegacy;
        public bool Initialized;
        public DateTime CreatedUtc;
        public DateTime LastActivityUtc;
        public string LastMethod;
        public readonly List<SseSubscriber> Subscribers = new List<SseSubscriber>();
        public readonly Queue<string> PendingMessages = new Queue<string>();
        public readonly Dictionary<string, CancellationTokenSource> ActiveRequests = new Dictionary<string, CancellationTokenSource>();
        public readonly object Sync = new object();

        public bool IsStreamable
        {
            get { return !IsLegacy; }
        }

        public JObject ToJson()
        {
            lock (Sync)
            {
                return new JObject
                {
                    ["session_id"] = Id,
                    ["protocolVersion"] = ProtocolVersion,
                    ["transport"] = IsLegacy ? "sse" : "streamable-http",
                    ["approved"] = Approved,
                    ["initialized"] = Initialized,
                    ["clientName"] = ClientName ?? string.Empty,
                    ["clientVersion"] = ClientVersion ?? string.Empty,
                    ["userAgent"] = UserAgent ?? string.Empty,
                    ["subscribers"] = Subscribers.Count,
                    ["createdAtUtc"] = CreatedUtc.ToString("o"),
                    ["lastActivityUtc"] = LastActivityUtc.ToString("o"),
                    ["lastMethod"] = LastMethod ?? string.Empty
                };
            }
        }
    }

    public sealed class McpSessionManager
    {
        private const int MaxPendingPerSession = 64;
        private readonly object _sync = new object();
        private readonly Dictionary<string, McpSession> _sessions = new Dictionary<string, McpSession>(StringComparer.Ordinal);
        public bool RequireApproval;

        public event Action Changed;

        public McpSessionManager(bool requireApproval)
        {
            RequireApproval = requireApproval;
        }

        public int Count
        {
            get { lock (_sync) { return _sessions.Count; } }
        }

        public McpSession Create(string protocolVersion, string userAgent, string clientName, string clientVersion, bool isLegacy)
        {
            var session = new McpSession
            {
                Id = GenerateSessionId(),
                ProtocolVersion = protocolVersion,
                UserAgent = userAgent,
                ClientName = clientName,
                ClientVersion = clientVersion,
                Approved = !RequireApproval,
                IsLegacy = isLegacy,
                Initialized = false,
                CreatedUtc = DateTime.UtcNow,
                LastActivityUtc = DateTime.UtcNow
            };
            lock (_sync)
            {
                _sessions[session.Id] = session;
            }
            RaiseChanged();
            return session;
        }

        public McpSession Get(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            lock (_sync)
            {
                McpSession session;
                return _sessions.TryGetValue(id, out session) ? session : null;
            }
        }

        public bool Remove(string id)
        {
            McpSession session;
            lock (_sync)
            {
                if (!_sessions.TryGetValue(id, out session))
                {
                    return false;
                }
                _sessions.Remove(id);
            }
            CloseSession(session);
            RaiseChanged();
            return true;
        }

        public void Clear()
        {
            List<McpSession> all;
            lock (_sync)
            {
                all = _sessions.Values.ToList();
                _sessions.Clear();
            }
            foreach (McpSession session in all)
            {
                CloseSession(session);
            }
            RaiseChanged();
        }

        private static void CloseSession(McpSession session)
        {
            lock (session.Sync)
            {
                foreach (SseSubscriber subscriber in session.Subscribers)
                {
                    subscriber.Close();
                }
                session.Subscribers.Clear();
                foreach (var pair in session.ActiveRequests)
                {
                    try
                    {
                        pair.Value.Cancel();
                    }
                    catch
                    {
                    }
                }
                session.ActiveRequests.Clear();
                session.PendingMessages.Clear();
            }
        }

        public bool Approve(string id)
        {
            McpSession session = Get(id);
            if (session == null)
            {
                return false;
            }
            session.Approved = true;
            session.LastActivityUtc = DateTime.UtcNow;
            RaiseChanged();
            return true;
        }

        public bool Deny(string id)
        {
            return Remove(id);
        }

        public void Touch(McpSession session)
        {
            if (session != null)
            {
                session.LastActivityUtc = DateTime.UtcNow;
            }
        }

        public List<McpSession> Snapshot()
        {
            lock (_sync)
            {
                return _sessions.Values.OrderByDescending(s => s.CreatedUtc).ToList();
            }
        }

        public void AddSubscriber(McpSession session, SseSubscriber subscriber)
        {
            if (session == null || subscriber == null)
            {
                return;
            }
            var pending = new List<string>();
            lock (session.Sync)
            {
                foreach (SseSubscriber existing in session.Subscribers.ToList())
                {
                    if (existing != subscriber)
                    {
                        existing.Close();
                    }
                }
                session.Subscribers.Clear();
                session.Subscribers.Add(subscriber);
                while (session.PendingMessages.Count > 0)
                {
                    pending.Add(session.PendingMessages.Dequeue());
                }
            }
            for (int i = 0; i < pending.Count; i++)
            {
                subscriber.EnqueueRaw(pending[i]);
            }
            RaiseChanged();
        }

        public void RemoveSubscriber(McpSession session, SseSubscriber subscriber)
        {
            if (session == null || subscriber == null)
            {
                return;
            }
            lock (session.Sync)
            {
                session.Subscribers.Remove(subscriber);
            }
            RaiseChanged();
        }

        public void SendToSession(McpSession session, JObject message)
        {
            if (session == null || message == null)
            {
                return;
            }
            string json = message.ToString(Newtonsoft.Json.Formatting.None);
            lock (session.Sync)
            {
                if (session.Subscribers.Count > 0)
                {
                    foreach (SseSubscriber subscriber in session.Subscribers)
                    {
                        subscriber.EnqueueRaw(json);
                    }
                }
                else
                {
                    if (session.PendingMessages.Count >= MaxPendingPerSession)
                    {
                        session.PendingMessages.Dequeue();
                    }
                    session.PendingMessages.Enqueue(json);
                }
            }
        }

        public void Broadcast(JObject notification)
        {
            if (notification == null)
            {
                return;
            }
            string json = notification.ToString(Newtonsoft.Json.Formatting.None);
            List<McpSession> snapshot = Snapshot();
            for (int i = 0; i < snapshot.Count; i++)
            {
                McpSession session = snapshot[i];
                lock (session.Sync)
                {
                    if (session.Subscribers.Count > 0)
                    {
                        foreach (SseSubscriber subscriber in session.Subscribers)
                        {
                            subscriber.EnqueueRaw(json);
                        }
                    }
                    else if (session.PendingMessages.Count < MaxPendingPerSession)
                    {
                        session.PendingMessages.Enqueue(json);
                    }
                }
            }
        }

        public void RegisterRequest(McpSession session, string key, CancellationTokenSource cts)
        {
            if (session == null || cts == null)
            {
                return;
            }
            lock (session.Sync)
            {
                session.ActiveRequests[key] = cts;
            }
        }

        public void UnregisterRequest(McpSession session, string key, CancellationTokenSource cts)
        {
            if (session == null)
            {
                return;
            }
            lock (session.Sync)
            {
                CancellationTokenSource existing;
                if (session.ActiveRequests.TryGetValue(key, out existing) && existing == cts)
                {
                    session.ActiveRequests.Remove(key);
                }
            }
        }

        public bool CancelRequest(McpSession session, string requestIdKey)
        {
            if (session == null || string.IsNullOrEmpty(requestIdKey))
            {
                return false;
            }
            CancellationTokenSource cts = null;
            lock (session.Sync)
            {
                if (session.ActiveRequests.TryGetValue(requestIdKey, out cts))
                {
                    session.ActiveRequests.Remove(requestIdKey);
                }
            }
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }
                return true;
            }
            return false;
        }

        public void RaiseChanged()
        {
            Action handler = Changed;
            if (handler == null)
            {
                return;
            }
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                McpLog.Warn("sessions", "Session change listener failed: " + ex.Message);
            }
        }

        private static string GenerateSessionId()
        {
            byte[] bytes = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(32);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
