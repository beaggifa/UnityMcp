using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace UnityMcp.Relay
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            RelayOptions options = RelayOptions.Parse(args, Environment.GetEnvironmentVariable);
            if (options.ShowHelp)
            {
                Console.Out.Write(RelayOptions.HelpText);
                Console.Out.Flush();
                return 0;
            }
            if (options.ShowVersion)
            {
                Console.Out.WriteLine(RelayOptions.VersionText);
                Console.Out.Flush();
                return 0;
            }
            if (!options.Valid)
            {
                Console.Error.WriteLine("unity-mcp-relay: " + options.Error);
                Console.Error.WriteLine("Run with --help for usage.");
                return 2;
            }
            string cacheDirectoryOverride = Environment.GetEnvironmentVariable("UNITY_MCP_RELAY_CACHE_DIR");
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var output = new StdioOutput(Console.OpenStandardOutput());
            using (var engine = new RelayEngine(
                options,
                input,
                output,
                string.IsNullOrEmpty(cacheDirectoryOverride) ? null : cacheDirectoryOverride,
                delegate(string message) { Console.Error.WriteLine(message); }))
            {
                await engine.RunAsync().ConfigureAwait(false);
            }
            return 0;
        }
    }
}
