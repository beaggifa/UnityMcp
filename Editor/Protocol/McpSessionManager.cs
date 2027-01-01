using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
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
        public const int MaxPersistedSessions = 32;
        public const int MaxPersistedCharacters = 128 * 1024;
        public static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(12);
        private const long SweepIntervalTicks = 60 * TimeSpan.TicksPerSecond;
        internal static Func<DateTime> Clock = delegate { return DateTime.UtcNow; };
        private readonly object _sync = new object();
        private readonly Dictionary<string, McpSession> _sessions = new Dictionary<string, McpSession>(StringComparer.Ordinal);
        private long _lastSweepUtcTicks;
        public bool RequireApproval;

        public event Action Changed;

        public McpSessionManager(bool requireApproval)
        {
            RequireApproval = requireApproval;
        }

        private static DateTime NowUtc()
        {
            DateTime now = Clock();
            return now.Kind == DateTimeKind.Utc ? now : now.ToUniversalTime();
        }

        public int Count
        {
            get { lock (_sync) { return _sessions.Count; } }
        }

        public McpSession Create(string protocolVersion, string userAgent, string clientName, string clientVersion, bool isLegacy)
        {
            DateTime now = NowUtc();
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
                CreatedUtc = now,
                LastActivityUtc = now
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
            MaybeSweep();
            lock (_sync)
            {
                McpSession session;
                return _sessions.TryGetValue(id, out session) ? session : null;
            }
        }

        /// <summary>Removes sessions that have been idle beyond <see cref="IdleTimeout"/> and have no live stream or request.</summary>
        public int SweepExpired(DateTime nowUtc)
        {
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            var expired = new List<McpSession>();
            lock (_sync)
            {
                foreach (McpSession session in _sessions.Values)
                {
                    if (nowUtc - session.LastActivityUtc <= IdleTimeout)
                    {
                        continue;
                    }
                    lock (session.Sync)
                    {
                        if (session.Subscribers.Count > 0 || session.ActiveRequests.Count > 0)
                        {
                            continue;
                        }
                    }
                    expired.Add(session);
                }
                for (int i = 0; i < expired.Count; i++)
                {
                    _sessions.Remove(expired[i].Id);
                }
            }
            if (expired.Count == 0)
            {
                return 0;
            }
            for (int i = 0; i < expired.Count; i++)
            {
                CloseSession(expired[i]);
            }
            RaiseChanged();
            return expired.Count;
        }

        private void MaybeSweep()
        {
            DateTime now = NowUtc();
            long nowTicks = now.Ticks;
            long last = Interlocked.Read(ref _lastSweepUtcTicks);
            if (nowTicks - last < SweepIntervalTicks)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _lastSweepUtcTicks, nowTicks, last) != last)
            {
                return;
            }
            try
            {
                SweepExpired(now);
            }
            catch (Exception ex)
            {
                McpLog.Warn("sessions", "Idle session sweep failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Serializes session metadata (never streams, queued messages or in-flight requests) so sessions
        /// can survive an editor domain reload.
        /// </summary>
        public string ExportState()
        {
            var array = new JArray();
            int totalChars = 0;
            List<McpSession> snapshot = Snapshot();
            for (int i = 0; i < snapshot.Count && array.Count < MaxPersistedSessions; i++)
            {
                McpSession session = snapshot[i];
                if (session == null || session.IsLegacy || string.IsNullOrEmpty(session.Id))
                {
                    continue;
                }
                JObject entry;
                lock (session.Sync)
                {
                    entry = new JObject
                    {
                        ["id"] = session.Id,
                        ["protocolVersion"] = session.ProtocolVersion,
                        ["clientName"] = session.ClientName ?? string.Empty,
                        ["clientVersion"] = session.ClientVersion ?? string.Empty,
                        ["userAgent"] = session.UserAgent ?? string.Empty,
                        ["approved"] = session.Approved,
                        ["initialized"] = session.Initialized,
                        ["createdAtUtc"] = session.CreatedUtc.ToString("o", CultureInfo.InvariantCulture),
                        ["lastActivityUtc"] = session.LastActivityUtc.ToString("o", CultureInfo.InvariantCulture),
                        ["lastMethod"] = session.LastMethod ?? string.Empty
                    };
                }
                int entryChars = entry.ToString(Newtonsoft.Json.Formatting.None).Length;
                if (array.Count > 0 && totalChars + entryChars > MaxPersistedCharacters)
                {
                    break;
                }
                totalChars += entryChars;
                array.Add(entry);
            }
            return new JObject
            {
                ["version"] = 1,
                ["sessions"] = array
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>Restores sessions produced by <see cref="ExportState"/>, dropping legacy or idle-expired entries.</summary>
        public int RestoreState(string json, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(json))
            {
                return 0;
            }
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            JArray entries;
            try
            {
                JObject root;
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    root = JObject.Load(reader);
                }
                entries = root["sessions"] as JArray;
            }
            catch (Exception ex)
            {
                McpLog.Warn("sessions", "Could not parse persisted sessions: " + ex.Message);
                return 0;
            }
            if (entries == null)
            {
                return 0;
            }
            var restored = new List<McpSession>();
            for (int i = 0; i < entries.Count && restored.Count < MaxPersistedSessions; i++)
            {
                JObject entry = entries[i] as JObject;
                if (entry == null)
                {
                    continue;
                }
                string id = entry.Value<string>("id");
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }
                DateTime created = ParseUtc(entry.Value<string>("createdAtUtc"), nowUtc);
                DateTime last = ParseUtc(entry.Value<string>("lastActivityUtc"), created);
                if (nowUtc - last > IdleTimeout)
                {
                    continue;
                }
                string protocol = entry.Value<string>("protocolVersion");
                restored.Add(new McpSession
                {
                    Id = id,
                    ProtocolVersion = McpProtocol.IsSupported(protocol) ? protocol : McpProtocol.LatestVersion,
                    ClientName = entry.Value<string>("clientName") ?? string.Empty,
                    ClientVersion = entry.Value<string>("clientVersion") ?? string.Empty,
                    UserAgent = entry.Value<string>("userAgent") ?? string.Empty,
                    Approved = entry.Value<bool?>("approved") ?? !RequireApproval,
                    IsLegacy = false,
                    Initialized = entry.Value<bool?>("initialized") ?? true,
                    CreatedUtc = created,
                    LastActivityUtc = last,
                    LastMethod = entry.Value<string>("lastMethod") ?? string.Empty
                });
            }
            int added = 0;
            lock (_sync)
            {
                for (int i = 0; i < restored.Count; i++)
                {
                    McpSession session = restored[i];
                    if (_sessions.ContainsKey(session.Id))
                    {
                        continue;
                    }
                    _sessions[session.Id] = session;
                    added++;
                }
            }
            if (added > 0)
            {
                RaiseChanged();
            }
            return added;
        }

        private static DateTime ParseUtc(string text, DateTime fallbackUtc)
        {
            if (!string.IsNullOrEmpty(text))
            {
                DateTime parsed;
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
                {
                    return parsed.Kind == DateTimeKind.Local
                        ? parsed.ToUniversalTime()
                        : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                }
            }
            return DateTime.SpecifyKind(fallbackUtc, DateTimeKind.Utc);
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
            session.LastActivityUtc = NowUtc();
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
                session.LastActivityUtc = NowUtc();
            }
            MaybeSweep();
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
