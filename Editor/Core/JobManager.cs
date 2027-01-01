using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityMcp.Editor
{
    public sealed class JobRecord
    {
        public string Id;
        public string Kind;
        public string Status;
        public string Message;
        public JToken Result;
        public DateTime CreatedUtc;
        public DateTime UpdatedUtc;
        public DateTime? CompletedUtc;

        public JObject ToJson()
        {
            return new JObject
            {
                ["job_id"] = Id,
                ["kind"] = Kind,
                ["status"] = Status,
                ["message"] = Message ?? string.Empty,
                ["result"] = Result ?? JValue.CreateNull(),
                ["created_at"] = CreatedUtc.ToString("o"),
                ["updated_at"] = UpdatedUtc.ToString("o"),
                ["completed_at"] = CompletedUtc.HasValue ? (JToken)new JValue(CompletedUtc.Value.ToString("o")) : JValue.CreateNull()
            };
        }
    }

    /// <summary>Asynchronous job registry used by testing, build, and other long-running tools.</summary>
    public sealed class JobManager
    {
        private readonly ConcurrentDictionary<string, JobRecord> _jobs = new ConcurrentDictionary<string, JobRecord>();
        private readonly object _sync = new object();

        public JobRecord Create(string kind)
        {
            var record = new JobRecord
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 16),
                Kind = kind,
                Status = "queued",
                Message = string.Empty,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            _jobs[record.Id] = record;
            Persist();
            return record;
        }

        public JobRecord Get(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            JobRecord record;
            return _jobs.TryGetValue(id, out record) ? record : null;
        }

        public void Update(string id, string status, string message, JToken result)
        {
            JobRecord record;
            if (!_jobs.TryGetValue(id, out record))
            {
                return;
            }
            lock (_sync)
            {
                if (status != null)
                {
                    record.Status = status;
                }
                if (message != null)
                {
                    record.Message = message;
                }
                if (result != null)
                {
                    record.Result = result;
                }
                record.UpdatedUtc = DateTime.UtcNow;
                if (record.Status == "succeeded" || record.Status == "failed" || record.Status == "cancelled")
                {
                    if (!record.CompletedUtc.HasValue)
                    {
                        record.CompletedUtc = DateTime.UtcNow;
                    }
                }
            }
            Persist();
        }

        public List<JobRecord> List()
        {
            return _jobs.Values.OrderByDescending(j => j.CreatedUtc).ToList();
        }

        private void Persist()
        {
            try
            {
                var array = new JArray();
                foreach (JobRecord record in List().Take(20))
                {
                    array.Add(record.ToJson());
                }
                SessionState.SetString("UnityMcp.Jobs." + McpServerSettings.ProjectKey, array.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch
            {
            }
        }
    }
}
