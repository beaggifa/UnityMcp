using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace UnityMcp.Editor.Tests
{
    public class LifecycleTests
    {
        private McpServerHost _host;
        private int _port;
        private string _token;

        [SetUp]
        public void SetUp()
        {
            _host = TestHost.Host;
            try
            {
                _host.Stop();
            }
            catch
            {
            }
            _host.Start(0);
            _port = _host.Port;
            _token = _host.Settings.Token;
            Assert.Greater(_port, 0);
        }

        [TearDown]
        public void TearDown()
        {
            McpCompileTracker.SetCompilingForTests(false);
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
                    ["clientInfo"] = new JObject { ["name"] = "LifecycleTest", ["version"] = "1.0" }
                }
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        [Test]
        public void ShutdownForReload_RemembersPortAndRestoresItAfterReload()
        {
            string discoveryPath = DiscoveryFile.FilePath;
            Assert.IsTrue(File.Exists(discoveryPath));
            _host.ShutdownForReload();
            Assert.IsFalse(_host.IsRunning);
            Assert.AreEqual(McpHostState.Stopped, _host.State);
            Assert.AreEqual(McpStopReason.Reload, _host.StopReason);
            Assert.AreEqual(_port, _host.PendingResumePort);
            Assert.IsFalse(File.Exists(discoveryPath), "Discovery file must be removed while reloading");

            McpServerHost.Bootstrap(true);
            Assert.IsTrue(_host.IsRunning, "Server should be restored even in batch mode");
            Assert.AreEqual(_port, _host.Port);
            Assert.AreEqual(0, _host.PendingResumePort, "Resume port should be consumed after restore");
            Assert.IsTrue(File.Exists(discoveryPath), "Discovery file must be rewritten after restore");

            HttpTestResult init = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody(McpProtocol.LatestVersion), "application/json");
            Assert.AreEqual(200, init.Status, init.Body);
            Assert.AreEqual(McpProtocol.LatestVersion, init.Json()["result"].Value<string>("protocolVersion"));
        }

        [Test]
        public void ShutdownForQuit_ClearsResumeStateAndDoesNotRestore()
        {
            _host.ShutdownForQuit();
            Assert.IsFalse(_host.IsRunning);
            Assert.AreEqual(McpStopReason.Quit, _host.StopReason);
            Assert.AreEqual(0, _host.PendingResumePort);
            Assert.IsFalse(File.Exists(DiscoveryFile.FilePath));
            McpServerHost.Bootstrap(true);
            Assert.IsFalse(_host.IsRunning, "Quit must not schedule a restore after the next editor start");
        }

        [Test]
        public void ManualStop_SkipsAutoStartAfterReloadUntilStartedOrRestartedEditor()
        {
            bool originalAutoStart = _host.Settings.AutoStart;
            _host.Settings.AutoStart = true;
            try
            {
                _host.Stop();
                Assert.IsTrue(UnityEditor.SessionState.GetBool(McpServerHost.UserStoppedSessionKey, false));
                // Simulates the delayed bootstrap after a domain reload in an interactive editor.
                McpServerHost.Bootstrap(false);
                Assert.IsFalse(_host.IsRunning, "Manual stop must survive a reload even when AutoStart is on");

                _host.Start(0);
                Assert.IsFalse(UnityEditor.SessionState.GetBool(McpServerHost.UserStoppedSessionKey, false));

                _host.ShutdownForQuit();
                Assert.IsFalse(UnityEditor.SessionState.GetBool(McpServerHost.UserStoppedSessionKey, false));
                Assert.AreEqual(0, _host.PendingResumePort);
            }
            finally
            {
                _host.Settings.AutoStart = originalAutoStart;
            }
        }

        [Test]
        public void Stop_CancelsPendingMainThreadWork()
        {
            const string toolName = "lifecycle_stop_cancel_probe";
            _host.Registry.RegisterCustom(toolName, "probe", null, null, delegate(JObject args, McpToolContext context)
            {
                return ToolResult.Success("should not run after stop");
            });
            try
            {
                Task<JObject> pending = Task.Run(delegate { return TestHost.Invoke(toolName); });
                var watch = Stopwatch.StartNew();
                while (MainThreadDispatcher.PendingCount == 0 && watch.ElapsedMilliseconds < 3000)
                {
                    Thread.Sleep(5);
                }
                Assert.Greater(MainThreadDispatcher.PendingCount, 0, "Tool call should be queued on the main thread");
                watch.Restart();
                _host.Stop();
                Assert.Less(watch.ElapsedMilliseconds, 2000, "Stop should not wait for queued main-thread work");
                Assert.IsTrue(pending.Wait(3000), "Pending tool call should finish after stop");
                JObject envelope = pending.Result;
                Assert.IsFalse(TestHost.IsOk(envelope));
                Assert.AreEqual("cancelled", TestHost.Code(envelope));
            }
            finally
            {
                _host.Registry.UnregisterCustom(toolName);
            }
        }

        [Test]
        public void Compiling_Returns503WithRetryAfterAndRecovers()
        {
            McpCompileTracker.SetCompilingForTests(true);
            try
            {
                Assert.IsTrue(_host.IsCompiling);
                Assert.IsFalse(_host.AcceptingRequests);
                HttpTestResult post = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody(McpProtocol.LatestVersion), "application/json");
                Assert.AreEqual(503, post.Status, post.Body);
                Assert.AreEqual("1", post.Header("Retry-After"));
                Assert.AreEqual(-32000, post.Json()["error"].Value<int>("code"));
                StringAssert.Contains("compiling", post.Json()["error"].Value<string>("message"));
                HttpTestResult sse = TestHttp.SendWithPump(_port, "GET", "/sse", _token, null, null);
                Assert.AreEqual(503, sse.Status, sse.Body);
                HttpTestResult messages = TestHttp.SendWithPump(_port, "POST", "/messages?sessionId=missing", _token, "{}", "application/json");
                Assert.AreEqual(503, messages.Status, messages.Body);
            }
            finally
            {
                McpCompileTracker.SetCompilingForTests(false);
            }
            Assert.IsTrue(_host.AcceptingRequests);
            HttpTestResult init = TestHttp.SendWithPump(_port, "POST", "/mcp", _token, InitializeBody(McpProtocol.LatestVersion), "application/json");
            Assert.AreEqual(200, init.Status, init.Body);
            Assert.IsFalse(string.IsNullOrEmpty(init.Header("Mcp-Session-Id")));
        }

        [Test]
        public void DiscoveryFile_RemovesStaleEntriesAndKeepsLiveProcess()
        {
            _host.Stop();
            string path = DiscoveryFile.FilePath;
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, "{\"port\":8765,\"pid\":999999}");
            Assert.IsTrue(DiscoveryFile.DeleteIfStale());
            Assert.IsFalse(File.Exists(path));

            File.WriteAllText(path, "{\"port\":8765,\"pid\":" + Process.GetCurrentProcess().Id + "}");
            Assert.IsFalse(DiscoveryFile.DeleteIfStale());
            Assert.IsTrue(File.Exists(path));

            File.WriteAllText(path, "{ broken json");
            Assert.IsTrue(DiscoveryFile.DeleteIfStale());
            Assert.IsFalse(File.Exists(path));
        }

        [Test]
        public void MainThreadDispatcher_RejectsWorkAfterShutdownUntilInitialized()
        {
            MainThreadDispatcher.Shutdown();
            try
            {
                OperationCanceledException caught = null;
                var watch = Stopwatch.StartNew();
                Task.Run(delegate
                {
                    try
                    {
                        MainThreadDispatcher.RunOnMainThread(delegate { return 1; }, 5000, CancellationToken.None);
                    }
                    catch (OperationCanceledException ex)
                    {
                        caught = ex;
                    }
                }).Wait(2000);
                Assert.IsNotNull(caught, "Work submitted while shut down should be rejected");
                Assert.Less(watch.ElapsedMilliseconds, 1500, "Rejection must not wait for the tool timeout");
            }
            finally
            {
                MainThreadDispatcher.Initialize();
            }
            Assert.AreEqual(42, MainThreadDispatcher.RunOnMainThread(delegate { return 42; }, 1000, CancellationToken.None));
        }
    }
}
