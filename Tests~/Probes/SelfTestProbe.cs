using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityMcp.Editor;

namespace UnityMcp.Probe
{
    /// <summary>Batchmode probe: invokes run_tests for one test outside the CLI test runner and polls get_test_job.</summary>
    public static class SelfTestProbe
    {
        private const string ResultFileName = "UnityMcpSelfTestProbeResult.json";
        private const string TargetTest = "UnityMcp.Editor.Tests.UiHelperTests.SettingsAndCompat_ExposeStableIdentityAndRuntime";
        private static McpServerHost _host;
        private static string _jobId;
        private static string _startResponse;
        private static DateTime _deadline;
        private static DateTime? _finishAt;
        private static JObject _finalJobData;

        public static void Run()
        {
            try
            {
                string resultPath = ResultPath;
                if (File.Exists(resultPath))
                {
                    File.Delete(resultPath);
                }
                _host = McpServerHost.EnsureInitialized();
                var args = new JObject
                {
                    ["mode"] = "EditMode",
                    ["test_names"] = new JArray(TargetTest)
                };
                JObject start = _host.Invoker.Invoke("run_tests", args, new McpToolContext
                {
                    Host = _host,
                    RequestId = "self-test-probe",
                    ProtocolVersion = McpProtocol.LatestVersion
                });
                _startResponse = start != null ? start.ToString(Newtonsoft.Json.Formatting.None) : "null";
                if (!ToolResult.IsSuccess(start))
                {
                    Finish(false, "run_tests failed", null);
                    return;
                }
                JObject data = start["data"] as JObject;
                _jobId = data != null ? data.Value<string>("job_id") : null;
                if (string.IsNullOrEmpty(_jobId))
                {
                    Finish(false, "run_tests returned no job_id", null);
                    return;
                }
                _deadline = DateTime.UtcNow.AddSeconds(180);
                EditorApplication.update -= OnUpdate;
                EditorApplication.update += OnUpdate;
            }
            catch (Exception ex)
            {
                Finish(false, "run: " + ex.Message, null);
            }
        }

        private static void OnUpdate()
        {
            try
            {
                if (_host == null)
                {
                    Finish(false, "host missing", null);
                    return;
                }
                if (DateTime.UtcNow > _deadline)
                {
                    Finish(false, "Timed out waiting for test job", null);
                    return;
                }
                if (_finishAt.HasValue)
                {
                    if (DateTime.UtcNow >= _finishAt.Value)
                    {
                        string finalStatus = _finalJobData != null ? _finalJobData.Value<string>("status") : null;
                        JObject finalResult = _finalJobData != null ? _finalJobData["result"] as JObject : null;
                        bool finalPassed = finalStatus == "succeeded"
                            && finalResult != null
                            && (finalResult.Value<int?>("passed") ?? 0) >= 1
                            && (finalResult.Value<int?>("failed") ?? 0) == 0;
                        Finish(finalPassed, finalPassed ? "Self-run test passed" : "Self-run test did not pass: " + finalStatus, _finalJobData);
                    }
                    return;
                }
                JObject poll = _host.Invoker.Invoke("get_test_job", new JObject { ["job_id"] = _jobId }, new McpToolContext
                {
                    Host = _host,
                    RequestId = "self-test-probe",
                    ProtocolVersion = McpProtocol.LatestVersion
                });
                if (!ToolResult.IsSuccess(poll))
                {
                    Finish(false, "get_test_job failed: " + (poll != null ? poll.ToString(Newtonsoft.Json.Formatting.None) : "null"), null);
                    return;
                }
                JObject data = poll["data"] as JObject;
                if (data == null || data.Value<bool?>("finished") != true)
                {
                    return;
                }
                _finalJobData = data;
                _finishAt = DateTime.UtcNow.AddSeconds(2);
                return;
            }
            catch (Exception ex)
            {
                Finish(false, "update: " + ex.Message, null);
            }
        }

        private static void Finish(bool ok, string message, JObject jobData)
        {
            EditorApplication.update -= OnUpdate;
            string[] commandLine = Environment.GetCommandLineArgs();
            var obj = new JObject
            {
                ["status"] = ok ? "passed" : "failed",
                ["message"] = message,
                ["unityVersion"] = Application.unityVersion,
                ["runtime"] = McpCompat.RuntimeKind,
                ["runtimeDescription"] = McpCompat.RuntimeDescription,
                ["isBatchMode"] = Application.isBatchMode,
                ["runTestsFlagPresent"] = Array.IndexOf(commandLine, "-runTests") >= 0,
                ["target"] = TargetTest,
                ["jobId"] = _jobId,
                ["startResponse"] = _startResponse,
                ["job"] = jobData != null ? jobData : JValue.CreateNull()
            };
            try
            {
                string path = ResultPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, obj.ToString());
            }
            catch
            {
            }
            ScheduleExit(ok ? 0 : 1);
        }

        private static void ScheduleExit(int exitCode)
        {
            EditorApplication.delayCall -= ExitNow;
            _exitCode = exitCode;
            EditorApplication.delayCall += ExitNow;
        }

        private static int _exitCode;

        private static void ExitNow()
        {
            EditorApplication.delayCall -= ExitNow;
            EditorApplication.Exit(_exitCode);
        }

        private static string ResultPath
        {
            get
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(root, "logs", ResultFileName);
            }
        }
    }
}
