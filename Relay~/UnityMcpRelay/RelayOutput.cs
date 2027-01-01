using System.IO;
using System.Text;

namespace UnityMcp.Relay
{
    /// <summary>Line-oriented JSON-RPC output (stdout for the relay process, collectors in tests).</summary>
    public interface IRelayOutput
    {
        void WriteLine(string line);
    }

    /// <summary>Writes one JSON-RPC message per line to stdout as UTF-8 without BOM, using '\n' line endings.</summary>
    public sealed class StdioOutput : IRelayOutput
    {
        private readonly TextWriter _writer;
        private readonly object _sync = new object();

        public StdioOutput(Stream stream)
        {
            _writer = new StreamWriter(stream, new UTF8Encoding(false));
        }

        public void WriteLine(string line)
        {
            lock (_sync)
            {
                _writer.Write(line);
                _writer.Write('\n');
                _writer.Flush();
            }
        }
    }
}
