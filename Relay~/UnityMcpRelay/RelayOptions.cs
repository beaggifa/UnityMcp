using System;
using System.Globalization;
using System.Reflection;

namespace UnityMcp.Relay
{
    /// <summary>Command line options for the stdio-to-HTTP relay.</summary>
    public sealed class RelayOptions
    {
        public const int DefaultPort = 8765;
        public const int DefaultRetrySeconds = 30;
        public const string TokenEnvironmentVariable = "UNITY_MCP_TOKEN";

        public string Url = string.Empty;
        public string ProjectPath = string.Empty;
        public int Port = DefaultPort;
        public string Token = string.Empty;
        public int RetrySeconds = DefaultRetrySeconds;
        public bool UseCache = true;
        public bool ShowHelp;
        public bool ShowVersion;
        public bool Valid = true;
        public string Error = string.Empty;

        public static RelayOptions Parse(string[] args, Func<string, string> getEnvironmentVariable)
        {
            var options = new RelayOptions();
            if (getEnvironmentVariable != null)
            {
                string envToken = getEnvironmentVariable(TokenEnvironmentVariable);
                if (!string.IsNullOrEmpty(envToken))
                {
                    options.Token = envToken;
                }
            }
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i] ?? string.Empty;
                    string name = arg;
                    string inline = null;
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        int eq = arg.IndexOf('=');
                        if (eq > 0)
                        {
                            name = arg.Substring(0, eq);
                            inline = arg.Substring(eq + 1);
                        }
                    }
                    switch (name)
                    {
                        case "--help":
                        case "-h":
                            options.ShowHelp = true;
                            break;
                        case "--version":
                            options.ShowVersion = true;
                            break;
                        case "--no-cache":
                            options.UseCache = false;
                            break;
                        case "--url":
                            options.Url = TakeValue(options, args, ref i, name, inline);
                            break;
                        case "--project":
                            options.ProjectPath = TakeValue(options, args, ref i, name, inline);
                            break;
                        case "--token":
                            options.Token = TakeValue(options, args, ref i, name, inline);
                            break;
                        case "--port":
                        {
                            string text = TakeValue(options, args, ref i, name, inline);
                            if (text != null)
                            {
                                int port;
                                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
                                {
                                    options.Port = port;
                                }
                                else
                                {
                                    Fail(options, "--port must be an integer");
                                }
                            }
                            break;
                        }
                        case "--retry-seconds":
                        {
                            string text = TakeValue(options, args, ref i, name, inline);
                            if (text != null)
                            {
                                int seconds;
                                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds) && seconds >= 0)
                                {
                                    options.RetrySeconds = seconds;
                                }
                                else
                                {
                                    Fail(options, "--retry-seconds must be a non-negative integer");
                                }
                            }
                            break;
                        }
                        default:
                            Fail(options, "unknown option: " + arg);
                            break;
                    }
                }
            }
            if (!string.IsNullOrEmpty(options.Url) && !IsHttpUrl(options.Url))
            {
                Fail(options, "--url must be an absolute http or https URL");
            }
            if (options.Port < 1 || options.Port > 65535)
            {
                Fail(options, "--port must be between 1 and 65535");
            }
            return options;
        }

        private static string TakeValue(RelayOptions options, string[] args, ref int index, string name, string inline)
        {
            if (inline != null)
            {
                return inline;
            }
            if (index + 1 >= args.Length)
            {
                Fail(options, name + " requires a value");
                return null;
            }
            index++;
            return args[index] ?? string.Empty;
        }

        private static void Fail(RelayOptions options, string message)
        {
            if (options.Valid)
            {
                options.Valid = false;
                options.Error = message;
            }
        }

        private static bool IsHttpUrl(string text)
        {
            Uri uri;
            return Uri.TryCreate(text, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        public static string Version
        {
            get
            {
                Version version = typeof(RelayOptions).Assembly.GetName().Version;
                if (version == null)
                {
                    return "0.0.0";
                }
                return version.Major.ToString(CultureInfo.InvariantCulture)
                    + "." + version.Minor.ToString(CultureInfo.InvariantCulture)
                    + "." + Math.Max(version.Build, 0).ToString(CultureInfo.InvariantCulture);
            }
        }

        public static string VersionText
        {
            get { return "unity-mcp-relay " + Version; }
        }

        public static string HelpText
        {
            get
            {
                return "unity-mcp-relay " + Version + "\n"
                    + "Bridges MCP stdio (one JSON-RPC message per line) to the Unity Editor's Streamable HTTP endpoint.\n"
                    + "\n"
                    + "Usage: unity-mcp-relay [options]\n"
                    + "\n"
                    + "Options:\n"
                    + "  --project <path>        Unity project root; the relay reads <path>/Temp/unity-mcp.json and follows\n"
                    + "                          the live port (re-read on every retry).\n"
                    + "  --url <url>             Explicit endpoint, e.g. http://127.0.0.1:8765/mcp (overrides --project).\n"
                    + "  --port <n>              Fallback port when no discovery file is available (default 8765).\n"
                    + "  --token <token>         Authorization bearer token. Defaults to the " + TokenEnvironmentVariable + " env var.\n"
                    + "  --retry-seconds <n>     Retry window for unreachable/compiling/busy Editor (default 30).\n"
                    + "  --no-cache              Disable the offline cache for initialize / tools/list.\n"
                    + "  --version               Print the relay version.\n"
                    + "  --help, -h              Print this help.\n";
            }
        }
    }
}
