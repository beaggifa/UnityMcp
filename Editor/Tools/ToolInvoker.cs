using System;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class ToolInvoker
    {
        public ToolRegistry Registry;
        public McpServerHost Host;

        public JObject Invoke(string name, JObject arguments, McpToolContext context)
        {
            if (Registry == null)
            {
                return ToolResult.Error("Tool registry not initialized", null, "not_ready");
            }
            ToolDescriptor descriptor;
            if (!Registry.TryGet(name, out descriptor))
            {
                return ToolResult.Error("Unknown tool: " + name, new JObject { ["tool"] = name }, "tool_not_found");
            }
            if (!Registry.IsEnabled(descriptor))
            {
                return ToolResult.Error("Tool is disabled: " + name, new JObject { ["tool"] = name }, "tool_disabled");
            }
            ToolAvailability availability = descriptor.GetAvailability();
            if (!availability.Available)
            {
                return ToolResult.Error("Tool unavailable: " + name + " (" + availability.Reason + ")",
                    new JObject { ["tool"] = name, ["reason"] = availability.Reason },
                    "tool_unavailable");
            }

            McpToolContext effective = context ?? new McpToolContext();
            if (effective.Host == null)
            {
                effective.Host = Host;
            }
            if (effective.CancellationToken == default(CancellationToken) && Host != null)
            {
                effective.CancellationToken = Host.ShutdownToken;
            }
            JObject normalizedArgs = arguments ?? new JObject();
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                Func<JObject> work = delegate
                {
                    if (effective.CancellationToken.IsCancellationRequested)
                    {
                        return ToolResult.Error("Tool call was cancelled", null, "cancelled");
                    }
                    JObject raw = descriptor.Handler(normalizedArgs, effective);
                    return NormalizeEnvelope(raw);
                };
                int timeoutMs = Math.Max(1, descriptor.TimeoutSeconds) * 1000;
                JObject result = MainThreadDispatcher.RunOnMainThread(work, timeoutMs, effective.CancellationToken);
                watch.Stop();
                bool ok = ToolResult.IsSuccess(result);
                descriptor.LastCalledUtc = DateTime.UtcNow;
                descriptor.LastCallSucceeded = ok;
                McpLog.Add(ok ? "INFO" : "WARN", "tool", result.Value<string>("message") ?? string.Empty, name, watch.Elapsed.TotalMilliseconds, ok ? "ok" : "error");
                return result;
            }
            catch (TimeoutException)
            {
                watch.Stop();
                McpLog.Add("WARN", "tool", "Timed out", name, watch.Elapsed.TotalMilliseconds, "timeout");
                return ToolResult.Error("Tool timed out: " + name, null, "timeout");
            }
            catch (OperationCanceledException)
            {
                watch.Stop();
                McpLog.Add("WARN", "tool", "Cancelled", name, watch.Elapsed.TotalMilliseconds, "cancelled");
                return ToolResult.Error("Tool call was cancelled: " + name, null, "cancelled");
            }
            catch (Exception ex)
            {
                watch.Stop();
                McpLog.Add("WARN", "tool", ex.Message, name, watch.Elapsed.TotalMilliseconds, "exception");
                return ToolResult.Error(ex.Message, new JObject
                {
                    ["exception"] = ex.GetType().FullName,
                    ["detail"] = Truncate(ex.ToString(), 4000)
                }, "exception");
            }
        }

        public static JObject NormalizeEnvelope(JObject raw)
        {
            if (raw == null)
            {
                return ToolResult.Error("Tool returned no result");
            }
            JObject result = raw;
            if (result["success"] == null || result["success"].Type != JTokenType.Boolean)
            {
                result["success"] = true;
            }
            if (result["message"] == null)
            {
                result["message"] = string.Empty;
            }
            if (result["data"] == null)
            {
                result["data"] = JValue.CreateNull();
            }
            return result;
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max) + "...";
        }
    }
}
