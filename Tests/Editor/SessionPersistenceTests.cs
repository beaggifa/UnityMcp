using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace UnityMcp.Editor.Tests
{
    public class SessionPersistenceTests
    {
        private McpServerHost _host;
        private int _port;
        private string _token;
        private bool _originalRequireApproval;

        [SetUp]
        public void SetUp()
        {
            McpSessionManager.Clock = delegate { return DateTime.UtcNow; };
            _host = TestHost.Host;
            _originalRequireApproval = _host.Sessions.RequireApproval;
            _host.Stop();
            SessionState.EraseString(McpServerHost.SessionsSessionKey);
            _host.Sessions.RequireApproval = false;
            _host.Start(0);
            _port = _host.Port;
            _token = _host.Settings.Token;
            Assert.Greater(_port, 0);
        }

        [TearDown]
        public void TearDown()
        {
            McpSessionManager.Clock = delegate { return DateTime.UtcNow; };
            _host.Sessions.RequireApproval = _originalRequireApproval;
            SessionState.EraseString(McpServerHost.SessionsSessionKey);
            try
            {
                _host.Stop();
            }
            catch
            {
            }
            try
            {
                MainThreadDispatcher.Initialize();
            }
            catch
            {
            }
        }

        private static string InitializeBody(string protocolVersion, int id = 1)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = "initialize",
                ["params"] = new JObject
                {
                    ["protocolVersion"] = protocolVersion,
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "SessionPersistenceTest", ["version"] = "1.0" }
                }
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string RpcBody(string method, JToken id = null, JObject parameters = null)
        {
            var message = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method
            };
            if (id != null)
            {
                message["id"] = id;
            }
            if (parameters != null)
            {
                message["params"] = parameters;
            }
            return message.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static Dictionary<string, string> SessionHeaders(string sessionId, string protocolVersion = null)
        {
            var headers = new Dictionary<string, string> { ["Mcp-Session-Id"] = sessionId };
            if (protocolVersion != null)
            {
                headers["MCP-Protocol-Version"] = protocolVersion;
            }
            return headers;
        }

        private string InitSession()
        {
            HttpTestResult init = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody(McpProtocol.LatestVersion), "application/json");
            Assert.AreEqual(200, init.Status, init.Body);
            string sessionId = init.Header("Mcp-Session-Id");
            Assert.IsFalse(string.IsNullOrEmpty(sessionId));
            return sessionId;
        }

        private HttpTestResult ListTools(string sessionId)
        {
            return TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("tools/list", new JValue(2)), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
        }

        [Test]
        public void Reload_KeepsStreamableSessionValid()
        {
            string sessionId = InitSession();
            Assert.IsNotNull(_host.Sessions.Get(sessionId));

            _host.ShutdownForReload();
            string snapshot = SessionState.GetString(McpServerHost.SessionsSessionKey, string.Empty);
            Assert.IsFalse(string.IsNullOrEmpty(snapshot), "Reload must persist streamable sessions");
            StringAssert.Contains(sessionId, snapshot);

            McpServerHost.Bootstrap(true);
            Assert.IsTrue(_host.IsRunning);
            Assert.AreEqual(_port, _host.Port);
            Assert.IsTrue(string.IsNullOrEmpty(SessionState.GetString(McpServerHost.SessionsSessionKey, string.Empty)),
                "Persisted sessions must be consumed on restore");

            McpSession restored = _host.Sessions.Get(sessionId);
            Assert.IsNotNull(restored, "Session should survive a domain reload");
            Assert.AreEqual("SessionPersistenceTest", restored.ClientName);
            Assert.AreEqual(McpProtocol.LatestVersion, restored.ProtocolVersion);
            Assert.IsFalse(restored.IsLegacy);
            Assert.IsTrue(restored.Approved);

            HttpTestResult list = ListTools(sessionId);
            Assert.AreEqual(200, list.Status, list.Body);
            Assert.IsNull(list.Json()["error"]);
            Assert.GreaterOrEqual(((JArray)list.Json()["result"]["tools"]).Count, 40);
        }

        [Test]
        public void Reload_KeepsApprovalState()
        {
            _host.Sessions.RequireApproval = true;
            string sessionId = InitSession();

            HttpTestResult pending = ListTools(sessionId);
            Assert.AreEqual(200, pending.Status, pending.Body);
            Assert.AreEqual(-32002, pending.Json()["error"].Value<int>("code"));
            Assert.AreEqual("pending_approval", pending.Json()["error"]["data"].Value<string>("state"));

            Assert.IsTrue(_host.Sessions.Approve(sessionId));
            _host.ShutdownForReload();
            McpServerHost.Bootstrap(true);
            Assert.IsTrue(_host.IsRunning);
            Assert.IsTrue(_host.Sessions.RequireApproval, "Approval requirement should stay enabled after restore");

            HttpTestResult list = ListTools(sessionId);
            Assert.AreEqual(200, list.Status, list.Body);
            Assert.IsNull(list.Json()["error"], "Approved session should stay approved across reload");
            Assert.IsNotNull(_host.Sessions.Get(sessionId));
        }

        [Test]
        public void Export_OmitsLegacySessionsAndCapsCountAndSize()
        {
            var manager = new McpSessionManager(false);
            McpSession legacy = manager.Create(McpProtocol.LegacyVersion, "ua", "legacy", "1", true);
            McpSession streamable = manager.Create(McpProtocol.LatestVersion, "ua", "streamable", "1", false);
            streamable.Approved = true;
            streamable.Initialized = true;
            streamable.LastMethod = "tools/list";

            string json = manager.ExportState();
            JObject root = JObject.Parse(json);
            var sessions = (JArray)root["sessions"];
            Assert.AreEqual(1, sessions.Count);
            Assert.AreEqual(streamable.Id, sessions[0].Value<string>("id"));
            Assert.IsFalse(json.Contains(legacy.Id));

            var many = new McpSessionManager(false);
            var legacyIds = new List<string>();
            var streamableIds = new List<string>();
            for (int i = 0; i < 40; i++)
            {
                McpSession created = many.Create(McpProtocol.LatestVersion, "ua", "client-" + i, "1", i % 10 == 0);
                if (created.IsLegacy)
                {
                    legacyIds.Add(created.Id);
                }
                else
                {
                    streamableIds.Add(created.Id);
                }
            }
            string manyJson = many.ExportState();
            var manySessions = (JArray)JObject.Parse(manyJson)["sessions"];
            Assert.AreEqual(McpSessionManager.MaxPersistedSessions, manySessions.Count);
            var exportedIds = new HashSet<string>(manySessions.Select(s => s.Value<string>("id")));
            foreach (string legacyId in legacyIds)
            {
                Assert.IsFalse(exportedIds.Contains(legacyId));
            }
            Assert.IsTrue(streamableIds.Any(exportedIds.Contains));

            var bulky = new McpSessionManager(false);
            for (int i = 0; i < 20; i++)
            {
                McpSession created = bulky.Create(McpProtocol.LatestVersion, "ua", new string('x', 10000), "1", false);
                created.Initialized = true;
            }
            string bulkyJson = bulky.ExportState();
            int bulkyCount = ((JArray)JObject.Parse(bulkyJson)["sessions"]).Count;
            Assert.Greater(bulkyCount, 0);
            Assert.Less(bulkyCount, 20, "Export must stop once the size cap is reached");
            Assert.LessOrEqual(bulkyJson.Length, McpSessionManager.MaxPersistedCharacters + 1024);
        }

        [Test]
        public void RestoreRoundTrip_PreservesMetadataAndDropsExpiredOrDuplicates()
        {
            var source = new McpSessionManager(false);
            McpSession session = source.Create("2025-06-18", "UA/1", "client-x", "2.0", false);
            session.Approved = true;
            session.Initialized = true;
            session.LastMethod = "tools/list";
            string json = source.ExportState();

            var target = new McpSessionManager(true);
            Assert.AreEqual(1, target.RestoreState(json, DateTime.UtcNow));
            McpSession restored = target.Get(session.Id);
            Assert.IsNotNull(restored);
            Assert.AreEqual("2025-06-18", restored.ProtocolVersion);
            Assert.AreEqual("client-x", restored.ClientName);
            Assert.AreEqual("2.0", restored.ClientVersion);
            Assert.AreEqual("UA/1", restored.UserAgent);
            Assert.IsTrue(restored.Approved);
            Assert.IsTrue(restored.Initialized);
            Assert.IsFalse(restored.IsLegacy);
            Assert.AreEqual("tools/list", restored.LastMethod);
            Assert.AreEqual(session.CreatedUtc, restored.CreatedUtc);

            Assert.AreEqual(0, target.RestoreState(json, DateTime.UtcNow), "Duplicate restore must be a no-op");

            var expired = new McpSessionManager(false);
            DateTime later = DateTime.UtcNow + McpSessionManager.IdleTimeout + TimeSpan.FromMinutes(1);
            Assert.AreEqual(0, expired.RestoreState(json, later), "Sessions idle beyond the timeout must be dropped");
            Assert.AreEqual(0, expired.Count);
        }

        [Test]
        public void SweepExpired_RemovesOnlyIdleSessionsWithoutSubscribersOrActiveRequests()
        {
            var manager = new McpSessionManager(false);
            McpSession idle = manager.Create(McpProtocol.LatestVersion, "ua", "idle", "1", false);
            McpSession subscribed = manager.Create(McpProtocol.LatestVersion, "ua", "subscribed", "1", false);
            McpSession active = manager.Create(McpProtocol.LatestVersion, "ua", "active", "1", false);
            var subscriber = new SseSubscriber { SessionId = subscribed.Id };
            manager.AddSubscriber(subscribed, subscriber);
            var cts = new CancellationTokenSource();
            manager.RegisterRequest(active, "req-1", cts);

            int changed = 0;
            manager.Changed += delegate { changed++; };

            Assert.AreEqual(0, manager.SweepExpired(DateTime.UtcNow.AddHours(1)), "Fresh sessions must not expire");
            Assert.AreEqual(0, changed);

            DateTime future = DateTime.UtcNow + McpSessionManager.IdleTimeout + TimeSpan.FromMinutes(5);
            Assert.AreEqual(1, manager.SweepExpired(future));
            Assert.IsNull(manager.Get(idle.Id));
            Assert.IsNotNull(manager.Get(subscribed.Id), "Sessions with a live SSE subscriber must be kept");
            Assert.IsNotNull(manager.Get(active.Id), "Sessions with an active request must be kept");
            Assert.AreEqual(2, manager.Count);
            Assert.AreEqual(1, changed);

            manager.RemoveSubscriber(subscribed, subscriber);
            manager.UnregisterRequest(active, "req-1", cts);
            int changedBeforeSecondSweep = changed;
            Assert.AreEqual(2, manager.SweepExpired(future));
            Assert.AreEqual(0, manager.Count);
            Assert.AreEqual(changedBeforeSecondSweep + 1, changed);
            cts.Dispose();
        }

        [Test]
        public void Get_TriggersThrottledSweepUsingInjectableClock()
        {
            Func<DateTime> original = McpSessionManager.Clock;
            DateTime now = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            try
            {
                McpSessionManager.Clock = delegate { return now; };
                var manager = new McpSessionManager(false);
                McpSession session = manager.Create(McpProtocol.LatestVersion, "ua", "clocked", "1", false);
                Assert.AreEqual(now, session.LastActivityUtc);
                Assert.IsNotNull(manager.Get(session.Id));

                now = now.AddHours(13);
                Assert.IsNull(manager.Get(session.Id), "Get should sweep sessions idle beyond the timeout");
                Assert.AreEqual(0, manager.Count);
            }
            finally
            {
                McpSessionManager.Clock = original;
            }
        }

        [Test]
        public void StopAndQuit_ClearPersistedSessions()
        {
            string sessionId = InitSession();
            Assert.IsNotNull(_host.Sessions.Get(sessionId));
            _host.Stop();
            Assert.IsTrue(string.IsNullOrEmpty(SessionState.GetString(McpServerHost.SessionsSessionKey, string.Empty)),
                "Manual stop must not leave persisted sessions behind");

            _host.Start(0);
            _port = _host.Port;
            string secondSession = InitSession();
            Assert.IsNotNull(_host.Sessions.Get(secondSession));
            _host.ShutdownForReload();
            Assert.IsFalse(string.IsNullOrEmpty(SessionState.GetString(McpServerHost.SessionsSessionKey, string.Empty)));
            _host.ShutdownForQuit();
            Assert.IsTrue(string.IsNullOrEmpty(SessionState.GetString(McpServerHost.SessionsSessionKey, string.Empty)),
                "Quit must clear a snapshot left by reload");
        }

        [Test]
        public void Start_WhenPreferredPortIsBusy_PersistsFallbackPortAsPreferred()
        {
            int originalPort = _host.Settings.Port;
            _host.Stop();
            int busyPort = FindFreeAdjacentPorts();
            var blocker = new TcpListener(IPAddress.Loopback, busyPort);
            try
            {
                blocker.ExclusiveAddressUse = true;
            }
            catch
            {
            }
            blocker.Start();
            try
            {
                int bound = _host.Start(busyPort);
                Assert.AreNotEqual(busyPort, bound);
                Assert.AreEqual(busyPort + 1, bound);
                Assert.AreEqual(bound, _host.Settings.Port);
                Assert.AreEqual(bound, McpServerSettings.Load().Port, "Fallback port must be persisted as the new preferred port");

                int again = _host.Start();
                Assert.AreEqual(bound, again);
            }
            finally
            {
                try
                {
                    _host.Stop();
                }
                catch
                {
                }
                blocker.Stop();
                _host.Settings.Port = originalPort;
                _host.SaveSettings();
            }
        }

        private static int FindFreeAdjacentPorts()
        {
            for (int port = McpServerSettings.MaxPort - 1; port >= McpServerSettings.DefaultPort; port--)
            {
                if (CanBind(port) && CanBind(port + 1))
                {
                    return port;
                }
            }
            Assert.Fail("No free adjacent ports in the 8765-8799 range");
            return 0;
        }

        private static bool CanBind(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
                listener.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }
}
