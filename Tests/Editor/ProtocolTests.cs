using System;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcp.Editor.Tests
{
    public class ProtocolTests
    {
        private McpServerHost _host;
        private JsonRpcDispatcher _dispatcher;

        [SetUp]
        public void SetUp()
        {
            _host = TestHost.Host;
            _host.Sessions.RequireApproval = false;
            _host.Sessions.Clear();
            _dispatcher = new JsonRpcDispatcher(_host);
        }

        [TearDown]
        public void TearDown()
        {
            _host.Sessions.RequireApproval = false;
            _host.Sessions.Clear();
        }

        private McpSession NewSession(string version = null, bool legacy = false)
        {
            return _host.Sessions.Create(version ?? McpProtocol.LatestVersion, "unit-test", "UnitTestClient", "1.0", legacy);
        }

        private static JObject Request(string method, JToken id = null, JObject parameters = null)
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
            return message;
        }

        [Test]
        public void Protocol_NegotiatesSupportedVersionsAndFallsBack()
        {
            Assert.AreEqual("2025-11-25", McpProtocol.LatestVersion);
            Assert.AreEqual("2025-11-25", McpProtocol.Negotiate("2025-11-25"));
            Assert.AreEqual("2025-06-18", McpProtocol.Negotiate("2025-06-18"));
            Assert.AreEqual("2025-03-26", McpProtocol.Negotiate("2025-03-26"));
            Assert.AreEqual("2025-11-25", McpProtocol.Negotiate("2099-01-01"));
            Assert.AreEqual("2025-11-25", McpProtocol.Negotiate(null));
            Assert.IsTrue(McpProtocol.IsSupported("2025-06-18"));
            Assert.IsFalse(McpProtocol.IsSupported("2024-11-05"));
            Assert.IsTrue(McpProtocol.IsBatchAllowed("2025-03-26"));
            Assert.IsFalse(McpProtocol.IsBatchAllowed("2025-06-18"));
            Assert.IsFalse(McpProtocol.IsBatchAllowed("2025-11-25"));
            Assert.IsFalse(McpProtocol.IsBatchAllowed(null));
            Assert.IsTrue(McpProtocol.SupportsStructuredContent("2025-06-18"));
            Assert.IsTrue(McpProtocol.SupportsStructuredContent("2025-11-25"));
            Assert.IsFalse(McpProtocol.SupportsStructuredContent("2025-03-26"));
            Assert.IsTrue(McpProtocol.IsValidJsonRpcId(JValue.CreateNull()));
            Assert.IsTrue(McpProtocol.IsValidJsonRpcId(new JValue("abc")));
            Assert.IsTrue(McpProtocol.IsValidJsonRpcId(new JValue(7)));
            Assert.IsFalse(McpProtocol.IsValidJsonRpcId(new JObject()));
            Assert.IsFalse(McpProtocol.IsValidJsonRpcId(new JArray()));
            Assert.IsFalse(McpProtocol.IsValidJsonRpcId(new JValue(true)));
        }

        [Test]
        public void JsonParsing_RejectsDepthOver64TrailingContentAndMalformedJson()
        {
            JToken token;
            string error;

            Assert.IsTrue(McpProtocol.TryParseJson("{\"a\":1}", out token, out error), error);
            Assert.AreEqual(1, token.Value<int>("a"));

            Assert.IsFalse(McpProtocol.TryParseJson("", out token, out error));
            Assert.AreEqual("Empty body", error);

            Assert.IsFalse(McpProtocol.TryParseJson("{", out token, out error));

            Assert.IsFalse(McpProtocol.TryParseJson("{\"a\":1}{\"b\":2}", out token, out error));
            StringAssert.Contains("trailing", error.ToLowerInvariant());

            string deep = "{\"a\":" + new string('[', 70) + new string(']', 70) + "}";
            Assert.IsFalse(McpProtocol.TryParseJson(deep, out token, out error));

            string atLimit = "{\"a\":" + new string('[', 60) + new string(']', 60) + "}";
            Assert.IsTrue(McpProtocol.TryParseJson(atLimit, out token, out error), error);

            Assert.IsTrue(McpProtocol.TryParseJson("{\"when\":\"2020-01-01T00:00:00Z\"}", out token, out error), error);
            Assert.AreEqual(JTokenType.String, token["when"].Type);
        }

        [Test]
        public void Dispatcher_RejectsInvalidRequestsAndUnknownMethods()
        {
            McpSession session = NewSession();

            JObject response = _dispatcher.ProcessMessage(new JObject { ["jsonrpc"] = "1.0", ["id"] = 1, ["method"] = "ping" }, session, null);
            Assert.AreEqual(-32600, response["error"].Value<int>("code"));

            response = _dispatcher.ProcessMessage(new JObject { ["jsonrpc"] = "2.0", ["id"] = new JObject(), ["method"] = "ping" }, session, null);
            Assert.AreEqual(-32600, response["error"].Value<int>("code"));
            StringAssert.Contains("invalid id", response["error"].Value<string>("message"));

            response = _dispatcher.ProcessMessage(new JObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = 5 }, session, null);
            Assert.AreEqual(-32600, response["error"].Value<int>("code"));

            response = _dispatcher.ProcessMessage(Request("no/such/method", 3), session, null);
            Assert.AreEqual(-32601, response["error"].Value<int>("code"));
            StringAssert.Contains("no/such/method", response["error"].Value<string>("message"));

            response = _dispatcher.ProcessMessage(null, session, null);
            Assert.AreEqual(-32600, response["error"].Value<int>("code"));

            Assert.IsNull(_dispatcher.ProcessMessage(Request("notifications/initialized"), session, null));
            Assert.IsTrue(session.Initialized);
            Assert.IsNull(_dispatcher.ProcessMessage(Request("notifications/anything"), session, null));
        }

        [Test]
        public void Dispatcher_InitializeNegotiatesAndRecordsClientInfo()
        {
            McpSession session = NewSession("2025-06-18");
            JObject response = _dispatcher.ProcessMessage(Request("initialize", 1, new JObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["clientInfo"] = new JObject { ["name"] = "TestClient", ["version"] = "2.3" },
                ["capabilities"] = new JObject()
            }), session, null);

            Assert.IsNull(response["error"]);
            JObject result = (JObject)response["result"];
            Assert.AreEqual("2025-06-18", result.Value<string>("protocolVersion"));
            Assert.AreEqual("UnityMcp", result["serverInfo"].Value<string>("name"));
            Assert.AreEqual(McpCompat.PackageVersion, result["serverInfo"].Value<string>("version"));
            Assert.IsTrue(result["capabilities"]["tools"].Value<bool>("listChanged"));
            Assert.IsNotNull(result["capabilities"]["resources"]);
            Assert.IsNotNull(result["capabilities"]["prompts"]);
            Assert.IsNotNull(result["capabilities"]["logging"]);
            Assert.IsFalse(string.IsNullOrEmpty(result.Value<string>("instructions")));
            Assert.AreEqual("TestClient", session.ClientName);
            Assert.AreEqual("2.3", session.ClientVersion);
            Assert.IsTrue(session.Initialized);

            McpSession unknown = NewSession();
            JObject unknownResponse = _dispatcher.ProcessMessage(Request("initialize", 2, new JObject
            {
                ["protocolVersion"] = "1999-01-01"
            }), unknown, null);
            Assert.AreEqual(McpProtocol.LatestVersion, unknownResponse["result"].Value<string>("protocolVersion"));

            JObject ephemeralResponse = _dispatcher.ProcessMessage(Request("initialize", 3, new JObject
            {
                ["protocolVersion"] = "2025-03-26"
            }), null, null);
            Assert.AreEqual("2025-03-26", ephemeralResponse["result"].Value<string>("protocolVersion"));
        }

        [Test]
        public void Dispatcher_PingAndToolsListExposeTools()
        {
            McpSession session = NewSession();
            JObject ping = _dispatcher.ProcessMessage(Request("ping", 1), session, null);
            Assert.IsNull(ping["error"]);
            Assert.AreEqual(0, ((JObject)ping["result"]).Count);

            JObject list = _dispatcher.ProcessMessage(Request("tools/list", 2), session, null);
            JArray tools = (JArray)list["result"]["tools"];
            Assert.IsTrue(tools.Count >= 40, "Expected at least 40 tools, got " + tools.Count);
            bool foundEditor = false;
            bool foundProBuilder = false;
            foreach (JToken tool in tools)
            {
                string name = tool.Value<string>("name");
                if (name == "manage_editor")
                {
                    foundEditor = true;
                    Assert.IsNotNull(tool["inputSchema"]);
                    Assert.IsFalse(string.IsNullOrEmpty(tool.Value<string>("description")));
                }
                if (name == "manage_probuilder")
                {
                    foundProBuilder = true;
                }
            }
            Assert.IsTrue(foundEditor);
            Assert.IsFalse(foundProBuilder, "manage_probuilder should be hidden when com.unity.probuilder is not installed");

            Assert.AreEqual("tools/list", session.LastMethod);

            JObject call = _dispatcher.ProcessMessage(Request("tools/call", 3, new JObject
            {
                ["name"] = "manage_editor",
                ["arguments"] = new JObject { ["action"] = "get_version" }
            }), session, null);
            Assert.AreEqual("tools/call:manage_editor", session.LastMethod);
            Assert.IsNull(call["error"]);
        }

        [Test]
        public void Dispatcher_ToolsCallWrapsEnvelopeAndStructuredContentByProtocol()
        {
            McpSession modern = NewSession("2025-06-18");
            JObject call = _dispatcher.ProcessMessage(Request("tools/call", "req-1", new JObject
            {
                ["name"] = "manage_editor",
                ["arguments"] = new JObject { ["action"] = "get_version" }
            }), modern, null);
            JObject result = (JObject)call["result"];
            Assert.IsFalse(result.Value<bool>("isError"));
            Assert.IsNotNull(result["structuredContent"]);
            Assert.IsTrue(result["structuredContent"].Value<bool>("success"));
            string text = result["content"][0].Value<string>("text");
            JObject parsed = JObject.Parse(text);
            Assert.IsTrue(parsed.Value<bool>("success"));

            McpSession old = NewSession("2025-03-26");
            JObject oldCall = _dispatcher.ProcessMessage(Request("tools/call", 2, new JObject
            {
                ["name"] = "manage_editor",
                ["arguments"] = new JObject { ["action"] = "get_version" }
            }), old, null);
            Assert.IsNull(oldCall["result"]["structuredContent"]);

            JObject missing = _dispatcher.ProcessMessage(Request("tools/call", 3, new JObject()), modern, null);
            Assert.AreEqual(-32602, missing["error"].Value<int>("code"));

            JObject badArgs = _dispatcher.ProcessMessage(Request("tools/call", 4, new JObject
            {
                ["name"] = "manage_editor",
                ["arguments"] = new JArray()
            }), modern, null);
            Assert.AreEqual(-32602, badArgs["error"].Value<int>("code"));

            JObject unknownTool = _dispatcher.ProcessMessage(Request("tools/call", 5, new JObject
            {
                ["name"] = "does_not_exist",
                ["arguments"] = new JObject()
            }), modern, null);
            Assert.IsNull(unknownTool["error"]);
            Assert.IsTrue(unknownTool["result"].Value<bool>("isError"));
            JObject envelope = JObject.Parse(unknownTool["result"]["content"][0].Value<string>("text"));
            Assert.AreEqual("tool_not_found", envelope.Value<string>("code"));
        }

        [Test]
        public void Dispatcher_ProgressTokenProducesNotificationAndMeta()
        {
            McpSession session = NewSession("2025-06-18");
            JArray notifications = new JArray();
            var host = TestHost.Host;
            string toolName = "test_progress_tool";
            host.Registry.UnregisterCustom(toolName);
            host.Registry.RegisterCustom(toolName, "progress test", null, null, delegate(JObject args, McpToolContext ctx)
            {
                if (ctx.ProgressSink != null)
                {
                    ctx.ProgressSink(0.5, 1.0, "half");
                }
                return ToolResult.Success("ok", new JObject { ["done"] = true });
            });
            try
            {
                JObject call = _dispatcher.ProcessMessage(Request("tools/call", "p1", new JObject
                {
                    ["name"] = toolName,
                    ["arguments"] = new JObject(),
                    ["_meta"] = new JObject { ["progressToken"] = "tok-1" }
                }), session, delegate(JObject notification) { notifications.Add(notification); });
                Assert.IsNull(call["error"]);
                Assert.AreEqual("tok-1", call["result"]["_meta"].Value<string>("progressToken"));
                Assert.AreEqual(1, notifications.Count);
                Assert.AreEqual("notifications/progress", notifications[0].Value<string>("method"));
                Assert.AreEqual("tok-1", notifications[0]["params"].Value<string>("progressToken"));
                Assert.AreEqual(0.5, notifications[0]["params"].Value<double>("progress"));
                Assert.AreEqual("half", notifications[0]["params"].Value<string>("message"));
            }
            finally
            {
                host.Registry.UnregisterCustom(toolName);
            }
        }

        [Test]
        public void Dispatcher_ResourcesAndPromptsListAndRead()
        {
            McpSession session = NewSession();

            JObject resources = _dispatcher.ProcessMessage(Request("resources/list", 1), session, null);
            JArray resourceList = (JArray)resources["result"]["resources"];
            Assert.AreEqual(6, resourceList.Count);

            JObject templates = _dispatcher.ProcessMessage(Request("resources/templates/list", 2), session, null);
            Assert.AreEqual(2, ((JArray)templates["result"]["resourceTemplates"]).Count);

            JObject readInfo = _dispatcher.ProcessMessage(Request("resources/read", 3, new JObject { ["uri"] = McpResources.ProjectInfoUri }), session, null);
            Assert.IsNull(readInfo["error"]);
            JObject info = JObject.Parse(readInfo["result"]["contents"][0].Value<string>("text"));
            Assert.AreEqual(Path.GetFileName(TestHost.ProjectRoot), info.Value<string>("projectName"));
            Assert.AreEqual(Application.unityVersion, info.Value<string>("unityVersion"));

            JObject statusRead = _dispatcher.ProcessMessage(Request("resources/read", 4, new JObject { ["uri"] = McpResources.ProjectStatusUri }), session, null);
            Assert.IsNull(statusRead["error"]);

            JObject unknown = _dispatcher.ProcessMessage(Request("resources/read", 5, new JObject { ["uri"] = "unity://does/not-exist" }), session, null);
            Assert.AreEqual(-32002, unknown["error"].Value<int>("code"));

            JObject missingUri = _dispatcher.ProcessMessage(Request("resources/read", 6, new JObject()), session, null);
            Assert.AreEqual(-32602, missingUri["error"].Value<int>("code"));

            JObject prompts = _dispatcher.ProcessMessage(Request("prompts/list", 7), session, null);
            JArray promptList = (JArray)prompts["result"]["prompts"];
            Assert.AreEqual(5, promptList.Count);

            JObject promptMissingArg = _dispatcher.ProcessMessage(Request("prompts/get", 8, new JObject
            {
                ["name"] = "create_script",
                ["arguments"] = new JObject()
            }), session, null);
            Assert.AreEqual(-32602, promptMissingArg["error"].Value<int>("code"));

            JObject promptOk = _dispatcher.ProcessMessage(Request("prompts/get", 9, new JObject
            {
                ["name"] = "create_script",
                ["arguments"] = new JObject { ["path"] = "Assets/Test.cs" }
            }), session, null);
            Assert.IsNull(promptOk["error"]);
            Assert.AreEqual(1, ((JArray)promptOk["result"]["messages"]).Count);
            StringAssert.Contains("Assets/Test.cs", promptOk["result"]["messages"][0]["content"].Value<string>("text"));

            JObject unknownPrompt = _dispatcher.ProcessMessage(Request("prompts/get", 10, new JObject
            {
                ["name"] = "missing_prompt"
            }), session, null);
            Assert.AreEqual(-32602, unknownPrompt["error"].Value<int>("code"));
        }

        [Test]
        public void Dispatcher_LoggingSetLevelValidatesLevel()
        {
            McpSession session = NewSession();
            JObject ok = _dispatcher.ProcessMessage(Request("logging/setLevel", 1, new JObject { ["level"] = "warning" }), session, null);
            Assert.IsNull(ok["error"]);
            JObject upper = _dispatcher.ProcessMessage(Request("logging/setLevel", 2, new JObject { ["level"] = "EMERGENCY" }), session, null);
            Assert.IsNull(upper["error"]);
            JObject bad = _dispatcher.ProcessMessage(Request("logging/setLevel", 3, new JObject { ["level"] = "verbose" }), session, null);
            Assert.AreEqual(-32602, bad["error"].Value<int>("code"));
            JObject missing = _dispatcher.ProcessMessage(Request("logging/setLevel", 4, new JObject()), session, null);
            Assert.AreEqual(-32602, missing["error"].Value<int>("code"));
        }

        [Test]
        public void Dispatcher_CancelledNotificationCancelsRegisteredRequest()
        {
            McpSession session = NewSession();
            var cts = new CancellationTokenSource();
            _host.Sessions.RegisterRequest(session, "42", cts);
            JObject result = _dispatcher.ProcessMessage(Request("notifications/cancelled", null, new JObject
            {
                ["requestId"] = 42,
                ["reason"] = "unit test"
            }), session, null);
            Assert.IsNull(result);
            Assert.IsTrue(cts.IsCancellationRequested);
            Assert.IsFalse(session.ActiveRequests.ContainsKey("42"));
            cts.Dispose();

            JObject again = _dispatcher.ProcessMessage(Request("notifications/cancelled", null, new JObject
            {
                ["requestId"] = "missing"
            }), session, null);
            Assert.IsNull(again);
        }

        [Test]
        public void Dispatcher_BatchProcessesElementsAndReportsInvalidEntries()
        {
            McpSession session = NewSession("2025-03-26");
            JArray batch = JArray.Parse("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},42,{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"unknown/x\"}]");
            JArray responses = _dispatcher.ProcessBatch(batch, session, null);
            Assert.AreEqual(3, responses.Count);
            Assert.AreEqual(1, responses[0]["id"].Value<int>());
            Assert.AreEqual(-32600, responses[1]["error"].Value<int>("code"));
            Assert.AreEqual(2, responses[2]["id"].Value<int>());
            Assert.AreEqual(-32601, responses[2]["error"].Value<int>("code"));
        }

        [Test]
        public void Dispatcher_ApprovalGateAllowsPingAndBlockOthersUntilApproved()
        {
            _host.Sessions.RequireApproval = true;
            McpSession session = NewSession();
            Assert.IsFalse(session.Approved);

            JObject ping = _dispatcher.ProcessMessage(Request("ping", 1), session, null);
            Assert.IsNull(ping["error"]);

            JObject blocked = _dispatcher.ProcessMessage(Request("tools/list", 2), session, null);
            Assert.AreEqual(-32002, blocked["error"].Value<int>("code"));
            Assert.AreEqual("pending_approval", blocked["error"]["data"].Value<string>("state"));
            Assert.AreEqual(session.Id, blocked["error"]["data"].Value<string>("sessionId"));

            JObject init = _dispatcher.ProcessMessage(Request("initialize", 3, new JObject()), session, null);
            Assert.IsNull(init["error"]);

            Assert.IsTrue(_host.Sessions.Approve(session.Id));
            JObject allowed = _dispatcher.ProcessMessage(Request("tools/list", 4), session, null);
            Assert.IsNull(allowed["error"]);

            McpSession second = NewSession();
            Assert.IsTrue(_host.Sessions.Deny(second.Id));
            Assert.IsNull(_host.Sessions.Get(second.Id));
        }

        [Test]
        public void SessionJson_ExposesExpectedFields()
        {
            McpSession session = NewSession("2025-06-18");
            _dispatcher.ProcessMessage(Request("initialize", 1, new JObject { ["clientInfo"] = new JObject { ["name"] = "JsonClient" } }), session, null);
            JObject json = session.ToJson();
            Assert.AreEqual(session.Id, json.Value<string>("session_id"));
            Assert.AreEqual("streamable-http", json.Value<string>("transport"));
            Assert.AreEqual("JsonClient", json.Value<string>("clientName"));
            Assert.AreEqual("initialize", json.Value<string>("lastMethod"));
            Assert.IsTrue(json.Value<bool>("initialized"));
        }
    }
}
