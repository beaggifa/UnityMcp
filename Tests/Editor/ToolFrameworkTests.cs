using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace UnityMcp.Editor.Tests
{
    public class ToolFrameworkTests
    {
        private McpServerHost _host;
        private ToolRegistry _registry;

        [SetUp]
        public void SetUp()
        {
            _host = TestHost.Host;
            _registry = _host.Registry;
            _registry.UnregisterCustom("unit_test_custom_tool");
            _registry.UnregisterCustom("unit_test_throwing_tool");
            _registry.UnregisterCustom("unit_test_thread_tool");
        }

        [TearDown]
        public void TearDown()
        {
            _registry = TestHost.Host.Registry;
            _registry.UnregisterCustom("unit_test_custom_tool");
            _registry.UnregisterCustom("unit_test_throwing_tool");
            _registry.UnregisterCustom("unit_test_thread_tool");
            EnableGroup("vfx");
            EnableGroup("probuilder");
            _registry.SetToolEnabled("manage_vfx", true);
            _registry.SetToolEnabled("manage_editor", true);
        }

        private void EnableGroup(string group)
        {
            if (Array.IndexOf(_registry.GetGroups(), group) >= 0 && !_registry.Settings.IsGroupEnabled(group))
            {
                _registry.SetGroupEnabled(group, true);
            }
        }

        [Test]
        public void BuiltinTools_AreScannedWithExpectedGroupsAndSchemas()
        {
            List<ToolDescriptor> all = _registry.All().ToList();
            Assert.IsTrue(all.Count >= 40, "Builtin tool count: " + all.Count);
            string[] expectedGroups = { "core", "scripting_ext", "animation", "ui", "vfx", "profiling", "testing", "probuilder", "docs", "asset_gen", "engineering", "render" };
            string[] actualGroups = _registry.GetGroups();
            foreach (string group in expectedGroups)
            {
                CollectionAssert.Contains(actualGroups, group);
            }
            foreach (ToolDescriptor descriptor in all)
            {
                Assert.IsFalse(string.IsNullOrEmpty(descriptor.Name));
                Assert.IsNotNull(descriptor.InputSchema, descriptor.Name + " has no schema");
                Assert.AreEqual(JTokenType.Object, descriptor.InputSchema.Type);
                Assert.IsTrue(descriptor.AssemblyName == "UnityMcp.Editor" || descriptor.AssemblyName == "UnityMcp.Editor.Testing", descriptor.Name + " assembly: " + descriptor.AssemblyName);
                Assert.IsFalse(descriptor.IsCustom);
                Assert.Greater(descriptor.TimeoutSeconds, 0);
            }

            ToolDescriptor editor;
            Assert.IsTrue(_registry.TryGet("manage_editor", out editor));
            CollectionAssert.Contains(editor.GetActions(), "get_state");
            CollectionAssert.Contains(editor.GetActions(), "get_version");

            ToolDescriptor tests;
            Assert.IsTrue(_registry.TryGet("run_tests", out tests));
            CollectionAssert.Contains(tests.GetActions(), "run");
            Assert.Greater(tests.TimeoutSeconds, 0);

            ToolDescriptor proBuilder;
            Assert.IsTrue(_registry.TryGet("manage_probuilder", out proBuilder));
            ToolAvailability availability = proBuilder.GetAvailability();
            Assert.IsFalse(availability.Available);
            StringAssert.Contains("com.unity.probuilder", availability.Reason);

            JObject list = TestHost.Invoke("manage_tools", new JObject { ["action"] = "list" });
            Assert.IsTrue(TestHost.IsOk(list));
            JObject data = TestHost.Data(list);
            Assert.AreEqual(all.Count, data.Value<int>("count"));
            Assert.IsTrue(data.Value<int>("exposedCount") < data.Value<int>("count"), "Unavailable manage_probuilder should not be exposed");
            JObject editorEntry = ((JArray)data["tools"]).First(t => t.Value<string>("name") == "manage_editor") as JObject;
            Assert.AreEqual("UnityMcp.Editor", editorEntry.Value<string>("sourceAssembly"));
            Assert.IsFalse(editorEntry.Value<bool>("isCustom"));
            CollectionAssert.Contains(editorEntry["actions"].Select(t => t.Value<string>()).ToList(), "get_state");

            JObject groups = TestHost.Invoke("manage_tools", new JObject { ["action"] = "list_groups" });
            Assert.IsTrue(TestHost.IsOk(groups));
            JObject coreGroup = ((JArray)TestHost.Data(groups)["groups"]).First(g => g.Value<string>("name") == "core") as JObject;
            Assert.IsTrue(coreGroup.Value<bool>("protected"));
            Assert.IsTrue(coreGroup.Value<bool>("enabled"));
            Assert.Greater(coreGroup.Value<int>("toolCount"), 15);
        }

        [Test]
        public void GroupAndToolToggling_HidesToolsAndNotifiesChanged()
        {
            int changed = 0;
            Action handler = delegate { changed++; };
            _registry.Changed += handler;
            try
            {
                Assert.Throws<InvalidOperationException>(delegate { _registry.SetGroupEnabled("core", false); });
                Assert.Throws<ArgumentException>(delegate { _registry.SetGroupEnabled("", false); });

                _registry.SetGroupEnabled("vfx", false);
                Assert.Greater(changed, 0);
                Assert.IsFalse(_registry.IsEnabled(GetDescriptor("manage_vfx")));
                Assert.IsFalse(_registry.IsEnabled(GetDescriptor("manage_shader")));
                Assert.IsFalse(_registry.GetExposedTools().Any(t => t.Name == "manage_vfx"));

                JObject env = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "capabilities" });
                Assert.IsFalse(TestHost.IsOk(env));
                Assert.AreEqual("tool_disabled", TestHost.Code(env));

                JObject disabledGroup = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable_group", ["group"] = "vfx" });
                Assert.IsTrue(TestHost.IsOk(disabledGroup));

                JObject unknownGroup = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable_group", ["group"] = "no_such_group" });
                Assert.AreEqual("not_found", TestHost.Code(unknownGroup));

                JObject protectedGroup = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable_group", ["group"] = "core" });
                Assert.AreEqual("protected_group", TestHost.Code(protectedGroup));

                JObject enableGroup = TestHost.Invoke("manage_tools", new JObject { ["action"] = "enable_group", ["group"] = "vfx" });
                Assert.IsTrue(TestHost.IsOk(enableGroup));
                Assert.IsTrue(_registry.IsEnabled(GetDescriptor("manage_vfx")));

                JObject disableTool = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable", ["name"] = "manage_editor" });
                Assert.IsTrue(TestHost.IsOk(disableTool));
                Assert.IsFalse(_registry.IsEnabled(GetDescriptor("manage_editor")));
                JObject disabledEnv = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_version" });
                Assert.AreEqual("tool_disabled", TestHost.Code(disabledEnv));
                JObject enableTool = TestHost.Invoke("manage_tools", new JObject { ["action"] = "enable", ["name"] = "manage_editor" });
                Assert.IsTrue(TestHost.IsOk(enableTool));
                Assert.IsTrue(_registry.IsEnabled(GetDescriptor("manage_editor")));

                JObject unknownTool = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable", ["name"] = "no_such_tool" });
                Assert.AreEqual("tool_not_found", TestHost.Code(unknownTool));

                JObject unknownAction = TestHost.Invoke("manage_tools", new JObject { ["action"] = "bogus" });
                Assert.AreEqual("invalid_action", TestHost.Code(unknownAction));
            }
            finally
            {
                _registry.Changed -= handler;
                EnableGroup("vfx");
                _registry.SetToolEnabled("manage_editor", true);
            }
        }

        private ToolDescriptor GetDescriptor(string name)
        {
            ToolDescriptor descriptor;
            Assert.IsTrue(_registry.TryGet(name, out descriptor));
            return descriptor;
        }

        [Test]
        public void CustomTools_RegisterExecuteAndUnregister()
        {
            int changed = 0;
            Action handler = delegate { changed++; };
            _registry.Changed += handler;
            try
            {
                Assert.Throws<ArgumentException>(delegate { _registry.RegisterCustom("", "x", null, null, delegate(JObject a, McpToolContext c) { return ToolResult.Success("ok", null); }); });
                Assert.Throws<ArgumentException>(delegate { _registry.RegisterCustom("unit_test_custom_tool", "x", null, null, null); });
                Assert.Throws<InvalidOperationException>(delegate
                {
                    _registry.RegisterCustom("manage_editor", "x", null, null, delegate(JObject a, McpToolContext c) { return ToolResult.Success("ok", null); });
                });

                int before = changed;
                JObject schema = ToolSchemaBuilder.Require(ToolSchemaBuilder.ObjectSchema("custom", ToolSchemaBuilder.Prop("value", ToolSchemaBuilder.String("value"))), "value");
                _registry.RegisterCustom("unit_test_custom_tool", "Unit test custom tool", new[] { "custom" }, schema, delegate(JObject args, McpToolContext ctx)
                {
                    return ToolResult.Success("custom ok", new JObject
                    {
                        ["value"] = ToolArgs.GetString(args, "value", null),
                        ["sessionId"] = ctx != null ? ctx.SessionId : null,
                        ["protocol"] = ctx != null ? ctx.ProtocolVersion : null
                    });
                });
                Assert.AreEqual(before + 1, changed);

                ToolDescriptor descriptor = GetDescriptor("unit_test_custom_tool");
                Assert.IsTrue(descriptor.IsCustom);
                Assert.AreEqual("custom", descriptor.AssemblyName);
                Assert.AreEqual("custom", descriptor.Source);
                Assert.IsTrue(_registry.GetExposedTools().Any(t => t.Name == "unit_test_custom_tool"));
                Assert.IsTrue(_registry.CustomTools().Any(t => t.Name == "unit_test_custom_tool"));

                JObject env = TestHost.Invoke("unit_test_custom_tool", new JObject { ["value"] = "abc" }, "sess-1", "2025-06-18");
                Assert.IsTrue(TestHost.IsOk(env));
                Assert.AreEqual("abc", TestHost.Data(env).Value<string>("value"));
                Assert.AreEqual("sess-1", TestHost.Data(env).Value<string>("sessionId"));
                Assert.AreEqual("2025-06-18", TestHost.Data(env).Value<string>("protocol"));

                JObject viaBridge = TestHost.Invoke("execute_custom_tool", new JObject
                {
                    ["name"] = "unit_test_custom_tool",
                    ["arguments"] = new JObject { ["value"] = "bridged" }
                });
                Assert.IsTrue(TestHost.IsOk(viaBridge));
                Assert.AreEqual("bridged", TestHost.Data(viaBridge).Value<string>("value"));

                JObject viaBuiltin = TestHost.Invoke("execute_custom_tool", new JObject { ["name"] = "manage_editor" });
                Assert.AreEqual("invalid_operation", TestHost.Code(viaBuiltin));

                JObject missingName = TestHost.Invoke("execute_custom_tool", new JObject());
                Assert.AreEqual("invalid_params", TestHost.Code(missingName));

                JObject customTools = TestHost.Invoke("manage_tools", new JObject { ["action"] = "list", ["group_filter"] = "custom" });
                Assert.IsTrue(TestHost.IsOk(customTools));
                JObject customEntry = ((JArray)TestHost.Data(customTools)["tools"]).First(t => t.Value<string>("name") == "unit_test_custom_tool") as JObject;
                Assert.IsTrue(customEntry.Value<bool>("isCustom"));
                Assert.AreEqual("custom", customEntry.Value<string>("sourceAssembly"));

                Assert.Throws<InvalidOperationException>(delegate { _registry.SetToolEnabled("unit_test_custom_tool", false); });

                JObject disabledCustom = TestHost.Invoke("manage_tools", new JObject { ["action"] = "disable", ["name"] = "unit_test_custom_tool" });
                Assert.AreEqual("invalid_operation", TestHost.Code(disabledCustom));

                int afterRegister = changed;
                Assert.IsTrue(_registry.UnregisterCustom("unit_test_custom_tool"));
                Assert.AreEqual(afterRegister + 1, changed);
                Assert.IsFalse(_registry.UnregisterCustom("unit_test_custom_tool"));
                Assert.IsFalse(_registry.TryGet("unit_test_custom_tool", out descriptor));

                JObject gone = TestHost.Invoke("unit_test_custom_tool", new JObject());
                Assert.AreEqual("tool_not_found", TestHost.Code(gone));
            }
            finally
            {
                _registry.Changed -= handler;
                _registry.UnregisterCustom("unit_test_custom_tool");
            }
        }

        [Test]
        public void Invoker_HandlesMissingDisabledExceptionAndNullResults()
        {
            JObject missing = TestHost.Invoke("definitely_not_a_tool", new JObject());
            Assert.IsFalse(TestHost.IsOk(missing));
            Assert.AreEqual("tool_not_found", TestHost.Code(missing));
            Assert.AreEqual("definitely_not_a_tool", TestHost.Data(missing).Value<string>("tool"));

            _registry.RegisterCustom("unit_test_throwing_tool", "throws", null, null, delegate
            {
                throw new InvalidOperationException("boom from tool");
            });
            try
            {
                JObject thrown = TestHost.Invoke("unit_test_throwing_tool", new JObject());
                Assert.IsFalse(TestHost.IsOk(thrown));
                Assert.AreEqual("exception", TestHost.Code(thrown));
                StringAssert.Contains("boom from tool", thrown.Value<string>("message"));
                StringAssert.Contains("InvalidOperationException", TestHost.Data(thrown).Value<string>("exception"));
                Assert.IsFalse(string.IsNullOrEmpty(TestHost.Data(thrown).Value<string>("detail")));
            }
            finally
            {
                _registry.UnregisterCustom("unit_test_throwing_tool");
            }

            _registry.RegisterCustom("unit_test_custom_tool", "null", null, null, delegate { return null; });
            try
            {
                JObject nullResult = TestHost.Invoke("unit_test_custom_tool", new JObject());
                Assert.IsFalse(TestHost.IsOk(nullResult));
            }
            finally
            {
                _registry.UnregisterCustom("unit_test_custom_tool");
            }

            JObject normalized = ToolInvoker.NormalizeEnvelope(new JObject { ["success"] = true });
            Assert.AreEqual("", normalized.Value<string>("message"));
            Assert.AreEqual(JTokenType.Null, normalized["data"].Type);

            JObject normalizedError = ToolInvoker.NormalizeEnvelope(null);
            Assert.IsFalse(normalizedError.Value<bool>("success"));
            Assert.IsFalse(string.IsNullOrEmpty(normalizedError.Value<string>("message")));

            JObject fake = ToolInvoker.NormalizeEnvelope(new JObject { ["data"] = 5, ["code"] = 123 });
            Assert.IsTrue(fake.Value<bool>("success"));
            Assert.AreEqual("", fake.Value<string>("message"));
        }

        [Test]
        public void Invoker_RunsToolsOnMainThreadWhenCalledFromBackgroundThread()
        {
            int mainThreadId = Thread.CurrentThread.ManagedThreadId;
            int capturedThreadId = -1;
            _registry.RegisterCustom("unit_test_thread_tool", "thread check", null, null, delegate
            {
                capturedThreadId = Thread.CurrentThread.ManagedThreadId;
                return ToolResult.Success("ran", new JObject { ["thread"] = capturedThreadId });
            });
            try
            {
                McpServerHost host = _host;
                Task<JObject> task = Task.Run(delegate
                {
                    var ctx = new McpToolContext
                    {
                        Host = host,
                        SessionId = "bg",
                        ProtocolVersion = McpProtocol.LatestVersion,
                        RequestId = "bg-1"
                    };
                    return host.Invoker.Invoke("unit_test_thread_tool", new JObject(), ctx);
                });
                JObject envelope = TestHost.WaitWithPump(task, 10000);
                Assert.IsTrue(TestHost.IsOk(envelope));
                Assert.AreEqual(mainThreadId, capturedThreadId);
                Assert.AreEqual(mainThreadId, TestHost.Data(envelope).Value<int>("thread"));
            }
            finally
            {
                _registry.UnregisterCustom("unit_test_thread_tool");
            }
        }

        [Test]
        public void BatchExecute_AggregatesResultsAndReportsPartialFailures()
        {
            JObject ok = TestHost.Invoke("batch_execute", new JObject
            {
                ["calls"] = new JArray
                {
                    new JObject { ["tool"] = "manage_editor", ["arguments"] = new JObject { ["action"] = "get_version" } },
                    new JObject { ["tool"] = "manage_editor", ["args"] = new JObject { ["action"] = "get_state" } }
                }
            });
            Assert.IsTrue(TestHost.IsOk(ok));
            JObject data = TestHost.Data(ok);
            Assert.AreEqual(2, data.Value<int>("total"));
            Assert.AreEqual(2, data.Value<int>("succeeded"));
            Assert.AreEqual(0, data.Value<int>("failed"));
            JArray results = (JArray)data["results"];
            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("manage_editor", results[0].Value<string>("tool"));
            Assert.IsTrue(results[0]["result"].Value<bool>("success"));
            Assert.AreEqual(1, results[1].Value<int>("index"));
            Assert.IsTrue(results[1]["result"].Value<bool>("success"));

            JObject partial = TestHost.Invoke("batch_execute", new JObject
            {
                ["calls"] = new JArray
                {
                    42,
                    new JObject { ["tool"] = "unknown_tool_xyz", ["arguments"] = new JObject() },
                    new JObject { ["tool"] = "" },
                    new JObject { ["tool"] = "batch_execute", ["arguments"] = new JObject() },
                    new JObject { ["tool"] = "manage_editor", ["arguments"] = new JObject { ["action"] = "get_version" } }
                }
            });
            Assert.IsFalse(TestHost.IsOk(partial));
            Assert.AreEqual("partial_failure", TestHost.Code(partial));
            JObject partialData = TestHost.Data(partial);
            Assert.AreEqual(5, partialData.Value<int>("total"));
            Assert.AreEqual(1, partialData.Value<int>("succeeded"));
            Assert.AreEqual(4, partialData.Value<int>("failed"));
            JArray partialResults = (JArray)partialData["results"];
            Assert.AreEqual("invalid_params", partialResults[0]["result"].Value<string>("code"));
            Assert.AreEqual("tool_not_found", partialResults[1]["result"].Value<string>("code"));
            Assert.AreEqual("invalid_params", partialResults[2]["result"].Value<string>("code"));
            Assert.AreEqual("invalid_params", partialResults[3]["result"].Value<string>("code"));
            Assert.IsTrue(partialResults[4]["result"].Value<bool>("success"));

            JObject empty = TestHost.Invoke("batch_execute", new JObject { ["calls"] = new JArray() });
            Assert.AreEqual("invalid_params", TestHost.Code(empty));
            JObject missing = TestHost.Invoke("batch_execute", new JObject());
            Assert.AreEqual("invalid_params", TestHost.Code(missing));

            var tooMany = new JArray();
            for (int i = 0; i < 21; i++)
            {
                tooMany.Add(new JObject { ["tool"] = "manage_editor", ["arguments"] = new JObject { ["action"] = "get_version" } });
            }
            JObject tooManyResult = TestHost.Invoke("batch_execute", new JObject { ["calls"] = tooMany });
            Assert.AreEqual("invalid_params", TestHost.Code(tooManyResult));
        }

        [Test]
        public void DebugRequestContext_ReportsSessionAndServerContext()
        {
            McpSession session = _host.Sessions.Create(McpProtocol.LatestVersion, "unit-test", "DebugClient", "1.0", false);
            try
            {
                var ctx = new McpToolContext
                {
                    Host = _host,
                    SessionId = session.Id,
                    ProtocolVersion = "2025-06-18",
                    RequestId = "req-99"
                };
                JObject envelope = _host.Invoker.Invoke("debug_request_context", new JObject(), ctx);
                Assert.IsTrue(TestHost.IsOk(envelope));
                JObject data = TestHost.Data(envelope);
                Assert.AreEqual(session.Id, data.Value<string>("sessionId"));
                Assert.AreEqual("2025-06-18", data.Value<string>("protocolVersion"));
                Assert.AreEqual("req-99", data.Value<string>("requestId"));
                Assert.IsFalse(data.Value<bool>("hasProgressSink"));
                Assert.AreEqual(session.Id, data["session"].Value<string>("session_id"));
                Assert.IsNotNull(data["server"]);
                Assert.IsFalse(string.IsNullOrEmpty(data["server"].Value<string>("unityVersion")));
            }
            finally
            {
                _host.Sessions.Remove(session.Id);
            }
        }

        [Test]
        public void ToolSchemaBuilder_ProducesExpectedShapes()
        {
            JObject schema = ToolSchemaBuilder.Tool("desc", new[] { "a", "b" },
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("name")),
                ToolSchemaBuilder.Prop("count", ToolSchemaBuilder.Integer("count")),
                ToolSchemaBuilder.Prop("ratio", ToolSchemaBuilder.Number("ratio")),
                ToolSchemaBuilder.Prop("flag", ToolSchemaBuilder.Boolean("flag")),
                ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("mode", "x", "y")),
                ToolSchemaBuilder.Prop("items", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("item"), "items")),
                ToolSchemaBuilder.Prop("any", ToolSchemaBuilder.AnyObject("any")),
                ToolSchemaBuilder.Prop("free", ToolSchemaBuilder.Freeform("free")));
            Assert.AreEqual("object", schema.Value<string>("type"));
            Assert.AreEqual("desc", schema.Value<string>("description"));
            JObject props = (JObject)schema["properties"];
            Assert.AreEqual("string", props["action"].Value<string>("type"));
            CollectionAssert.AreEqual(new[] { "a", "b" }, props["action"]["enum"].Select(t => t.Value<string>()).ToArray());
            CollectionAssert.AreEqual(new[] { "action" }, schema["required"].Select(t => t.Value<string>()).ToArray());
            Assert.AreEqual("integer", props["count"].Value<string>("type"));
            Assert.AreEqual("number", props["ratio"].Value<string>("type"));
            Assert.AreEqual("boolean", props["flag"].Value<string>("type"));
            CollectionAssert.AreEqual(new[] { "x", "y" }, props["mode"]["enum"].Select(t => t.Value<string>()).ToArray());
            Assert.AreEqual("array", props["items"].Value<string>("type"));
            Assert.AreEqual("string", props["items"]["items"].Value<string>("type"));
            Assert.AreEqual("object", props["any"].Value<string>("type"));
            Assert.IsNotNull(props["free"]);

            JObject required = ToolSchemaBuilder.Require(ToolSchemaBuilder.ObjectSchema(null, ToolSchemaBuilder.Prop("z", ToolSchemaBuilder.String("z"))), "z");
            CollectionAssert.AreEqual(new[] { "z" }, required["required"].Select(t => t.Value<string>()).ToArray());

            JObject fromType = ToolSchemaBuilder.FromType(typeof(SampleInput));
            Assert.AreEqual("object", fromType.Value<string>("type"));
            Assert.IsNotNull(fromType["properties"]["text"]);
            Assert.IsNotNull(fromType["properties"]["count"]);
            Assert.IsNotNull(fromType["properties"]["flag"]);
            CollectionAssert.Contains(fromType["required"].Select(t => t.Value<string>()).ToArray(), "text");
        }

        public class SampleInput
        {
            [McpParam(Required = true, Description = "Text input")]
            public string text;
            public int count;
            public bool flag = true;
        }
    }
}
