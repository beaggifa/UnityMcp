using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Bridges TestRunnerApi callbacks to a JobManager job record.</summary>
    public sealed class TestRunCallbacks : ICallbacks
    {
        private readonly JobManager _jobs;
        private readonly string _jobId;
        private readonly Action<TestRunCallbacks> _onCompleted;
        private readonly List<JObject> _failures = new List<JObject>();
        private int _passed;
        private int _failed;
        private int _skipped;
        private int _inconclusive;
        private DateTime _startedUtc;

        public TestRunCallbacks(JobManager jobs, string jobId, Action<TestRunCallbacks> onCompleted = null)
        {
            _jobs = jobs;
            _jobId = jobId;
            _onCompleted = onCompleted;
        }

        public int PassedCount { get { return _passed; } }
        public int FailedCount { get { return _failed; } }
        public int SkippedCount { get { return _skipped; } }
        public int InconclusiveCount { get { return _inconclusive; } }
        public IList<JObject> Failures { get { return _failures; } }

        public void RunStarted(ITestAdaptor testsToRun)
        {
            _startedUtc = DateTime.UtcNow;
            int count = 0;
            try
            {
                if (testsToRun != null)
                {
                    count = testsToRun.TestCaseCount;
                }
            }
            catch
            {
                count = 0;
            }
            if (_jobs != null)
            {
                _jobs.Update(_jobId, "running", "Test run started", new JObject
                {
                    ["testCaseCount"] = count,
                    ["started_at"] = _startedUtc.ToString("o")
                });
            }
        }

        public void TestStarted(ITestAdaptor test)
        {
        }

        public void TestFinished(ITestResultAdaptor result)
        {
            if (result == null)
            {
                return;
            }
            bool isLeaf;
            try
            {
                isLeaf = !result.HasChildren;
            }
            catch
            {
                isLeaf = true;
            }
            if (!isLeaf)
            {
                return;
            }
            string status = result.TestStatus.ToString();
            switch (status)
            {
                case "Passed":
                    _passed++;
                    break;
                case "Failed":
                    _failed++;
                    _failures.Add(new JObject
                    {
                        ["name"] = result.Name,
                        ["fullName"] = result.FullName,
                        ["message"] = ToolHelpers.Truncate(result.Message ?? string.Empty, 2000),
                        ["stackTrace"] = ToolHelpers.Truncate(result.StackTrace ?? string.Empty, 4000)
                    });
                    break;
                case "Skipped":
                    _skipped++;
                    break;
                default:
                    _inconclusive++;
                    break;
            }
        }

        public void RunFinished(ITestResultAdaptor result)
        {
            DateTime finishedUtc = DateTime.UtcNow;
            double duration = 0;
            string resultState = null;
            int passed = _passed;
            int failed = _failed;
            int skipped = _skipped;
            int inconclusive = _inconclusive;
            if (result != null)
            {
                try
                {
                    duration = result.Duration;
                }
                catch
                {
                }
                try
                {
                    resultState = result.ResultState;
                }
                catch
                {
                }
                int totalPassed = result.PassCount;
                int totalFailed = result.FailCount;
                int totalSkipped = result.SkipCount;
                int totalInconclusive = result.InconclusiveCount;
                if (totalPassed + totalFailed + totalSkipped + totalInconclusive > 0)
                {
                    passed = totalPassed;
                    failed = totalFailed;
                    skipped = totalSkipped;
                    inconclusive = totalInconclusive;
                }
                else if (passed + failed + skipped + inconclusive == 0)
                {
                    try
                    {
                        string state = resultState ?? string.Empty;
                        if (state.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) || state.StartsWith("Error", StringComparison.OrdinalIgnoreCase))
                        {
                            failed = 1;
                        }
                        else if (state.StartsWith("Passed", StringComparison.OrdinalIgnoreCase))
                        {
                            passed = 1;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            if (_failures.Count == 0 && result != null)
            {
                CollectFailures(result, _failures, 0);
            }
            int total = passed + failed + skipped + inconclusive;
            string status = failed > 0 ? "failed" : "succeeded";
            double elapsed = _startedUtc != default(DateTime) ? (finishedUtc - _startedUtc).TotalSeconds : duration;
            var summary = new JObject
            {
                ["passed"] = passed,
                ["failed"] = failed,
                ["skipped"] = skipped,
                ["inconclusive"] = inconclusive,
                ["total"] = total,
                ["durationSeconds"] = Math.Round(duration > 0 ? duration : elapsed, 3),
                ["resultState"] = resultState,
                ["failures"] = new JArray(_failures.Cast<object>().ToArray())
            };
            string message = "Tests finished: " + passed + " passed, " + failed + " failed, " + skipped + " skipped";
            if (_jobs != null)
            {
                _jobs.Update(_jobId, status, message, summary);
            }
            if (_onCompleted != null)
            {
                try
                {
                    _onCompleted(this);
                }
                catch
                {
                }
            }
        }

        private static void CollectFailures(ITestResultAdaptor result, List<JObject> failures, int depth)
        {
            if (result == null || depth > 16)
            {
                return;
            }
            bool isLeaf;
            try
            {
                isLeaf = !result.HasChildren;
            }
            catch
            {
                isLeaf = true;
            }
            if (isLeaf)
            {
                if (result.TestStatus.ToString() == "Failed" && failures.Count < 200)
                {
                    failures.Add(new JObject
                    {
                        ["name"] = result.Name,
                        ["fullName"] = result.FullName,
                        ["message"] = ToolHelpers.Truncate(result.Message ?? string.Empty, 2000),
                        ["stackTrace"] = ToolHelpers.Truncate(result.StackTrace ?? string.Empty, 4000)
                    });
                }
                return;
            }
            IEnumerable<ITestResultAdaptor> children = null;
            try
            {
                children = result.Children;
            }
            catch
            {
            }
            if (children == null)
            {
                return;
            }
            foreach (ITestResultAdaptor child in children)
            {
                CollectFailures(child, failures, depth + 1);
            }
        }
    }

    public static class TestingTools
    {
        [McpTool("run_tests", Description = "Start an EditMode or PlayMode test run through TestRunnerApi and return a job_id to poll with get_test_job.", Groups = new[] { "testing" })]
        public static JObject run_tests(JObject args, McpToolContext ctx)
        {
            string mode = ToolArgs.GetString(args, "mode", ToolArgs.GetString(args, "testMode", "EditMode"));
            TestMode testMode;
            if (!TryParseTestMode(mode, out testMode))
            {
                return ToolResult.Error("Invalid test mode: " + mode + " (expected EditMode or PlayMode)", new JObject { ["mode"] = mode }, "invalid_params");
            }
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            foreach (JobRecord existing in host.Jobs.List())
            {
                if (existing.Kind == "tests" && (existing.Status == "queued" || existing.Status == "running"))
                {
                    return ToolResult.Error("A test run is already in progress", new JObject
                    {
                        ["job_id"] = existing.Id,
                        ["status"] = existing.Status
                    }, "test_in_progress");
                }
            }
            if (IsTestRunnerBusy())
            {
                return ToolResult.Error("A test run is already in progress", new JObject
                {
                    ["status"] = "running",
                    ["source"] = "unity_test_runner"
                }, "test_in_progress");
            }
            string[] testNames = ToolHelpers.GetStringArray(args, "test_names") ?? ToolHelpers.GetStringArray(args, "testNames");
            string[] categoryNames = ToolHelpers.GetStringArray(args, "category_names") ?? ToolHelpers.GetStringArray(args, "categoryNames") ?? ToolHelpers.GetStringArray(args, "group_names");
            string[] assemblyNames = ToolHelpers.GetStringArray(args, "assembly_names") ?? ToolHelpers.GetStringArray(args, "assemblyNames");
            var filter = new Filter
            {
                testMode = testMode
            };
            if (testNames != null && testNames.Length > 0)
            {
                filter.testNames = testNames;
            }
            if (categoryNames != null && categoryNames.Length > 0)
            {
                filter.categoryNames = categoryNames;
            }
            if (assemblyNames != null && assemblyNames.Length > 0)
            {
                filter.assemblyNames = assemblyNames;
            }
            var settings = new ExecutionSettings
            {
                filters = new[] { filter }
            };
            JobRecord job = host.Jobs.Create("tests");
            host.Jobs.Update(job.Id, "queued", "Test run queued", new JObject
            {
                ["mode"] = testMode.ToString(),
                ["testNames"] = testNames != null ? new JArray(testNames.Cast<object>().ToArray()) : null,
                ["categoryNames"] = categoryNames != null ? new JArray(categoryNames.Cast<object>().ToArray()) : null,
                ["assemblyNames"] = assemblyNames != null ? new JArray(assemblyNames.Cast<object>().ToArray()) : null
            });
            TestRunnerApi api = ScriptableObject.CreateInstance<TestRunnerApi>();
            TestRunCallbacks callbacks = null;
            callbacks = new TestRunCallbacks(host.Jobs, job.Id, delegate
            {
                try
                {
                    api.UnregisterCallbacks(callbacks);
                }
                catch
                {
                }
                if (api != null)
                {
                    UnityEngine.Object.DestroyImmediate(api);
                }
            });
            try
            {
                api.RegisterCallbacks(callbacks);
                api.Execute(settings);
            }
            catch (Exception ex)
            {
                try
                {
                    api.UnregisterCallbacks(callbacks);
                }
                catch
                {
                }
                UnityEngine.Object.DestroyImmediate(api);
                JObject errorData = ToolHelpers.SerializeException(ex);
                host.Jobs.Update(job.Id, "failed", "Failed to start test run: " + ex.Message, errorData);
                return ToolResult.Error("Failed to start test run: " + ex.Message, new JObject
                {
                    ["job_id"] = job.Id,
                    ["exception"] = errorData
                }, "test_runner_error");
            }
            return ToolResult.Success("Test run started", new JObject
            {
                ["job_id"] = job.Id,
                ["status"] = "queued",
                ["mode"] = testMode.ToString(),
                ["filters"] = new JObject
                {
                    ["test_names"] = testNames != null ? new JArray(testNames.Cast<object>().ToArray()) : new JArray(),
                    ["category_names"] = categoryNames != null ? new JArray(categoryNames.Cast<object>().ToArray()) : new JArray(),
                    ["assembly_names"] = assemblyNames != null ? new JArray(assemblyNames.Cast<object>().ToArray()) : new JArray()
                },
                ["hint"] = "Poll get_test_job with job_id"
            });
        }

        public static JObject run_tests_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Start an EditMode or PlayMode test run and return a job_id.",
                new[] { "run" },
                ToolSchemaBuilder.Prop("mode", ToolSchemaBuilder.String("EditMode or PlayMode (default EditMode)")),
                ToolSchemaBuilder.Prop("test_names", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Test name filter (full name or substring)"), "Test names")),
                ToolSchemaBuilder.Prop("category_names", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Category name filter"), "Test categories")),
                ToolSchemaBuilder.Prop("assembly_names", ToolSchemaBuilder.Array(ToolSchemaBuilder.String("Assembly name filter"), "Test assemblies")));
        }

        [McpTool("get_test_job", Description = "Get the status, counts and failure details of a test run job.", Groups = new[] { "testing" })]
        public static JObject get_test_job(JObject args, McpToolContext ctx)
        {
            McpServerHost host = ctx != null && ctx.Host != null ? ctx.Host : McpServerHost.Instance;
            if (host == null || host.Jobs == null)
            {
                return ToolResult.Error("Server is not initialized", null, "not_ready");
            }
            string jobId = ToolArgs.GetString(args, "job_id", ToolArgs.GetString(args, "jobId", ToolArgs.GetString(args, "id", null)));
            if (string.IsNullOrEmpty(jobId))
            {
                return ToolResult.Error("Missing required argument: job_id", null, "invalid_params");
            }
            JobRecord record = host.Jobs.Get(jobId);
            if (record == null)
            {
                return ToolResult.Error("Test job not found: " + jobId, new JObject { ["job_id"] = jobId }, "not_found");
            }
            JObject data = record.ToJson();
            bool finished = record.Status == "succeeded" || record.Status == "failed" || record.Status == "cancelled";
            data["finished"] = finished;
            return ToolResult.Success("Test job " + record.Status, data);
        }

        public static JObject get_test_job_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Get a test job status", ToolSchemaBuilder.Prop("job_id", ToolSchemaBuilder.String("Job id returned by run_tests"))),
                "job_id");
        }

        private static bool IsTestRunnerBusy()
        {
            try
            {
                MethodInfo isRunActive = typeof(TestRunnerApi).GetMethod("IsRunActive", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (isRunActive != null)
                {
                    object active = isRunActive.Invoke(null, null);
                    if (active is bool && (bool)active)
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            try
            {
                Type runDataType = typeof(TestRunnerApi).Assembly.GetType("UnityEditor.TestTools.TestRunner.CommandLineTest.RunData", false);
                if (runDataType != null)
                {
                    PropertyInfo instanceProp = runDataType.GetProperty("instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    FieldInfo isRunningField = runDataType.GetField("isRunning", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    object instance = instanceProp != null ? instanceProp.GetValue(null, null) : null;
                    if (instance != null && isRunningField != null)
                    {
                        object running = isRunningField.GetValue(instance);
                        if (running is bool && (bool)running)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool TryParseTestMode(string mode, out TestMode testMode)
        {
            testMode = TestMode.EditMode;
            if (string.IsNullOrEmpty(mode))
            {
                return true;
            }
            switch (mode.Trim().ToLowerInvariant())
            {
                case "editmode":
                case "edit":
                case "editor":
                    testMode = TestMode.EditMode;
                    return true;
                case "playmode":
                case "play":
                case "player":
                    testMode = TestMode.PlayMode;
                    return true;
                default:
                    return false;
            }
        }
    }
}
