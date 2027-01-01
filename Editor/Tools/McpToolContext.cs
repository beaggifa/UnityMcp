using System;
using System.Threading;

namespace UnityMcp.Editor
{
    public sealed class McpToolContext
    {
        public string SessionId;
        public string ProtocolVersion;
        public string RequestId;
        public CancellationToken CancellationToken;
        public McpServerHost Host;
        public Action<double?, double?, string> ProgressSink;

        public void ReportProgress(double? progress, double? total, string message)
        {
            if (ProgressSink != null)
            {
                try
                {
                    ProgressSink(progress, total, message);
                }
                catch
                {
                }
            }
        }
    }
}
