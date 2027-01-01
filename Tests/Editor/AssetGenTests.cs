using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace UnityMcp.Editor.Tests
{
    internal sealed class MockMockResponse
    {
        public int Status;
        public string Body;
        public byte[] BodyBytes;
    }

    internal sealed class MockHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, string, string, MockMockResponse> _responder;
        private volatile bool _disposed;
        public int Port;
        public string LastMethod;
        public string LastPath;
        public string LastAuthorization;
        public string LastBody;

        public MockHttpServer(Func<string, string, string, MockMockResponse> responder)
        {
            _responder = responder;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run(delegate { AcceptLoop(); });
        }

        private void AcceptLoop()
        {
            while (!_disposed)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    break;
                }
                try
                {
                    Handle(client);
                }
                catch
                {
                }
                finally
                {
                    try
                    {
                        client.Close();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void Handle(TcpClient client)
        {
            using (NetworkStream stream = client.GetStream())
            {
                var data = new MemoryStream();
                byte[] buffer = new byte[4096];
                int headerEnd = -1;
                string headerText = null;
                int contentLength = 0;
                while (true)
                {
                    if (headerEnd < 0)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            return;
                        }
                        data.Write(buffer, 0, read);
                        byte[] current = data.ToArray();
                        headerEnd = FindHeaderEnd(current);
                        if (headerEnd >= 0)
                        {
                            headerText = Encoding.ASCII.GetString(current, 0, headerEnd - 4);
                            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                            for (int i = 1; i < lines.Length; i++)
                            {
                                int colon = lines[i].IndexOf(':');
                                if (colon > 0 && string.Equals(lines[i].Substring(0, colon).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                                {
                                    int.TryParse(lines[i].Substring(colon + 1).Trim(), out contentLength);
                                }
                            }
                        }
                    }
                    if (headerEnd >= 0 && data.Length >= headerEnd + contentLength)
                    {
                        break;
                    }
                    if (headerEnd >= 0)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }
                        data.Write(buffer, 0, read);
                    }
                }
                byte[] all = data.ToArray();
                string body = contentLength > 0 ? Encoding.UTF8.GetString(all, headerEnd, Math.Min(contentLength, all.Length - headerEnd)) : string.Empty;
                string[] requestLine = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
                string method = requestLine.Length > 0 ? requestLine[0] : "";
                string path = requestLine.Length > 1 ? requestLine[1] : "";
                string authorization = null;
                string[] headerLines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                for (int i = 1; i < headerLines.Length; i++)
                {
                    int colon = headerLines[i].IndexOf(':');
                    if (colon > 0 && string.Equals(headerLines[i].Substring(0, colon).Trim(), "Authorization", StringComparison.OrdinalIgnoreCase))
                    {
                        authorization = headerLines[i].Substring(colon + 1).Trim();
                    }
                }
                LastMethod = method;
                LastPath = path;
                LastAuthorization = authorization;
                LastBody = body;
                MockMockResponse response = _responder(method, path, body) ?? new MockMockResponse { Status = 404, Body = "{}" };
                byte[] responseBody = response.BodyBytes ?? Encoding.UTF8.GetBytes(response.Body ?? string.Empty);
                string reason = response.Status == 200 ? "OK" : "Error";
                string head = "HTTP/1.1 " + response.Status + " " + reason + "\r\nContent-Type: application/json\r\nContent-Length: " + responseBody.Length + "\r\nConnection: close\r\n\r\n";
                byte[] headBytes = Encoding.ASCII.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);
                stream.Write(responseBody, 0, responseBody.Length);
                stream.Flush();
            }
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 3; i < data.Length; i++)
            {
                if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n')
                {
                    return i + 1;
                }
            }
            return -1;
        }

        public void Dispose()
        {
            _disposed = true;
            try
            {
                _listener.Stop();
            }
            catch
            {
            }
        }
    }

    public class AssetGenTests
    {
        private McpServerHost _host;
        private string _oldEndpoint;
        private string _oldModel;
        private string _oldApiKey;

        [SetUp]
        public void SetUp()
        {
            _host = TestHost.Host;
            _oldEndpoint = _host.Settings.AssetGenEndpoint;
            _oldModel = _host.Settings.AssetGenModel;
            _oldApiKey = _host.Settings.AssetGenApiKey;
            _host.Settings.AssetGenEndpoint = "";
            _host.Settings.AssetGenModel = "";
            _host.Settings.AssetGenApiKey = "";
            _host.SaveSettings();
            TestHost.ResetTempFolders();
        }

        [TearDown]
        public void TearDown()
        {
            _host.Settings.AssetGenEndpoint = _oldEndpoint;
            _host.Settings.AssetGenModel = _oldModel;
            _host.Settings.AssetGenApiKey = _oldApiKey;
            _host.SaveSettings();
            TestHost.ResetTempFolders();
        }

        [Test]
        public void AssetGen_ConfigValidationConnectionAndMissingConfig()
        {
            JObject initial = TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "get_config" });
            Assert.IsTrue(TestHost.IsOk(initial), initial.ToString());
            Assert.IsFalse(TestHost.Data(initial).Value<bool>("configured"));
            Assert.IsFalse(TestHost.Data(initial).Value<bool>("hasApiKey"));
            Assert.IsNull(TestHost.Data(initial)["apiKey"]);

            JObject unconfigured = TestHost.Invoke("manage_asset_gen", new JObject
            {
                ["action"] = "generate",
                ["prompt"] = "x",
                ["save_path"] = TestHost.TempFolder + "/x.txt"
            });
            Assert.IsFalse(TestHost.IsOk(unconfigured));
            Assert.AreEqual("asset_gen_not_configured", TestHost.Code(unconfigured));
            Assert.IsTrue(((JArray)TestHost.Data(unconfigured)["missing"]).Count == 3);

            JObject invalidEndpoint = TestHost.Invoke("manage_asset_gen", new JObject
            {
                ["action"] = "set_config",
                ["endpoint"] = "not-a-url"
            });
            Assert.AreEqual("invalid_params", TestHost.Code(invalidEndpoint));

            using (var mock = new MockHttpServer(delegate(string method, string path, string body)
            {
                return new MockMockResponse { Status = 200, Body = "{\"ok\":true}" };
            }))
            {
                string endpoint = "http://127.0.0.1:" + mock.Port + "/generate";
                JObject set = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["endpoint"] = endpoint,
                    ["model"] = "test-model",
                    ["apiKey"] = "test-key"
                });
                Assert.IsTrue(TestHost.IsOk(set), set.ToString());
                JObject config = TestHost.Data(set);
                Assert.AreEqual(endpoint, config.Value<string>("endpoint"));
                Assert.AreEqual("test-model", config.Value<string>("model"));
                Assert.IsTrue(config.Value<bool>("configured"));
                Assert.IsTrue(config.Value<bool>("hasApiKey"));
                Assert.IsNull(config["apiKey"]);
                Assert.IsFalse(set.ToString().Contains("test-key"));

                JObject connection = TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "test_connection" });
                Assert.IsTrue(TestHost.IsOk(connection), connection.ToString());
                JObject connectionData = TestHost.Data(connection);
                Assert.IsTrue(connectionData.Value<bool>("reachable"));
                Assert.AreEqual(200, connectionData.Value<int>("statusCode"));
                Assert.AreEqual(endpoint, connectionData.Value<string>("endpoint"));
                Assert.AreEqual("Bearer test-key", mock.LastAuthorization);
                Assert.AreEqual("GET", mock.LastMethod);

                JObject cleared = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["clearApiKey"] = true
                });
                Assert.IsTrue(TestHost.IsOk(cleared), cleared.ToString());
                Assert.IsFalse(TestHost.Data(cleared).Value<bool>("hasApiKey"));
                Assert.IsFalse(TestHost.Data(cleared).Value<bool>("configured"));
            }

            JObject badEndpoint = TestHost.Invoke("manage_asset_gen", new JObject
            {
                ["action"] = "set_config",
                ["endpoint"] = "http://127.0.0.1:1/generate",
                ["model"] = "m",
                ["apiKey"] = "k"
            });
            Assert.IsTrue(TestHost.IsOk(badEndpoint), badEndpoint.ToString());
            JObject failed = TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "test_connection" });
            Assert.IsFalse(TestHost.IsOk(failed));
            Assert.AreEqual("connection_failed", TestHost.Code(failed));
            Assert.IsFalse(TestHost.Data(failed).Value<bool>("reachable"));
        }

        [Test]
        public void AssetGen_GenerateSavesTextBase64AndUrlPayloads()
        {
            string currentResponse = "{\"data\":[{\"text\":\"generated hello\"}]}";
            byte[] fileBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            using (var mock = new MockHttpServer(delegate(string method, string path, string body)
            {
                if (method == "GET" && path == "/file")
                {
                    return new MockMockResponse { Status = 200, BodyBytes = fileBytes };
                }
                return new MockMockResponse { Status = 200, Body = currentResponse };
            }))
            {
                string endpoint = "http://127.0.0.1:" + mock.Port + "/generate";
                JObject set = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["endpoint"] = endpoint,
                    ["model"] = "mock-model",
                    ["apiKey"] = "gen-key"
                });
                Assert.IsTrue(TestHost.IsOk(set), set.ToString());

                JObject missingPrompt = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["kind"] = "text",
                    ["save_path"] = TestHost.TempFolder + "/missing.txt"
                });
                Assert.AreEqual("invalid_params", TestHost.Code(missingPrompt));

                JObject invalidKind = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "hi",
                    ["kind"] = "video",
                    ["save_path"] = TestHost.TempFolder + "/missing.txt"
                });
                Assert.AreEqual("invalid_params", TestHost.Code(invalidKind));

                JObject invalidSave = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "hi",
                    ["kind"] = "text",
                    ["save_path"] = "../escape.txt"
                });
                Assert.IsFalse(TestHost.IsOk(invalidSave));

                string textPath = TestHost.TempFolder + "/generated.txt";
                JObject text = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "write hello",
                    ["kind"] = "text",
                    ["save_path"] = textPath
                });
                Assert.IsTrue(TestHost.IsOk(text), text.ToString());
                JObject textData = TestHost.Data(text);
                Assert.AreEqual(textPath, textData.Value<string>("savedPath"));
                Assert.AreEqual("mock-model", textData.Value<string>("model"));
                Assert.AreEqual("text", textData.Value<string>("kind"));
                Assert.AreEqual(200, textData.Value<int>("statusCode"));
                Assert.AreEqual("generated hello", File.ReadAllText(TestHost.FullPath(textPath), Encoding.UTF8));
                Assert.AreEqual("Bearer gen-key", mock.LastAuthorization);
                JObject requestJson = JObject.Parse(mock.LastBody);
                Assert.AreEqual("mock-model", requestJson.Value<string>("model"));
                Assert.AreEqual("write hello", requestJson.Value<string>("prompt"));
                Assert.AreEqual("text", requestJson.Value<string>("type"));

                byte[] fakePng = fileBytes;
                currentResponse = "{\"images\":[{\"b64_json\":\"" + Convert.ToBase64String(fakePng) + "\"}]}";
                string imagePath = TestHost.TempFolder + "/generated.png";
                JObject image = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "draw something",
                    ["kind"] = "image",
                    ["save_path"] = imagePath
                });
                Assert.IsTrue(TestHost.IsOk(image), image.ToString());
                Assert.AreEqual(imagePath, TestHost.Data(image).Value<string>("savedPath"));
                CollectionAssert.AreEqual(fakePng, File.ReadAllBytes(TestHost.FullPath(imagePath)));
                Assert.AreEqual(fakePng.Length, TestHost.Data(image).Value<int>("bytes"));

                currentResponse = "{\"data\":[{\"url\":\"http://127.0.0.1:" + mock.Port + "/file\"}]}";
                JObject remote = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "remote image",
                    ["kind"] = "image",
                    ["save_path"] = TestHost.TempFolder + "/remote"
                });
                Assert.IsTrue(TestHost.IsOk(remote), remote.ToString());
                string savedRemote = TestHost.Data(remote).Value<string>("savedPath");
                Assert.AreEqual(TestHost.TempFolder + "/remote.png", savedRemote);
                CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(TestHost.FullPath(savedRemote)));
                Assert.AreEqual("GET", mock.LastMethod);
                Assert.AreEqual("/file", mock.LastPath);
                Assert.AreEqual(string.Empty, mock.LastAuthorization ?? string.Empty);

                currentResponse = "{\"nothing\":true}";
                JObject noPayload = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "empty",
                    ["kind"] = "image",
                    ["save_path"] = TestHost.TempFolder + "/nope.png"
                });
                Assert.IsFalse(TestHost.IsOk(noPayload));
                Assert.AreEqual("no_payload", TestHost.Code(noPayload));

                currentResponse = "<html>not json</html>";
                JObject badJson = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "bad",
                    ["kind"] = "image",
                    ["save_path"] = TestHost.TempFolder + "/nope2.png"
                });
                Assert.IsFalse(TestHost.IsOk(badJson));
                Assert.AreEqual("no_payload", TestHost.Code(badJson));

                currentResponse = "{}";
                JObject httpError = InvokeWithStatusOverride(mock, endpoint, 500, "{\"error\":\"failed\"}", new JObject
                {
                    ["action"] = "generate",
                    ["prompt"] = "fail",
                    ["kind"] = "image",
                    ["save_path"] = TestHost.TempFolder + "/fail.png"
                });
                Assert.IsFalse(TestHost.IsOk(httpError));
                Assert.AreEqual("http_error", TestHost.Code(httpError));
                Assert.AreEqual(500, TestHost.Data(httpError).Value<int>("statusCode"));
            }
        }

        private JObject InvokeWithStatusOverride(MockHttpServer oldMock, string endpoint, int status, string responseBody, JObject args)
        {
            using (var failing = new MockHttpServer(delegate { return new MockMockResponse { Status = status, Body = responseBody }; }))
            {
                TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["endpoint"] = "http://127.0.0.1:" + failing.Port + "/generate",
                    ["model"] = "mock-model",
                    ["apiKey"] = "gen-key"
                });
                JObject result = TestHost.Invoke("manage_asset_gen", args);
                TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["endpoint"] = endpoint,
                    ["model"] = "mock-model",
                    ["apiKey"] = "gen-key"
                });
                return result;
            }
        }
    }
}
