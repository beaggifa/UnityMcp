using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Editor
{
    public sealed class Router
    {
        public Func<HttpRequest, CancellationToken, Task<HttpResponse>> McpHandler;
        public Func<HttpRequest, CancellationToken, Task<HttpResponse>> LegacySseGetHandler;
        public Func<HttpRequest, CancellationToken, Task<HttpResponse>> LegacyMessagesHandler;
        public Func<string> TokenProvider;
        public Func<bool> RequireAuthProvider;
        public Func<int> PortProvider;

        private static readonly string[] RouteNames = { "mcp", "sse", "messages" };

        public async Task<HttpResponse> RouteAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Stopwatch watch = Stopwatch.StartNew();
            HttpResponse response = await RouteCoreAsync(request, cancellationToken).ConfigureAwait(false);
            watch.Stop();
            string logPath = "/" + (request.Path ?? string.Empty).Trim('/').Split('/')[0];
            McpLog.Add(response.StatusCode >= 400 ? "WARN" : "INFO", "http", request.Method + " " + logPath, null, watch.Elapsed.TotalMilliseconds, response.StatusCode.ToString());
            return response;
        }

        private async Task<HttpResponse> RouteCoreAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            string hostError = ValidateHost(request);
            if (hostError != null)
            {
                return Error(403, hostError);
            }
            string originError = ValidateOrigin(request);
            if (originError != null)
            {
                return Error(403, originError);
            }

            string path = request.Path ?? "/";
            string trimmed = path.Trim('/');
            string[] segments = trimmed.Length == 0 ? new string[0] : trimmed.Split('/');
            if (segments.Length == 0 || segments.Length > 2 || Array.IndexOf(RouteNames, segments[0]) < 0)
            {
                return Error(404, "Not found");
            }

            string route = segments[0];
            string pathToken = segments.Length > 1 ? segments[1] : null;

            if (request.Method == "OPTIONS")
            {
                return Error(405, "Method not allowed");
            }

            if (RequireAuthProvider != null && RequireAuthProvider())
            {
                string authError = ValidateToken(request, pathToken);
                if (authError != null)
                {
                    HttpResponse unauthorized = Error(401, authError);
                    unauthorized.Headers["WWW-Authenticate"] = "Bearer";
                    return unauthorized;
                }
            }

            if (route == "mcp")
            {
                if (request.Method == "POST" || request.Method == "GET" || request.Method == "DELETE")
                {
                    if (McpHandler == null)
                    {
                        return Error(503, "MCP handler not ready");
                    }
                    return await McpHandler(request, cancellationToken).ConfigureAwait(false);
                }
                return MethodNotAllowed("POST, GET, DELETE");
            }

            if (route == "sse")
            {
                if (request.Method == "GET")
                {
                    if (LegacySseGetHandler == null)
                    {
                        return Error(503, "SSE handler not ready");
                    }
                    return await LegacySseGetHandler(request, cancellationToken).ConfigureAwait(false);
                }
                return MethodNotAllowed("GET");
            }

            if (route == "messages")
            {
                if (request.Method == "POST")
                {
                    if (LegacyMessagesHandler == null)
                    {
                        return Error(503, "Messages handler not ready");
                    }
                    return await LegacyMessagesHandler(request, cancellationToken).ConfigureAwait(false);
                }
                return MethodNotAllowed("POST");
            }

            return Error(404, "Not found");
        }

        private static HttpResponse MethodNotAllowed(string allow)
        {
            HttpResponse response = Error(405, "Method not allowed");
            response.Headers["Allow"] = allow;
            return response;
        }

        private static HttpResponse Error(int status, string message)
        {
            var body = new JObject
            {
                ["error"] = message
            };
            return HttpResponse.Json(status, body);
        }

        private string ValidateHost(HttpRequest request)
        {
            string host = request.GetHeader("Host");
            if (string.IsNullOrEmpty(host))
            {
                return "Missing Host header";
            }
            string hostName;
            string portText;
            if (!SplitHostPort(host.Trim(), out hostName, out portText))
            {
                return "Invalid Host header";
            }
            bool allowedHost = string.Equals(hostName, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(hostName, "localhost", StringComparison.OrdinalIgnoreCase);
            if (!allowedHost)
            {
                return "Host not allowed";
            }
            int port;
            if (!int.TryParse(portText, out port) || port != PortProvider())
            {
                return "Host port mismatch";
            }
            return null;
        }

        internal static bool SplitHostPort(string host, out string hostName, out string portText)
        {
            hostName = host;
            portText = string.Empty;
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int close = host.IndexOf(']');
                if (close < 0)
                {
                    return false;
                }
                hostName = host.Substring(0, close + 1);
                if (close + 1 < host.Length)
                {
                    if (host[close + 1] != ':')
                    {
                        return false;
                    }
                    portText = host.Substring(close + 2);
                }
                return true;
            }
            int colon = host.LastIndexOf(':');
            if (colon < 0)
            {
                hostName = host;
                portText = string.Empty;
                return true;
            }
            hostName = host.Substring(0, colon);
            portText = host.Substring(colon + 1);
            return hostName.Length > 0;
        }

        private string ValidateOrigin(HttpRequest request)
        {
            string origin = request.GetHeader("Origin");
            if (string.IsNullOrEmpty(origin))
            {
                return null;
            }
            Uri uri;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out uri))
            {
                return "Invalid Origin";
            }
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                return "Origin not allowed";
            }
            bool loopback = string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
            if (!loopback || uri.Port != PortProvider())
            {
                return "Origin not allowed";
            }
            return null;
        }

        private string ValidateToken(HttpRequest request, string pathToken)
        {
            string expected = TokenProvider == null ? null : TokenProvider();
            if (string.IsNullOrEmpty(expected))
            {
                return "Server token not configured";
            }
            string headerToken = request.GetBearerToken();
            if (!string.IsNullOrEmpty(headerToken) && !FixedTimeEquals(headerToken, expected))
            {
                return "Invalid token";
            }
            if (!string.IsNullOrEmpty(pathToken) && !FixedTimeEquals(pathToken, expected))
            {
                return "Invalid token";
            }
            if (string.IsNullOrEmpty(headerToken) && string.IsNullOrEmpty(pathToken))
            {
                return "Missing token";
            }
            return null;
        }

        internal static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            byte[] left = Encoding.UTF8.GetBytes(a);
            byte[] right = Encoding.UTF8.GetBytes(b);
            if (left.Length != right.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < left.Length; i++)
            {
                diff |= left[i] ^ right[i];
            }
            return diff == 0;
        }
    }
}
