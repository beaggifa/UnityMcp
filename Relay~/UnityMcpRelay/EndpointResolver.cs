using System;
using System.IO;
using System.Text.Json;

namespace UnityMcp.Relay
{
    /// <summary>
    /// Resolves the upstream /mcp endpoint: explicit --url first, then the project's Temp/unity-mcp.json,
    /// then the fallback port. The discovery file is re-read on every call so port changes are followed.
    /// </summary>
    public sealed class EndpointResolver
    {
        private readonly RelayOptions _options;
        private readonly object _sync = new object();
        private string _current;

        public EndpointResolver(RelayOptions options)
        {
            _options = options ?? new RelayOptions();
            if (!string.IsNullOrEmpty(_options.Url))
            {
                _current = _options.Url;
            }
        }

        public string Resolve()
        {
            if (!string.IsNullOrEmpty(_options.Url))
            {
                return _options.Url;
            }
            string discovered = string.IsNullOrEmpty(_options.ProjectPath) ? null : ReadDiscovery(_options.ProjectPath);
            lock (_sync)
            {
                if (!string.IsNullOrEmpty(discovered))
                {
                    _current = discovered;
                }
                else if (string.IsNullOrEmpty(_current))
                {
                    _current = FallbackUrl();
                }
                return _current;
            }
        }

        public string FallbackUrl()
        {
            return "http://127.0.0.1:" + _options.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/mcp";
        }

        public static string ReadDiscovery(string projectPath)
        {
            try
            {
                string root = Path.GetFullPath(projectPath);
                string file = Path.Combine(root, "Temp", "unity-mcp.json");
                if (!File.Exists(file))
                {
                    return null;
                }
                string text = File.ReadAllText(file);
                using (JsonDocument document = JsonDocument.Parse(text))
                {
                    JsonElement rootElement = document.RootElement;
                    if (rootElement.ValueKind != JsonValueKind.Object)
                    {
                        return null;
                    }
                    JsonElement endpoints;
                    if (rootElement.TryGetProperty("endpoints", out endpoints) && endpoints.ValueKind == JsonValueKind.Object)
                    {
                        JsonElement streamable;
                        if (endpoints.TryGetProperty("streamableHttp", out streamable) && streamable.ValueKind == JsonValueKind.String)
                        {
                            string url = streamable.GetString();
                            Uri uri;
                            if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out uri)
                                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                            {
                                return url;
                            }
                        }
                    }
                    JsonElement portElement;
                    int port;
                    if (rootElement.TryGetProperty("port", out portElement) && portElement.ValueKind == JsonValueKind.Number
                        && portElement.TryGetInt32(out port) && port > 0 && port <= 65535)
                    {
                        return "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/mcp";
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
