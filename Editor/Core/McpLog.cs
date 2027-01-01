using System;
using System.Collections.Generic;

namespace UnityMcp.Editor
{
    public sealed class McpLogEntry
    {
        public DateTime TimestampUtc;
        public string Level;
        public string Category;
        public string Message;
        public string Method;
        public double DurationMs;
        public string Status;

        public string ToDisplayString()
        {
            string time = TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
            string suffix = string.IsNullOrEmpty(Method) ? string.Empty : " [" + Method + "]";
            if (DurationMs > 0)
            {
                suffix += " (" + DurationMs.ToString("0.0") + " ms)";
            }
            if (!string.IsNullOrEmpty(Status))
            {
                suffix += " " + Status;
            }
            return time + " " + Level + " " + Category + suffix + ": " + Message;
        }
    }

    public static class McpLog
    {
        private const int Capacity = 800;
        private static readonly object Sync = new object();
        private static readonly List<McpLogEntry> Entries = new List<McpLogEntry>();
        private static long _sequence;

        public static long Sequence
        {
            get { return System.Threading.Interlocked.Read(ref _sequence); }
        }

        public static void Info(string category, string message)
        {
            Add("INFO", category, message, null, 0, null);
        }

        public static void Warn(string category, string message)
        {
            Add("WARN", category, message, null, 0, null);
        }

        public static void Error(string category, string message)
        {
            Add("ERROR", category, message, null, 0, null);
        }

        public static void Add(string level, string category, string message, string method, double durationMs, string status)
        {
            var entry = new McpLogEntry
            {
                TimestampUtc = DateTime.UtcNow,
                Level = level ?? "INFO",
                Category = category ?? "server",
                Message = message ?? string.Empty,
                Method = method,
                DurationMs = durationMs,
                Status = status
            };
            lock (Sync)
            {
                Entries.Add(entry);
                if (Entries.Count > Capacity)
                {
                    Entries.RemoveRange(0, Entries.Count - Capacity);
                }
                _sequence++;
            }
        }

        public static List<McpLogEntry> Snapshot(int max)
        {
            lock (Sync)
            {
                if (max <= 0 || max >= Entries.Count)
                {
                    return new List<McpLogEntry>(Entries);
                }
                return Entries.GetRange(Entries.Count - max, max);
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Entries.Clear();
                _sequence++;
            }
        }
    }
}
