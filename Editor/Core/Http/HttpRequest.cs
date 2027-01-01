using System;
using System.Collections.Generic;
using System.Text;

namespace UnityMcp.Editor
{
    public sealed class HttpRequest
    {
        public string Method;
        public string Target;
        public string Path;
        public string Version;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] BodyBytes = new byte[0];
        public bool KeepAlive;

        public string BodyText
        {
            get { return BodyBytes == null || BodyBytes.Length == 0 ? string.Empty : Encoding.UTF8.GetString(BodyBytes); }
        }

        public string GetHeader(string name)
        {
            string value;
            return Headers.TryGetValue(name, out value) ? value : null;
        }

        public string GetQuery(string name)
        {
            string value;
            return Query.TryGetValue(name, out value) ? value : null;
        }

        public string GetBearerToken()
        {
            string auth = GetHeader("Authorization");
            if (string.IsNullOrEmpty(auth))
            {
                return null;
            }
            const string prefix = "Bearer ";
            if (auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return auth.Substring(prefix.Length).Trim();
            }
            return null;
        }
    }
}
