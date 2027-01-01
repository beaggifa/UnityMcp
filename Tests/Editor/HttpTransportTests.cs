using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace UnityMcp.Editor.Tests
{
    public class HttpTransportTests
    {
        private McpServerHost _host;
        private int _port;
        private string _token;
        private bool _originalRequireAuth;

        [SetUp]
        public void SetUp()
        {
            _host = TestHost.Host;
            _originalRequireAuth = _host.Settings.RequireAuth;
            _host.Stop();
            _host.Sessions.RequireApproval = false;
            _host.Start(0);
            _port = _host.Port;
            _token = _host.Settings.Token;
            Assert.Greater(_port, 0);
            Assert.IsFalse(string.IsNullOrEmpty(_token));
        }

        [TearDown]
        public void TearDown()
        {
            _host.Sessions.RequireApproval = false;
            _host.SetRequireAuth(_originalRequireAuth);
            _host.Registry.UnregisterCustom("sse_test_tool");
            try
            {
                _host.Stop();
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
                    ["clientInfo"] = new JObject { ["name"] = "HttpTest", ["version"] = "1.0" }
                }
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string RpcBody(string method, JToken id = null, JObject parameters = null)
        {
            var message = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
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

        private Dictionary<string, string> SessionHeaders(string sessionId, string protocolVersion = null)
        {
            var headers = new Dictionary<string, string> { ["Mcp-Session-Id"] = sessionId };
            if (protocolVersion != null)
            {
                headers["MCP-Protocol-Version"] = protocolVersion;
            }
            return headers;
        }

        private string InitSession(string protocolVersion, out HttpTestResult initResponse)
        {
            initResponse = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody(protocolVersion), "application/json");
            Assert.AreEqual(200, initResponse.Status, initResponse.Body);
            string sessionId = initResponse.Header("Mcp-Session-Id");
            Assert.IsFalse(string.IsNullOrEmpty(sessionId));
            return sessionId;
        }

        [Test]
        public void StreamableHttp_InitializeListCallPingDeleteLifecycle()
        {
            HttpTestResult init;
            string sessionId = InitSession(McpProtocol.LatestVersion, out init);
            JObject initJson = init.Json();
            Assert.AreEqual(200, init.Status);
            Assert.AreEqual(McpProtocol.LatestVersion, initJson["result"].Value<string>("protocolVersion"));
            Assert.AreEqual("UnityMcp", initJson["result"]["serverInfo"].Value<string>("name"));

            HttpTestResult notified = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("notifications/initialized"), "application/json", SessionHeaders(sessionId));
            Assert.AreEqual(202, notified.Status, notified.Body);
            Assert.IsTrue(string.IsNullOrEmpty(notified.Body));

            HttpTestResult list = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("tools/list", new JValue(2)), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, list.Status, list.Body);
            JArray tools = (JArray)list.Json()["result"]["tools"];
            Assert.IsTrue(tools.Count >= 40);

            HttpTestResult call = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("tools/call", new JValue("c-1"), new JObject
            {
                ["name"] = "manage_editor",
                ["arguments"] = new JObject { ["action"] = "get_version" }
            }), "application/json", SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, call.Status, call.Body);
            JObject callJson = call.Json();
            Assert.IsNull(callJson["error"]);
            Assert.AreEqual("c-1", callJson["id"].Value<string>());
            Assert.IsFalse(callJson["result"].Value<bool>("isError"));
            JObject envelope = callJson["result"]["structuredContent"] as JObject;
            Assert.IsNotNull(envelope);
            Assert.IsTrue(envelope.Value<bool>("success"));
            Assert.IsFalse(string.IsNullOrEmpty(callJson["result"]["content"][0].Value<string>("text")));

            HttpTestResult ping = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue("p")), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, ping.Status, ping.Body);
            Assert.AreEqual("p", ping.Json()["id"].Value<string>());

            HttpTestResult deleted = TestHttp.SendWithPump(_port, "DELETE", "/mcp", _token, null, "application/json", SessionHeaders(sessionId));
            Assert.AreEqual(204, deleted.Status, deleted.Body);
            Assert.AreEqual(sessionId, deleted.Header("Mcp-Session-Id"));

            HttpTestResult afterDelete = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue("z")), "application/json",
                SessionHeaders(sessionId));
            Assert.AreEqual(404, afterDelete.Status, afterDelete.Body);
            Assert.AreEqual(-32001, afterDelete.Json()["error"].Value<int>("code"));
        }

        [Test]
        public void StreamableHttp_InitializeReturnsNegotiatedVersion()
        {
            HttpTestResult init;
            string sessionId = InitSession("2025-03-26", out init);
            Assert.AreEqual("2025-03-26", init.Json()["result"].Value<string>("protocolVersion"));

            HttpTestResult unknownVersion = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody("1900-01-01"), "application/json");
            Assert.AreEqual(200, unknownVersion.Status, unknownVersion.Body);
            Assert.AreEqual(McpProtocol.LatestVersion, unknownVersion.Json()["result"].Value<string>("protocolVersion"));
            Assert.IsFalse(string.IsNullOrEmpty(unknownVersion.Header("Mcp-Session-Id")));
            Assert.IsFalse(string.IsNullOrEmpty(sessionId));
        }

        [Test]
        public void Authentication_IsOptionalUntilEnabled()
        {
            _host.SetRequireAuth(false);
            HttpTestResult noAuth = TestHttp.SendWithPump(_port, "POST", "/mcp", null, InitializeBody("2025-11-25"));
            Assert.AreEqual(200, noAuth.Status, noAuth.Body);
            Assert.IsFalse(string.IsNullOrEmpty(noAuth.Header("Mcp-Session-Id")));

            HttpTestResult wrongIgnored = TestHttp.SendWithPump(_port, "POST", "/mcp", "deadbeef", InitializeBody("2025-11-25", 2));
            Assert.AreEqual(200, wrongIgnored.Status, wrongIgnored.Body);

            _host.SetRequireAuth(true);
            HttpTestResult missing = TestHttp.SendWithPump(_port, "POST", "/mcp", null, InitializeBody("2025-11-25", 3));
            Assert.AreEqual(401, missing.Status, missing.Body);

            HttpTestResult wrong = TestHttp.SendWithPump(_port, "POST", "/mcp", "deadbeef", InitializeBody("2025-11-25", 4));
            Assert.AreEqual(401, wrong.Status, wrong.Body);

            HttpTestResult withHeader = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody("2025-11-25", 5));
            Assert.AreEqual(200, withHeader.Status, withHeader.Body);

            HttpTestResult withPath = TestHttp.SendWithPump(_port, "POST", "/mcp/" + _token, null, InitializeBody("2025-11-25", 6));
            Assert.AreEqual(200, withPath.Status, withPath.Body);

            _host.SetRequireAuth(false);
            HttpTestResult afterDisable = TestHttp.SendWithPump(_port, "POST", "/mcp", null, InitializeBody("2025-11-25", 7));
            Assert.AreEqual(200, afterDisable.Status, afterDisable.Body);
        }

        [Test]
        public void Authentication_RequiresBearerOrPathToken()
        {
            _host.SetRequireAuth(true);
            string body = RpcBody("ping", new JValue(1));
            HttpTestResult missing = TestHttp.SendWithPump(_port, "POST", "/mcp", null, body);
            Assert.AreEqual(401, missing.Status);
            StringAssert.Contains("Bearer", missing.Header("WWW-Authenticate"));
            StringAssert.Contains("Missing token", missing.Body);
            Assert.IsFalse(missing.Body.Contains(_token));

            HttpTestResult wrong = TestHttp.SendWithPump(_port, "POST", "/mcp", "deadbeef", body);
            Assert.AreEqual(401, wrong.Status);
            StringAssert.Contains("Bearer", wrong.Header("WWW-Authenticate"));

            HttpTestResult wrongPath = TestHttp.SendWithPump(_port, "POST", "/mcp/deadbeef", null, body);
            Assert.AreEqual(401, wrongPath.Status);

            HttpTestResult pathToken = TestHttp.SendWithPump(_port, "POST", "/mcp/" + _token, null, InitializeBody("2025-11-25"));
            Assert.AreEqual(200, pathToken.Status, pathToken.Body);
            Assert.IsFalse(string.IsNullOrEmpty(pathToken.Header("Mcp-Session-Id")));

            HttpTestResult headerAndWrongPath = TestHttp.SendWithPump(_port, "POST", "/mcp/deadbeef", _token, body);
            Assert.AreEqual(401, headerAndWrongPath.Status);

            HttpTestResult wrongPathOnly = TestHttp.SendWithPump(_port, "POST", "/mcp/" + _token + "/extra", _token, body);
            Assert.AreEqual(404, wrongPathOnly.Status, wrongPathOnly.Body);
        }

        [Test]
        public void HostAndOrigin_AreValidatedWithoutCors()
        {
            string rawHost = "POST /mcp HTTP/1.1\r\nHost: evil.example\r\nAuthorization: Bearer " + _token + "\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}";
            HttpTestResult badHost = TestHttp.SendRaw(_port, rawHost);
            Assert.AreEqual(403, badHost.Status, badHost.Body);

            string rawPort = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + (_port + 5) + "\r\nAuthorization: Bearer " + _token + "\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}";
            HttpTestResult wrongHostPort = TestHttp.SendRaw(_port, rawPort);
            Assert.AreEqual(403, wrongHostPort.Status, wrongHostPort.Body);

            HttpTestResult badOrigin = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(1)), "application/json",
                new Dictionary<string, string> { ["Origin"] = "http://evil.example" });
            Assert.AreEqual(403, badOrigin.Status, badOrigin.Body);

            HttpTestResult badOriginPort = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(1)), "application/json",
                new Dictionary<string, string> { ["Origin"] = "http://127.0.0.1:" + (_port + 1) });
            Assert.AreEqual(403, badOriginPort.Status, badOriginPort.Body);

            HttpTestResult options = TestHttp.SendWithPump(_port, "OPTIONS", "/mcp", _token, null, null, new Dictionary<string, string>
            {
                ["Origin"] = "http://127.0.0.1:" + _port
            });
            Assert.AreEqual(405, options.Status, options.Body);
            Assert.IsNull(options.Header("Access-Control-Allow-Origin"));
            Assert.IsNull(options.Header("Access-Control-Allow-Methods"));

            HttpTestResult optionsNoOrigin = TestHttp.SendWithPump(_port, "OPTIONS", "/mcp", _token);
            Assert.AreEqual(405, optionsNoOrigin.Status);

            HttpTestResult localOrigin = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(2)), "application/json",
                new Dictionary<string, string> { ["Origin"] = "http://127.0.0.1:" + _port });
            Assert.AreEqual(400, localOrigin.Status, localOrigin.Body);
            Assert.AreEqual(-32000, localOrigin.Json()["error"].Value<int>("code"));
            Assert.IsNull(localOrigin.Header("Access-Control-Allow-Origin"));
        }

        [Test]
        public void RequestLimits_EnforceBodyHeaderAndJsonParsing()
        {
            string tooLarge = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nAuthorization: Bearer " + _token
                + "\r\nContent-Type: application/json\r\nContent-Length: " + (1024 * 1024 + 1) + "\r\nConnection: close\r\n\r\n";
            HttpTestResult bodyLimit = TestHttp.SendRaw(_port, tooLarge);
            Assert.AreEqual(413, bodyLimit.Status, bodyLimit.Body);

            string hugeHeader = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + _port + "\r\nAuthorization: Bearer " + _token
                + "\r\nX-Fill: " + new string('a', 17000) + "\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}";
            HttpTestResult headerLimit = TestHttp.SendRaw(_port, hugeHeader);
            Assert.AreEqual(431, headerLimit.Status, headerLimit.Body);

            HttpTestResult wrongContentType = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, "{}", "text/plain");
            Assert.AreEqual(415, wrongContentType.Status, wrongContentType.Body);

            HttpTestResult wrongProtocolHeader = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(1)), "application/json",
                new Dictionary<string, string> { ["MCP-Protocol-Version"] = "1999-01-01" });
            Assert.AreEqual(400, wrongProtocolHeader.Status, wrongProtocolHeader.Body);

            HttpTestResult malformed = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, "{not json");
            Assert.AreEqual(400, malformed.Status, malformed.Body);
            Assert.AreEqual(-32700, malformed.Json()["error"].Value<int>("code"));

            string trailing = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"} trailing";
            HttpTestResult trailingResult = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, trailing);
            Assert.AreEqual(400, trailingResult.Status, trailingResult.Body);
            Assert.AreEqual(-32700, trailingResult.Json()["error"].Value<int>("code"));

            string deep = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"params\":{\"x\":" + new string('[', 70) + new string(']', 70) + "}}";
            HttpTestResult deepResult = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, deep);
            Assert.AreEqual(400, deepResult.Status, deepResult.Body);
            Assert.AreEqual(-32700, deepResult.Json()["error"].Value<int>("code"));

            HttpTestResult scalar = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, "123");
            Assert.AreEqual(400, scalar.Status, scalar.Body);
            Assert.AreEqual(-32600, scalar.Json()["error"].Value<int>("code"));
        }

        [Test]
        public void SessionErrors_ReturnExpectedStatusCodes()
        {
            HttpTestResult missing = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(1)));
            Assert.AreEqual(400, missing.Status, missing.Body);
            Assert.AreEqual(-32000, missing.Json()["error"].Value<int>("code"));

            HttpTestResult unknown = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(1)), "application/json",
                SessionHeaders("0123456789abcdef0123456789abcdef"));
            Assert.AreEqual(404, unknown.Status, unknown.Body);
            Assert.AreEqual(-32001, unknown.Json()["error"].Value<int>("code"));

            HttpTestResult getNoSession = TestHttp.SendWithPump(_port, "GET", "/mcp", _token, null, null,
                new Dictionary<string, string> { ["Accept"] = "text/event-stream" });
            Assert.AreEqual(400, getNoSession.Status, getNoSession.Body);

            HttpTestResult getUnknown = TestHttp.SendWithPump(_port, "GET", "/mcp", _token, null, null,
                new Dictionary<string, string> { ["Accept"] = "text/event-stream", ["Mcp-Session-Id"] = "ffffffffffffffffffffffffffffffff" });
            Assert.AreEqual(404, getUnknown.Status, getUnknown.Body);

            HttpTestResult deleteNoSession = TestHttp.SendWithPump(_port, "DELETE", "/mcp", _token);
            Assert.AreEqual(400, deleteNoSession.Status, deleteNoSession.Body);

            HttpTestResult deleteUnknown = TestHttp.SendWithPump(_port, "DELETE", "/mcp", _token, null, null, SessionHeaders("ffffffffffffffffffffffffffffffff"));
            Assert.AreEqual(404, deleteUnknown.Status, deleteUnknown.Body);

            HttpTestResult init;
            string sessionId = InitSession(McpProtocol.LatestVersion, out init);
            HttpTestResult wrongAccept = TestHttp.SendWithPump(_port, "GET", "/mcp", _token, null, null, new Dictionary<string, string>
            {
                ["Accept"] = "application/json",
                ["Mcp-Session-Id"] = sessionId
            });
            Assert.AreEqual(406, wrongAccept.Status, wrongAccept.Body);
        }

        [Test]
        public void Batching_AllowedOnlyFor20250326()
        {
            HttpTestResult initOld;
            string oldSession = InitSession("2025-03-26", out initOld);
            string batchBody = "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}]";
            HttpTestResult batchOld = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, batchBody, "application/json",
                SessionHeaders(oldSession, "2025-03-26"));
            Assert.AreEqual(200, batchOld.Status, batchOld.Body);
            JArray responses = JArray.Parse(batchOld.Body);
            Assert.AreEqual(2, responses.Count);
            Assert.AreEqual(1, responses[0]["id"].Value<int>());
            Assert.AreEqual(2, responses[1]["id"].Value<int>());

            HttpTestResult notificationsOnly = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, "[{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}]", "application/json",
                SessionHeaders(oldSession, "2025-03-26"));
            Assert.AreEqual(202, notificationsOnly.Status, notificationsOnly.Body);

            int sessionsBefore = _host.Sessions.Count;
            string initInBatch = "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}]";
            HttpTestResult batchWithInit = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, initInBatch, "application/json",
                SessionHeaders(oldSession, "2025-03-26"));
            Assert.AreEqual(200, batchWithInit.Status, batchWithInit.Body);
            JArray initBatchResponses = JArray.Parse(batchWithInit.Body);
            Assert.AreEqual(2, initBatchResponses.Count);
            Assert.IsNull(initBatchResponses[0]["error"]);
            Assert.AreEqual(-32600, initBatchResponses[1]["error"].Value<int>("code"));
            StringAssert.Contains("initialize", initBatchResponses[1]["error"].Value<string>("message"));
            Assert.AreEqual(sessionsBefore, _host.Sessions.Count);

            HttpTestResult emptyBatch = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, "[]", "application/json",
                SessionHeaders(oldSession, "2025-03-26"));
            Assert.AreEqual(200, emptyBatch.Status, emptyBatch.Body);
            Assert.AreEqual(-32600, emptyBatch.Json()["error"].Value<int>("code"));

            HttpTestResult missingSession = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, batchBody, "application/json");
            Assert.AreEqual(400, missingSession.Status, missingSession.Body);
            Assert.AreEqual(-32000, missingSession.Json()["error"].Value<int>("code"));

            HttpTestResult unknownSession = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, batchBody, "application/json",
                SessionHeaders("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "2025-03-26"));
            Assert.AreEqual(404, unknownSession.Status, unknownSession.Body);
            Assert.AreEqual(-32001, unknownSession.Json()["error"].Value<int>("code"));

            HttpTestResult initNew;
            string newSession = InitSession("2025-06-18", out initNew);
            HttpTestResult batchNew = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, batchBody, "application/json",
                SessionHeaders(newSession, "2025-06-18"));
            Assert.AreEqual(400, batchNew.Status, batchNew.Body);
            JObject batchNewJson = batchNew.Json();
            Assert.AreEqual(-32600, batchNewJson["error"].Value<int>("code"));
            Assert.AreEqual("2025-06-18", batchNewJson["error"]["data"].Value<string>("protocolVersion"));

            HttpTestResult initLatest;
            string latestSession = InitSession("2025-11-25", out initLatest);
            HttpTestResult batchLatest = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, batchBody, "application/json",
                SessionHeaders(latestSession, "2025-11-25"));
            Assert.AreEqual(400, batchLatest.Status, batchLatest.Body);
            Assert.AreEqual(-32600, batchLatest.Json()["error"].Value<int>("code"));
        }

        [Test]
        public void StreamableGet_StreamsListChangedNotification()
        {
            HttpTestResult init;
            string sessionId = InitSession(McpProtocol.LatestVersion, out init);
            using (var stream = new SseTestStream(_port, "/mcp", _token, "text/event-stream", SessionHeaders(sessionId)))
            {
                stream.WaitHeaders(10000);
                Assert.AreEqual(200, stream.Status, stream.Failure ?? "");
                StringAssert.Contains("text/event-stream", stream.Header("Content-Type"));
                SseTestEvent connected = stream.WaitEvent(10000);
                Assert.IsTrue(connected.IsComment);
                StringAssert.Contains("connected", connected.Data);

                _host.Registry.RegisterCustom("sse_test_tool", "test", null, null, delegate(JObject args, McpToolContext ctx)
                {
                    return ToolResult.Success("ok", null);
                });
                SseTestEvent changed = stream.WaitEvent(10000, delegate(SseTestEvent ev)
                {
                    return !ev.IsComment && ev.Data != null && ev.Data.Contains("notifications/tools/list_changed");
                });
                Assert.AreEqual("message", changed.EventName);
                JObject notification = JObject.Parse(changed.Data);
                Assert.AreEqual("2.0", notification.Value<string>("jsonrpc"));
                Assert.AreEqual("notifications/tools/list_changed", notification.Value<string>("method"));
                _host.Registry.UnregisterCustom("sse_test_tool");
            }
        }

        [Test]
        public void LegacySse_EndpointAndMessagesRoundtrip()
        {
            _host.SetRequireAuth(true);
            HttpTestResult init;
            string streamableSession = InitSession(McpProtocol.LatestVersion, out init);

            using (var stream = new SseTestStream(_port, "/sse", _token))
            {
                stream.WaitHeaders(10000);
                Assert.AreEqual(200, stream.Status, stream.Failure ?? "");
                StringAssert.Contains("text/event-stream", stream.Header("Content-Type"));

                SseTestEvent endpoint = stream.WaitEvent(10000, delegate(SseTestEvent ev) { return !ev.IsComment && ev.EventName == "endpoint"; });
                StringAssert.StartsWith("/messages?sessionId=", endpoint.Data);
                string legacySession = endpoint.Data.Substring("/messages?sessionId=".Length);
                Assert.IsFalse(string.IsNullOrEmpty(legacySession));

                McpSession session = _host.Sessions.Get(legacySession);
                Assert.IsNotNull(session);
                Assert.IsTrue(session.IsLegacy);
                Assert.AreEqual(McpProtocol.LegacyVersion, session.ProtocolVersion);

                HttpTestResult streamableGetLegacy = TestHttp.SendWithPump(_port, "GET", "/mcp", _token, null, null, new Dictionary<string, string>
                {
                    ["Accept"] = "text/event-stream",
                    ["Mcp-Session-Id"] = legacySession
                });
                Assert.AreEqual(400, streamableGetLegacy.Status, streamableGetLegacy.Body);
                StringAssert.Contains("legacy", streamableGetLegacy.Body.ToLowerInvariant());

                HttpTestResult postInit = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, InitializeBody("2024-11-05", 1));
                Assert.AreEqual(202, postInit.Status, postInit.Body);
                SseTestEvent initEvent = stream.WaitEvent(10000, delegate(SseTestEvent ev) { return !ev.IsComment && ev.EventName == "message"; });
                JObject initJson = JObject.Parse(initEvent.Data);
                Assert.AreEqual(1, initJson["id"].Value<int>());
                Assert.AreEqual(McpProtocol.LegacyVersion, initJson["result"].Value<string>("protocolVersion"));

                HttpTestResult postList = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, RpcBody("tools/list", new JValue(2)));
                Assert.AreEqual(202, postList.Status, postList.Body);
                SseTestEvent listEvent = stream.WaitEvent(10000, delegate(SseTestEvent ev) { return !ev.IsComment && ev.EventName == "message"; });
                JObject listJson = JObject.Parse(listEvent.Data);
                Assert.AreEqual(2, listJson["id"].Value<int>());
                Assert.IsTrue(((JArray)listJson["result"]["tools"]).Count >= 40);

                HttpTestResult postCall = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, RpcBody("tools/call", new JValue(3), new JObject
                {
                    ["name"] = "manage_editor",
                    ["arguments"] = new JObject { ["action"] = "get_version" }
                }));
                Assert.AreEqual(202, postCall.Status, postCall.Body);
                SseTestEvent callEvent = stream.WaitEvent(15000, delegate(SseTestEvent ev) { return !ev.IsComment && ev.EventName == "message"; });
                JObject callJson = JObject.Parse(callEvent.Data);
                Assert.AreEqual(3, callJson["id"].Value<int>());
                Assert.IsNull(callJson["result"]["structuredContent"]);
                Assert.IsFalse(callJson["result"].Value<bool>("isError"));
                JObject envelope = JObject.Parse(callJson["result"]["content"][0].Value<string>("text"));
                Assert.IsTrue(envelope.Value<bool>("success"));

                HttpTestResult noSession = TestHttp.SendWithPump(_port, "POST", "/messages", _token, RpcBody("ping", new JValue(4)));
                Assert.AreEqual(400, noSession.Status, noSession.Body);
                Assert.AreEqual(-32000, noSession.Json()["error"].Value<int>("code"));

                HttpTestResult unknownSession = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=ffffffffffffffffffffffffffffffff", _token, RpcBody("ping", new JValue(5)));
                Assert.AreEqual(404, unknownSession.Status, unknownSession.Body);
                Assert.AreEqual(-32001, unknownSession.Json()["error"].Value<int>("code"));

                HttpTestResult wrongTransport = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + streamableSession, _token, RpcBody("ping", new JValue(6)));
                Assert.AreEqual(400, wrongTransport.Status, wrongTransport.Body);
                Assert.AreEqual(-32000, wrongTransport.Json()["error"].Value<int>("code"));

                HttpTestResult arrayBody = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, "[{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}]");
                Assert.AreEqual(400, arrayBody.Status, arrayBody.Body);
                Assert.AreEqual(-32600, arrayBody.Json()["error"].Value<int>("code"));

                HttpTestResult badJson = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, "{bad");
                Assert.AreEqual(400, badJson.Status, badJson.Body);
                Assert.AreEqual(-32700, badJson.Json()["error"].Value<int>("code"));

                HttpTestResult accepted = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, _token, RpcBody("notifications/initialized"));
                Assert.AreEqual(202, accepted.Status, accepted.Body);

                HttpTestResult wrongToken = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=" + legacySession, "bad-token", RpcBody("ping", new JValue(8)));
                Assert.AreEqual(401, wrongToken.Status, wrongToken.Body);
            }

            TestHost.PumpUntil(delegate { return _host.Sessions.Get(streamableSession) != null; }, 3000, "streamable session still present");
        }

        [Test]
        public void LegacySse_ClosingStreamRemovesSession()
        {
            string legacySession;
            using (var stream = new SseTestStream(_port, "/sse", _token))
            {
                stream.WaitHeaders(10000);
                SseTestEvent endpoint = stream.WaitEvent(10000, delegate(SseTestEvent ev) { return !ev.IsComment && ev.EventName == "endpoint"; });
                legacySession = endpoint.Data.Substring("/messages?sessionId=".Length);
                Assert.IsNotNull(_host.Sessions.Get(legacySession));
            }
            TestHost.PumpUntil(delegate { return _host.Sessions.Get(legacySession) == null; }, 5000, "legacy session cleanup");
        }

        [Test]
        public void Approval_BlocksCallsUntilApprovedAndDenyRemovesSession()
        {
            _host.Sessions.RequireApproval = true;

            HttpTestResult init;
            string sessionId = InitSession(McpProtocol.LatestVersion, out init);
            HttpTestResult blocked = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("tools/list", new JValue(1)), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, blocked.Status, blocked.Body);
            JObject blockedJson = blocked.Json();
            Assert.AreEqual(-32002, blockedJson["error"].Value<int>("code"));
            Assert.AreEqual("pending_approval", blockedJson["error"]["data"].Value<string>("state"));
            Assert.AreEqual(sessionId, blockedJson["error"]["data"].Value<string>("sessionId"));

            HttpTestResult ping = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(2)), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, ping.Status, ping.Body);
            Assert.IsNull(ping.Json()["error"]);

            Assert.IsTrue(_host.Sessions.Approve(sessionId));
            HttpTestResult allowed = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("tools/list", new JValue(3)), "application/json",
                SessionHeaders(sessionId, McpProtocol.LatestVersion));
            Assert.AreEqual(200, allowed.Status, allowed.Body);
            Assert.IsNull(allowed.Json()["error"]);
            Assert.IsTrue(((JArray)allowed.Json()["result"]["tools"]).Count >= 40);

            string secondSession = InitSession(McpProtocol.LatestVersion, out init);
            Assert.IsTrue(_host.Sessions.Deny(secondSession));
            HttpTestResult afterDeny = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, RpcBody("ping", new JValue(4)), "application/json",
                SessionHeaders(secondSession, McpProtocol.LatestVersion));
            Assert.AreEqual(404, afterDeny.Status, afterDeny.Body);
        }

        [Test]
        public void Lifecycle_DiscoveryFileStatusRestartAndPortRelease()
        {
            string discoveryPath = DiscoveryFile.FilePath;
            Assert.IsTrue(File.Exists(discoveryPath), "Discovery file should exist while running");
            string discoveryText = File.ReadAllText(discoveryPath, Encoding.UTF8);
            JObject discovery = JObject.Parse(discoveryText);
            Assert.AreEqual(_port, discovery.Value<int>("port"));
            Assert.AreEqual(Process.GetCurrentProcess().Id, discovery.Value<int>("pid"));
            Assert.IsNull(discovery["token"]);
            Assert.IsNull(discovery["settings"]);
            Assert.IsFalse(discoveryText.Contains(_token), "Discovery file must not contain the token");
            StringAssert.Contains("/mcp", discovery["endpoints"].Value<string>("streamableHttp"));
            StringAssert.Contains("/sse", discovery["endpoints"].Value<string>("sse"));

            int repeated = _host.Start();
            Assert.AreEqual(_port, repeated);

            JObject status = _host.BuildStatusJson();
            Assert.IsTrue(status.Value<bool>("running"));
            Assert.AreEqual(_port, status.Value<int>("port"));
            Assert.AreEqual(Process.GetCurrentProcess().Id, status.Value<int>("pid"));
            Assert.IsFalse(string.IsNullOrEmpty(status.Value<string>("unityVersion")));
            Assert.IsFalse(string.IsNullOrEmpty(status.Value<string>("runtime")));
            Assert.IsTrue(status.Value<int>("toolCount") >= 40);
            StringAssert.Contains(McpProtocol.LatestVersion, status["protocolVersions"].ToString());
            Assert.IsTrue(status.Value<bool>("requireApproval") == false);
            Assert.AreEqual(discoveryPath, status.Value<string>("discoveryFile"));
            Assert.AreEqual("running", status.Value<string>("state"));
            Assert.IsTrue(status.Value<bool>("acceptingRequests"));
            Assert.IsFalse(status.Value<bool>("compiling"));
            Assert.IsFalse(status.Value<bool>("stopping"));

            int oldPort = _port;
            _host.Stop();
            Assert.IsFalse(_host.IsRunning);
            Assert.IsFalse(File.Exists(discoveryPath), "Discovery file should be deleted on stop");

            Assert.DoesNotThrow(delegate { _host.Stop(); });

            var listener = new TcpListener(IPAddress.Loopback, oldPort);
            try
            {
                listener.Start();
            }
            finally
            {
                listener.Stop();
            }

            int newPort = _host.Start(0);
            Assert.Greater(newPort, 0);
            Assert.IsTrue(_host.IsRunning);
            Assert.IsTrue(File.Exists(discoveryPath));
            _host.Stop();
            Assert.IsFalse(_host.IsRunning);
        }
    }
}
