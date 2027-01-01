using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public sealed class McpServerSettings
    {
        public const int DefaultPort = 8765;
        public const int MaxPort = 8799;

        public int Port = DefaultPort;
        public bool AutoStart = true;
        public string Token = string.Empty;
        public bool RequireAuth = false;
        public bool RequireApproval = false;
        public string AssetGenEndpoint = string.Empty;
        public string AssetGenModel = string.Empty;
        public string AssetGenApiKey = string.Empty;
        public string RelayPath = string.Empty;
        public List<string> DisabledTools = new List<string>();
        public List<string> DisabledGroups = new List<string>();

        public static string ProjectKey
        {
            get
            {
                string path = Application.dataPath ?? "unknown";
                ulong hash = 1469598103934665603UL;
                byte[] bytes = Encoding.UTF8.GetBytes(path.ToLowerInvariant());
                for (int i = 0; i < bytes.Length; i++)
                {
                    hash ^= bytes[i];
                    hash *= 1099511628211UL;
                }
                return hash.ToString("x16");
            }
        }

        private static string PrefKey
        {
            get { return "UnityMcp." + ProjectKey + ".Settings"; }
        }

        public static string GenerateToken()
        {
            byte[] bytes = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static McpServerSettings Load()
        {
            McpServerSettings settings = null;
            try
            {
                string json = EditorPrefs.GetString(PrefKey, string.Empty);
                if (!string.IsNullOrEmpty(json))
                {
                    settings = JsonConvert.DeserializeObject<McpServerSettings>(json);
                }
            }
            catch (Exception ex)
            {
                McpLog.Warn("settings", "Failed to load settings, using defaults: " + ex.Message);
            }
            if (settings == null)
            {
                settings = new McpServerSettings();
            }
            settings.Normalize();
            if (string.IsNullOrEmpty(settings.Token))
            {
                settings.Token = GenerateToken();
                settings.Save();
            }
            return settings;
        }

        public void Normalize()
        {
            if (Port < 1024 || Port > 65535)
            {
                Port = DefaultPort;
            }
            if (Token == null)
            {
                Token = string.Empty;
            }
            if (RelayPath == null)
            {
                RelayPath = string.Empty;
            }
            if (DisabledTools == null)
            {
                DisabledTools = new List<string>();
            }
            if (DisabledGroups == null)
            {
                DisabledGroups = new List<string>();
            }
        }

        public void Save()
        {
            Normalize();
            try
            {
                EditorPrefs.SetString(PrefKey, JsonConvert.SerializeObject(this));
            }
            catch (Exception ex)
            {
                McpLog.Warn("settings", "Failed to save settings: " + ex.Message);
            }
        }

        public void RegenerateToken()
        {
            Token = GenerateToken();
            Save();
        }

        public bool IsGroupEnabled(string group)
        {
            return string.IsNullOrEmpty(group) || !DisabledGroups.Contains(group);
        }

        public bool IsToolEnabled(string tool)
        {
            return string.IsNullOrEmpty(tool) || !DisabledTools.Contains(tool);
        }

        public void SetGroupEnabled(string group, bool enabled)
        {
            if (string.IsNullOrEmpty(group))
            {
                return;
            }
            if (enabled)
            {
                DisabledGroups.Remove(group);
            }
            else if (!DisabledGroups.Contains(group))
            {
                DisabledGroups.Add(group);
            }
            Save();
        }

        public void SetToolEnabled(string tool, bool enabled)
        {
            if (string.IsNullOrEmpty(tool))
            {
                return;
            }
            if (enabled)
            {
                DisabledTools.Remove(tool);
            }
            else if (!DisabledTools.Contains(tool))
            {
                DisabledTools.Add(tool);
            }
            Save();
        }
    }
}
