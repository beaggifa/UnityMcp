using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace UnityMcp.Relay.Tests
{
    public sealed class RelayEngineTests
    {
        private static string NewTempDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), "unity-mcp-relay-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                {
                    return true;
                }
                await Task.Delay(25).ConfigureAwait(false);
            }
            return condition();
        }

        private static string TextOf(JsonElement response)
        {
            return response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
        }

        [Fact]
        public async Task InitializeThenToolsCall_CapturesSessionHeaderAndForwards()
        {
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 2), null))
            {
                harness.Send(Protocol.Initialize("1"));
                JsonElement initResponse = await harness.Output.NextJsonAsync();
                Assert.Equal("1", initResponse.GetProperty("id").GetRawText());
                Assert.Equal("2025-06-18", initResponse.GetProperty("result").GetProperty("protocolVersion").GetString());

                harness.Send(Protocol.ToolsCall("2"));
                JsonElement callResponse = await harness.Output.NextJsonAsync();
                Assert.Equal("2", callResponse.GetProperty("id").GetRawText());
                Assert.Equal("ok", TextOf(callResponse));

                List<StubRequest> requests = fake.Server.Snapshot();
                StubRequest init = requests.Find(r => r.Method == "POST" && r.Body.Contains("\"initialize\""));
                Assert.NotNull(init);
                Assert.Equal("/mcp", init.Path);
                Assert.Null(init.Header("Mcp-Session-Id"));
                Assert.Equal("application/json, text/event-stream", init.Header("Accept"));

                StubRequest call = requests.Find(r => r.Method == "POST" && r.Body.Contains("tools/call"));
                Assert.NotNull(call);
                Assert.Equal("session-1", call.Header("Mcp-Session-Id"));
                Assert.Equal("2025-06-18", call.Header("MCP-Protocol-Version"));
                Assert.Contains(Protocol.InitializeParams, init.Body);
            }
        }

        [Fact]
        public async Task AuthorizationHeader_ForwardedWhenTokenConfigured()
        {
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 2, false, "secret-token"), null))
            {
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();
                StubRequest init = fake.Server.Snapshot()[0];
                Assert.Equal("Bearer secret-token", init.Header("Authorization"));
            }
        }

        [Fact]
        public async Task SseNotificationsFromUpstream_AreForwardedToStdout()
        {
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 2), null))
            {
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();
                await fake.SseConnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

                StubRequest get = fake.Server.Snapshot().Find(r => r.Method == "GET");
                Assert.NotNull(get);
                Assert.Equal("session-1", get.Header("Mcp-Session-Id"));
                Assert.Equal("text/event-stream", get.Header("Accept"));

                const string notification = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}";
                Assert.Equal(1, fake.PushNotification(notification));
                JsonElement line = await harness.Output.NextJsonAsync();
                Assert.Equal("notifications/tools/list_changed", line.GetProperty("method").GetString());
            }
        }

        [Fact]
        public async Task EditorBusy503_IsRetriedUntilSuccess()
        {
            int attempts = 0;
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 5), null))
            {
                fake.OnToolsCall = request =>
                {
                    int attempt = Interlocked.Increment(ref attempts);
                    if (attempt == 1)
                    {
                        return Task.FromResult(StubResponse.Json(503, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32000,\"message\":\"Editor is compiling\"}}", "Retry-After", "0"));
                    }
                    return Task.FromResult(StubResponse.Json(200, "{\"jsonrpc\":\"2.0\",\"id\":" + request.Json().GetProperty("id").GetRawText() + ",\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"second\"}]}}"));
                };
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();
                harness.Send(Protocol.ToolsCall("3"));
                JsonElement response = await harness.Output.WaitForResponseAsync("3");
                Assert.Equal("second", TextOf(response));
                Assert.Equal(2, attempts);
            }
        }

        [Fact]
        public async Task ConnectionRefused_IsRetriedUntilUpstreamStarts()
        {
            int port = GetFreePort();
            string url = "http://127.0.0.1:" + port + "/mcp";
            using (var harness = new RelayHarness(Protocol.OptionsFor(url, 10), null))
            {
                harness.Send(Protocol.Initialize("1"));
                await Task.Delay(400);
                using (var fake = new FakeMcp(port))
                {
                    JsonElement response = await harness.Output.WaitForResponseAsync("1", 8000);
                    Assert.Equal("2025-06-18", response.GetProperty("result").GetProperty("protocolVersion").GetString());
                    Assert.Equal(1, fake.InitializeCount);
                }
            }
        }

        [Fact]
        public async Task DroppedConnectionAfterRequestSent_IsNotRetried()
        {
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 10), null))
            {
                fake.OnToolsCall = request => Task.FromResult(StubResponse.DropConnection());
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();

                var stopwatch = Stopwatch.StartNew();
                harness.Send(Protocol.ToolsCall("7"));
                JsonElement response = await harness.Output.WaitForResponseAsync("7", 4000);
                stopwatch.Stop();
                Assert.Equal(-32000, response.GetProperty("error").GetProperty("code").GetInt32());
                Assert.True(stopwatch.ElapsedMilliseconds < 3000, "connection loss after send must not consume the retry window");
                Assert.Equal(1, fake.ToolsCallCount);
            }
        }

        [Fact]
        public async Task SessionNotFound_TriggersRehandshakeAndSingleReplay()
        {
            var events = new List<string>();
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 5), null))
            {
                fake.OnEvent = entry =>
                {
                    lock (events)
                    {
                        events.Add(entry);
                    }
                };
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();

                // Simulate an Editor domain reload: the server no longer knows the client's session.
                fake.ActiveSessionId = "session-gone";

                harness.Send(Protocol.ToolsCall("2"));
                JsonElement response = await harness.Output.WaitForResponseAsync("2");
                Assert.Equal("ok", TextOf(response));

                lock (events)
                {
                    Assert.Contains("session-invalid:tools/call:session-1", events);
                    Assert.Contains("initialized:session-2", events);
                    Assert.Contains("tools/call:session-2", events);
                }

                Assert.Equal(2, fake.InitializeCount);
                List<StubRequest> requests = fake.Server.Snapshot();
                var calls = requests.FindAll(r => r.Method == "POST" && r.Body.Contains("tools/call"));
                Assert.Equal(2, calls.Count);
                Assert.Equal(calls[0].Body, calls[1].Body);
                var inits = requests.FindAll(r => r.Method == "POST" && r.Body.Contains("\"method\":\"initialize\""));
                Assert.Equal(2, inits.Count);
                Assert.Contains("test-client", inits[1].Body);
                Assert.Null(inits[1].Header("Mcp-Session-Id"));
            }
        }

        [Fact]
        public async Task OfflineAnswersInitializeAndToolsListFromCache_ButToolsCallFails()
        {
            string cacheDirectory = NewTempDirectory();
            string url;
            using (var fake = new FakeMcp())
            {
                url = fake.Url;
                using (var online = new RelayHarness(Protocol.OptionsFor(url, 5, true), cacheDirectory))
                {
                    online.Send(Protocol.Initialize("1"));
                    await online.Output.WaitForResponseAsync("1");
                    online.Send(Protocol.ToolsList("2"));
                    await online.Output.WaitForResponseAsync("2");
                    Assert.Equal(1, fake.ToolsListCount);
                }
            }

            using (var offline = new RelayHarness(Protocol.OptionsFor(url, 1, true), cacheDirectory))
            {
                var stopwatch = Stopwatch.StartNew();
                offline.Send(Protocol.Initialize("10"));
                JsonElement init = await offline.Output.WaitForResponseAsync("10", 5000);
                Assert.Equal("2025-06-18", init.GetProperty("result").GetProperty("protocolVersion").GetString());

                offline.Send(Protocol.ToolsList("11"));
                JsonElement list = await offline.Output.WaitForResponseAsync("11", 5000);
                Assert.Equal("ping", list.GetProperty("result").GetProperty("tools")[0].GetProperty("name").GetString());
                stopwatch.Stop();
                Assert.True(stopwatch.ElapsedMilliseconds < 4500, "cached answers must not wait for the full retry window");

                offline.Send(Protocol.ToolsCall("12"));
                JsonElement call = await offline.Output.WaitForResponseAsync("12", 5000);
                Assert.Equal(-32000, call.GetProperty("error").GetProperty("code").GetInt32());
                Assert.Contains("cache", offline.JoinedLogs);
            }
        }

        [Fact]
        public async Task NoCacheFlag_DisablesOfflineAnswers()
        {
            string cacheDirectory = NewTempDirectory();
            string url;
            using (var fake = new FakeMcp())
            {
                url = fake.Url;
                using (var online = new RelayHarness(Protocol.OptionsFor(url, 2, true), cacheDirectory))
                {
                    online.Send(Protocol.Initialize("1"));
                    await online.Output.WaitForResponseAsync("1");
                    online.Send(Protocol.ToolsList("2"));
                    await online.Output.WaitForResponseAsync("2");
                }
            }
            using (var offline = new RelayHarness(Protocol.OptionsFor(url, 0, false), cacheDirectory))
            {
                offline.Send(Protocol.Initialize("10"));
                JsonElement init = await offline.Output.WaitForResponseAsync("10", 5000);
                Assert.Equal(-32000, init.GetProperty("error").GetProperty("code").GetInt32());
                offline.Send(Protocol.ToolsList("11"));
                JsonElement list = await offline.Output.WaitForResponseAsync("11", 5000);
                Assert.Equal(-32000, list.GetProperty("error").GetProperty("code").GetInt32());
            }
        }

        [Fact]
        public async Task DiscoveryFile_IsFollowedWhenFallbackPortIsDead()
        {
            string projectDirectory = NewTempDirectory();
            Directory.CreateDirectory(Path.Combine(projectDirectory, "Temp"));
            int deadPort = GetFreePort();
            var options = new RelayOptions { ProjectPath = projectDirectory, Port = deadPort, RetrySeconds = 10, UseCache = false };
            using (var harness = new RelayHarness(options, null))
            using (var fake = new FakeMcp())
            {
                harness.Send(Protocol.Initialize("1"));
                await Task.Delay(400);
                File.WriteAllText(
                    Path.Combine(projectDirectory, "Temp", "unity-mcp.json"),
                    "{\"port\":" + fake.Server.Port + ",\"endpoints\":{\"streamableHttp\":\"" + fake.Url + "\"}}");
                JsonElement response = await harness.Output.WaitForResponseAsync("1", 8000);
                Assert.Equal("2025-06-18", response.GetProperty("result").GetProperty("protocolVersion").GetString());
                Assert.Equal(1, fake.InitializeCount);
            }
        }

        [Fact]
        public async Task DiscoveryPortChange_IsFollowedAfterReconnect()
        {
            string projectDirectory = NewTempDirectory();
            Directory.CreateDirectory(Path.Combine(projectDirectory, "Temp"));
            string discoveryFile = Path.Combine(projectDirectory, "Temp", "unity-mcp.json");
            using (var first = new FakeMcp())
            using (var second = new FakeMcp())
            {
                File.WriteAllText(discoveryFile, "{\"endpoints\":{\"streamableHttp\":\"" + first.Url + "\"}}");
                var options = new RelayOptions { ProjectPath = projectDirectory, RetrySeconds = 5, UseCache = false };
                using (var harness = new RelayHarness(options, null))
                {
                    harness.Send(Protocol.Initialize("1"));
                    await harness.Output.WaitForResponseAsync("1");
                    first.Dispose();
                    File.WriteAllText(discoveryFile, "{\"endpoints\":{\"streamableHttp\":\"" + second.Url + "\"}}");

                    harness.Send(Protocol.ToolsCall("2"));
                    JsonElement response = await harness.Output.WaitForResponseAsync("2");
                    Assert.Equal("ok", TextOf(response));
                    Assert.Equal(1, second.InitializeCount);
                    Assert.Equal(1, second.ToolsCallCount);
                }
            }
        }

        [Fact]
        public async Task CancelledNotification_StopsRetryingPendingRequest()
        {
            using (var fake = new FakeMcp())
            using (var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 20), null))
            {
                fake.OnToolsCall = request => Task.FromResult(StubResponse.Json(503, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32000,\"message\":\"busy\"}}"));
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.NextJsonAsync();
                harness.Send(Protocol.ToolsCall("42"));
                await Task.Delay(350);
                harness.Send(Protocol.Cancelled("42"));

                bool forwarded = await WaitUntilAsync(
                    () => fake.Server.Snapshot().Exists(r => r.Method == "POST" && r.Body.Contains("notifications/cancelled")),
                    3000);
                Assert.True(forwarded, "cancellation notification should be forwarded upstream. Logs: " + harness.JoinedLogs);
                await Task.Delay(600);
                Assert.False(
                    harness.Output.Any(element => element.TryGetProperty("id", out JsonElement id) && id.GetRawText() == "42"),
                    "cancelled request must not produce a response. Output: " + harness.Output.Dump());
                int callsAfterCancel = fake.ToolsCallCount;
                await Task.Delay(800);
                Assert.Equal(callsAfterCancel, fake.ToolsCallCount);
            }
        }

        [Fact]
        public async Task StdinEof_SendsBestEffortDeleteAndStops()
        {
            using (var fake = new FakeMcp())
            {
                var harness = new RelayHarness(Protocol.OptionsFor(fake.Url, 2), null);
                harness.Send(Protocol.Initialize("1"));
                await harness.Output.WaitForResponseAsync("1");
                harness.Dispose();
                bool deleted = await WaitUntilAsync(
                    () => fake.Server.Snapshot().Exists(r => r.Method == "DELETE" && r.Header("Mcp-Session-Id") == "session-1"),
                    3000);
                Assert.True(deleted, "relay should DELETE its session on stdin EOF");
            }
        }

        [Fact]
        public void EndpointResolver_ReadsDiscoveryEndpoints()
        {
            string projectDirectory = NewTempDirectory();
            Directory.CreateDirectory(Path.Combine(projectDirectory, "Temp"));
            string file = Path.Combine(projectDirectory, "Temp", "unity-mcp.json");

            Assert.Null(EndpointResolver.ReadDiscovery(projectDirectory));

            File.WriteAllText(file, "{\"port\":9123}");
            Assert.Equal("http://127.0.0.1:9123/mcp", EndpointResolver.ReadDiscovery(projectDirectory));

            File.WriteAllText(file, "{\"endpoints\":{\"streamableHttp\":\"http://127.0.0.1:9999/mcp\"},\"port\":9123}");
            Assert.Equal("http://127.0.0.1:9999/mcp", EndpointResolver.ReadDiscovery(projectDirectory));

            File.WriteAllText(file, "not json");
            Assert.Null(EndpointResolver.ReadDiscovery(projectDirectory));

            File.WriteAllText(file, "{\"endpoints\":{\"streamableHttp\":\"file:///etc/passwd\"}}");
            Assert.Null(EndpointResolver.ReadDiscovery(projectDirectory));

            var options = new RelayOptions { Port = 8765 };
            Assert.Equal("http://127.0.0.1:8765/mcp", new EndpointResolver(options).Resolve());
            var explicitOptions = new RelayOptions { Url = "http://127.0.0.1:1234/mcp", Port = 8765 };
            Assert.Equal("http://127.0.0.1:1234/mcp", new EndpointResolver(explicitOptions).Resolve());
        }
    }
}
