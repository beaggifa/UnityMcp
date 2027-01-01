using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace UnityMcp.Relay
{
    /// <summary>
    /// Disk cache for offline answers (initialize result and tools/list result only, never tools/call).
    /// Entries expire after <see cref="Ttl"/>; the cache is keyed by endpoint/project so different projects do not mix.
    /// </summary>
    public sealed class RelayCache
    {
        public static readonly TimeSpan Ttl = TimeSpan.FromDays(7);

        private readonly string _filePath;
        private readonly object _sync = new object();

        public RelayCache(string directory, string key)
        {
            if (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(key))
            {
                _filePath = Path.Combine(directory, Hash(key) + ".json");
            }
        }

        public bool Enabled
        {
            get { return !string.IsNullOrEmpty(_filePath); }
        }

        public string FilePath
        {
            get { return _filePath; }
        }

        public static string DefaultDirectory()
        {
            if (OperatingSystem.IsWindows())
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                {
                    return Path.Combine(local, "unity-mcp-relay", "cache");
                }
            }
            else
            {
                string xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
                if (!string.IsNullOrEmpty(xdg))
                {
                    return Path.Combine(xdg, "unity-mcp-relay", "cache");
                }
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                {
                    return Path.Combine(home, ".cache", "unity-mcp-relay", "cache");
                }
            }
            return Path.Combine(Path.GetTempPath(), "unity-mcp-relay-cache");
        }

        public static string Key(RelayOptions options)
        {
            if (options == null)
            {
                return "default";
            }
            if (!string.IsNullOrEmpty(options.ProjectPath))
            {
                try
                {
                    return "project:" + Path.GetFullPath(options.ProjectPath).ToLowerInvariant();
                }
                catch
                {
                    return "project:" + options.ProjectPath;
                }
            }
            if (!string.IsNullOrEmpty(options.Url))
            {
                return "url:" + options.Url;
            }
            return "port:" + options.Port.ToString(CultureInfo.InvariantCulture);
        }

        public static string Hash(string text)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty));
            var builder = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
            {
                builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        public string LoadInitialize()
        {
            return LoadPart("initialize");
        }

        public string LoadToolsList()
        {
            return LoadPart("toolsList");
        }

        public void SaveInitialize(string resultJson)
        {
            SavePart("initialize", resultJson);
        }

        public void SaveToolsList(string resultJson)
        {
            SavePart("toolsList", resultJson);
        }

        private string LoadPart(string name)
        {
            if (!Enabled)
            {
                return null;
            }
            lock (_sync)
            {
                try
                {
                    if (!File.Exists(_filePath))
                    {
                        return null;
                    }
                    JsonObject root = JsonNode.Parse(File.ReadAllText(_filePath)) as JsonObject;
                    JsonObject part = root == null ? null : root[name] as JsonObject;
                    if (part == null)
                    {
                        return null;
                    }
                    string savedAt = part["savedAtUtc"] == null ? null : part["savedAtUtc"].GetValue<string>();
                    DateTime saved;
                    if (!TryParseUtc(savedAt, out saved))
                    {
                        return null;
                    }
                    DateTime now = DateTime.UtcNow;
                    if (now - saved > Ttl || saved > now.AddMinutes(5))
                    {
                        return null;
                    }
                    JsonNode result = part["result"];
                    return result == null ? null : result.ToJsonString();
                }
                catch
                {
                    return null;
                }
            }
        }

        private void SavePart(string name, string resultJson)
        {
            if (!Enabled || string.IsNullOrEmpty(resultJson))
            {
                return;
            }
            lock (_sync)
            {
                try
                {
                    JsonNode parsed;
                    try
                    {
                        parsed = JsonNode.Parse(resultJson);
                    }
                    catch
                    {
                        return;
                    }
                    if (parsed == null)
                    {
                        return;
                    }
                    JsonObject root = null;
                    if (File.Exists(_filePath))
                    {
                        try
                        {
                            root = JsonNode.Parse(File.ReadAllText(_filePath)) as JsonObject;
                        }
                        catch
                        {
                        }
                    }
                    root = root ?? new JsonObject();
                    root["version"] = 1;
                    root[name] = new JsonObject
                    {
                        ["savedAtUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                        ["result"] = parsed
                    };
                    string directory = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    string temp = _filePath + ".tmp";
                    File.WriteAllText(temp, root.ToJsonString());
                    File.Move(temp, _filePath, true);
                }
                catch
                {
                }
            }
        }

        private static bool TryParseUtc(string text, out DateTime utc)
        {
            utc = DateTime.MinValue;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            DateTime parsed;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
            {
                return false;
            }
            utc = parsed.Kind == DateTimeKind.Local ? parsed.ToUniversalTime() : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
        }
    }
}
