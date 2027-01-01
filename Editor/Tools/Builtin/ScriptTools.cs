using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class ScriptTools
    {
        private const int MaxReadBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        [McpTool("manage_script", Description = "Create, read, update, delete, list and inspect C# scripts under Assets/.", Groups = new[] { "core" })]
        public static JObject manage_script(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create":
                    return CreateScript(args);
                case "read":
                    return ReadScript(args);
                case "write":
                    return WriteScript(args);
                case "update":
                    return UpdateScript(args);
                case "delete":
                    return DeleteScript(args);
                case "list":
                    return ListScripts(args);
                case "get_info":
                    return GetScriptInfo(args);
                case "capabilities":
                    return manage_script_capabilities(args, null);
                case "get_sha":
                    return get_sha(args, null);
                case "find_in_file":
                    return find_in_file(args, null);
                default:
                    return ToolResult.Error("Unknown action for manage_script: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_script_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create, read, write, update, delete, list and inspect C# scripts under Assets/.",
                new[] { "create", "read", "write", "update", "delete", "list", "get_info", "capabilities", "get_sha", "find_in_file" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Script asset path under Assets/, e.g. Assets/Scripts/Player.cs")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder under Assets/ for create (default Assets/Scripts) or list")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Class name for create")),
                ToolSchemaBuilder.Prop("content", ToolSchemaBuilder.String("Full file content for create/write/update")),
                ToolSchemaBuilder.Prop("script_type", ToolSchemaBuilder.String("Template for create", "MonoBehaviour", "ScriptableObject", "PlainClass", "Editor")),
                ToolSchemaBuilder.Prop("namespace", ToolSchemaBuilder.String("Optional namespace for template")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing file on create")),
                ToolSchemaBuilder.Prop("startLine", ToolSchemaBuilder.Integer("1-based inclusive start line for read")),
                ToolSchemaBuilder.Prop("endLine", ToolSchemaBuilder.Integer("1-based inclusive end line for read")),
                ToolSchemaBuilder.Prop("filter", ToolSchemaBuilder.String("Substring filter for list")),
                ToolSchemaBuilder.Prop("recursive", ToolSchemaBuilder.Boolean("Recurse subfolders for list (default true)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for list (default 200)")),
                ToolSchemaBuilder.Prop("pattern", ToolSchemaBuilder.String("Literal text or regular expression for find_in_file")),
                ToolSchemaBuilder.Prop("regex", ToolSchemaBuilder.Boolean("Treat pattern as a regular expression for find_in_file")),
                ToolSchemaBuilder.Prop("ignoreCase", ToolSchemaBuilder.Boolean("Case-insensitive search for find_in_file")),
                ToolSchemaBuilder.Prop("maxResults", ToolSchemaBuilder.Integer("Maximum matches for find_in_file (default 100)")));
        }

        private static JObject WriteScript(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (string.IsNullOrEmpty(assetPath))
            {
                string name = ToolArgs.GetString(args, "name", null);
                string folder = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "folder", "Assets/Scripts"));
                if (!string.IsNullOrEmpty(name) && folder != null)
                {
                    assetPath = folder.TrimEnd('/') + "/" + name + ".cs";
                }
            }
            if (assetPath == null || !assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid script path; must be an Assets/.../*.cs path", null, "invalid_path");
            }
            string content = ToolArgs.GetString(args, "content", null);
            if (content == null)
            {
                return ToolResult.Error("Missing required argument: content", null, "invalid_params");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Script path must be under Assets/", null, "invalid_path");
            }
            bool existed = File.Exists(fullPath);
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                File.WriteAllText(fullPath, content, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to write script: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success(existed ? "Script written: " + assetPath : "Script created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["created"] = !existed,
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["bytes"] = new FileInfo(fullPath).Length,
                ["lineCount"] = CountLines(content)
            });
        }

        private static JObject CreateScript(JObject args)
        {
            string name = ToolArgs.GetString(args, "name", null);
            string pathInput = ToolArgs.GetString(args, "path", null);
            string folder = ToolArgs.GetString(args, "folder", "Assets/Scripts");
            string content = ToolArgs.GetString(args, "content", null);
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            string scriptType = ToolArgs.GetString(args, "script_type", "MonoBehaviour") ?? "MonoBehaviour";
            string ns = ToolArgs.GetString(args, "namespace", null);

            string assetPath;
            if (!string.IsNullOrEmpty(pathInput))
            {
                assetPath = ToolHelpers.NormalizeAssetPath(pathInput);
            }
            else
            {
                if (string.IsNullOrEmpty(name))
                {
                    return ToolResult.Error("Missing required argument: name or path", null, "invalid_params");
                }
                string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets/Scripts" : folder);
                if (normalizedFolder == null)
                {
                    return ToolResult.Error("Invalid folder; must be under Assets/", null, "invalid_path");
                }
                assetPath = normalizedFolder.TrimEnd('/') + "/" + name + ".cs";
            }
            if (assetPath == null || !assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid script path; must be an Assets/.../*.cs path", null, "invalid_path");
            }
            if (string.IsNullOrEmpty(name))
            {
                name = Path.GetFileNameWithoutExtension(assetPath);
            }
            if (!IsValidIdentifier(name))
            {
                return ToolResult.Error("Invalid class name: " + name + " (must be a valid C# identifier)", null, "invalid_params");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Script path must be under Assets/", null, "invalid_path");
            }
            bool exists = File.Exists(fullPath);
            if (exists && !overwrite)
            {
                return ToolResult.Error("Script already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            if (string.IsNullOrEmpty(content))
            {
                content = BuildTemplate(name, scriptType, ns);
            }
            string invalidDeclaredName = FindInvalidDeclaredTypeName(content);
            if (invalidDeclaredName != null)
            {
                return ToolResult.Error("Invalid class name: " + invalidDeclaredName + " (must be a valid C# identifier)", null, "invalid_params");
            }
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                File.WriteAllText(fullPath, content, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to create script: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success(exists ? "Script overwritten: " + assetPath : "Script created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["className"] = name,
                ["scriptType"] = scriptType,
                ["overwritten"] = exists,
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["bytes"] = new FileInfo(fullPath).Length,
                ["lineCount"] = CountLines(content)
            });
        }

        [McpTool("create_script", Description = "Create a new C# script file under Assets/ from a template or explicit content.", Groups = new[] { "core" })]
        public static JObject create_script(JObject args, McpToolContext ctx)
        {
            return CreateScript(args);
        }

        public static JObject create_script_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Create a C# script under Assets/",
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Class name (also used for the file name when path is omitted)")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Explicit Assets/.../*.cs path; overrides folder + name")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder under Assets/ (default Assets/Scripts)")),
                ToolSchemaBuilder.Prop("content", ToolSchemaBuilder.String("Full script content; when omitted a template is generated")),
                ToolSchemaBuilder.Prop("script_type", ToolSchemaBuilder.String("Template type", "MonoBehaviour", "ScriptableObject", "PlainClass", "Editor")),
                ToolSchemaBuilder.Prop("namespace", ToolSchemaBuilder.String("Optional namespace for the generated template")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite an existing script (default false)")));
        }

        private static string BuildTemplate(string name, string scriptType, string ns)
        {
            string body;
            string usings = "using UnityEngine;\n";
            switch ((scriptType ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "monobehaviour":
                case "mono":
                case "":
                    body = "public class " + name + " : MonoBehaviour\n{\n}";
                    break;
                case "scriptableobject":
                    body = "public class " + name + " : ScriptableObject\n{\n}";
                    break;
                case "plainclass":
                case "class":
                    body = "public class " + name + "\n{\n}";
                    break;
                case "editor":
                    usings = "using UnityEditor;\nusing UnityEngine;\n";
                    body = "public class " + name + " : EditorWindow\n{\n}";
                    break;
                default:
                    body = "public class " + name + " : MonoBehaviour\n{\n}";
                    break;
            }
            string indented = string.IsNullOrEmpty(ns)
                ? body
                : "namespace " + ns + "\n{\n" + Indent(body, "    ") + "\n}";
            return usings + "\n" + indented + "\n";
        }

        private static string Indent(string text, string prefix)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = prefix + lines[i];
            }
            return string.Join("\n", lines);
        }

        private static JObject ReadScript(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            var info = new FileInfo(fullPath);
            if (info.Length > MaxReadBytes)
            {
                return ToolResult.Error("File is too large to read (" + info.Length + " bytes; max " + MaxReadBytes + ")", new JObject { ["path"] = assetPath, ["bytes"] = info.Length }, "too_large");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8).Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = text.Length == 0 ? new string[0] : (text.EndsWith("\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1).Split('\n') : text.Split('\n'));
            int totalLines = lines.Length;
            int start = ToolArgs.GetInt(args, "startLine", 1);
            int end = ToolArgs.GetInt(args, "endLine", totalLines);
            if (start < 1)
            {
                start = 1;
            }
            if (end < start || totalLines == 0)
            {
                end = totalLines;
            }
            if (end > totalLines)
            {
                end = totalLines;
            }
            string slice = start <= end && totalLines > 0
                ? string.Join("\n", lines.Skip(start - 1).Take(end - start + 1).ToArray())
                : string.Empty;
            return ToolResult.Success("Read " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["content"] = slice,
                ["startLine"] = totalLines > 0 ? start : 0,
                ["endLine"] = totalLines > 0 ? end : 0,
                ["lineCount"] = totalLines,
                ["bytes"] = info.Length,
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["truncated"] = totalLines > 0 && (start > 1 || end < totalLines)
            });
        }

        private static JObject UpdateScript(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid script path; must be an Assets/.../*.cs path", null, "invalid_path");
            }
            string content = ToolArgs.GetString(args, "content", null);
            if (content == null)
            {
                return ToolResult.Error("Missing required argument: content", null, "invalid_params");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Invalid script path", null, "invalid_path");
            }
            if (!File.Exists(fullPath))
            {
                return ToolResult.Error("Script not found: " + assetPath + " (use create to create a new script)", null, "not_found");
            }
            try
            {
                File.WriteAllText(fullPath, content, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to update script: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success("Script updated: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["bytes"] = new FileInfo(fullPath).Length,
                ["lineCount"] = CountLines(content)
            });
        }

        [McpTool("delete_script", Description = "Delete a script or asset file under Assets/.", Groups = new[] { "core" })]
        public static JObject delete_script(JObject args, McpToolContext ctx)
        {
            return DeleteScript(args);
        }

        public static JObject delete_script_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Delete a file under Assets/",
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Assets/... path of the file to delete")));
        }

        private static JObject DeleteScript(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            bool deleted = AssetDatabase.DeleteAsset(assetPath);
            if (!deleted && File.Exists(fullPath))
            {
                File.Delete(fullPath);
                string meta = fullPath + ".meta";
                if (File.Exists(meta))
                {
                    File.Delete(meta);
                }
                AssetDatabase.Refresh();
                deleted = true;
            }
            return ToolResult.Success(deleted ? "Deleted " + assetPath : "Failed to delete " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["deleted"] = deleted
            });
        }

        private static JObject ListScripts(JObject args)
        {
            string folder = ToolArgs.GetString(args, "folder", "Assets");
            string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets" : folder);
            if (normalizedFolder == null)
            {
                return ToolResult.Error("Invalid folder; must be under Assets/", null, "invalid_path");
            }
            string fullFolder = ToolHelpers.AssetPathToFullPath(normalizedFolder);
            if (fullFolder == null || !Directory.Exists(fullFolder))
            {
                return ToolResult.Error("Folder not found: " + normalizedFolder, null, "not_found");
            }
            string filter = ToolArgs.GetString(args, "filter", null);
            bool recursive = ToolArgs.GetBool(args, "recursive", true);
            int limit = ToolArgs.GetInt(args, "limit", 200);
            if (limit < 1)
            {
                limit = 200;
            }
            if (limit > 2000)
            {
                limit = 2000;
            }
            SearchOption option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
            string[] files = Directory.GetFiles(fullFolder, "*.cs", option);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var items = new JArray();
            int total = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string full = files[i].Replace('\\', '/');
                string assetPath = full.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase) ? full.Substring(projectRoot.Length + 1) : full;
                if (!string.IsNullOrEmpty(filter) && assetPath.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                total++;
                if (items.Count < limit)
                {
                    var info = new FileInfo(files[i]);
                    items.Add(new JObject
                    {
                        ["path"] = assetPath,
                        ["name"] = Path.GetFileName(assetPath),
                        ["bytes"] = info.Length,
                        ["modifiedUtc"] = info.LastWriteTimeUtc.ToString("o")
                    });
                }
            }
            return ToolResult.Success("Found " + total + " script(s)", new JObject
            {
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = total,
                ["truncated"] = total > items.Count,
                ["scripts"] = items
            });
        }

        private static JObject GetScriptInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            var info = new FileInfo(fullPath);
            Match classMatch = Regex.Match(text, @"\bclass\s+(\w+)(?:\s*<[^>{]+>)?(?:\s*:\s*([\w<>,\.\s]+))?");
            var data = new JObject
            {
                ["path"] = assetPath,
                ["fileName"] = Path.GetFileName(assetPath),
                ["exists"] = true,
                ["bytes"] = info.Length,
                ["lineCount"] = CountLines(text),
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["modifiedUtc"] = info.LastWriteTimeUtc.ToString("o"),
                ["className"] = classMatch.Success ? classMatch.Groups[1].Value : null,
                ["baseType"] = classMatch.Success && classMatch.Groups[2].Success ? classMatch.Groups[2].Value.Trim() : null,
                ["isPartial"] = Regex.IsMatch(text, @"\bpartial\s+class\b"),
                ["isMonoBehaviour"] = Regex.IsMatch(text, @":\s*[\w\.]*MonoBehaviour\b"),
                ["isScriptableObject"] = Regex.IsMatch(text, @":\s*[\w\.]*ScriptableObject\b"),
                ["isEditorScript"] = assetPath.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0 || assetPath.StartsWith("Assets/Editor/", StringComparison.OrdinalIgnoreCase),
                ["usesUnityEditor"] = Regex.IsMatch(text, @"\bUnityEditor\b")
            };
            return ToolResult.Success("Script info", data);
        }

        [McpTool("get_sha", Description = "Compute the SHA-256 hash of a file under Assets/.", Groups = new[] { "core" })]
        public static JObject get_sha(JObject args, McpToolContext ctx)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            var info = new FileInfo(fullPath);
            return ToolResult.Success("SHA-256 computed", new JObject
            {
                ["path"] = assetPath,
                ["sha256"] = ToolHelpers.Sha256File(fullPath),
                ["bytes"] = info.Length
            });
        }

        public static JObject get_sha_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Compute the SHA-256 hash of a file under Assets/",
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path under Assets/")));
        }

        [McpTool("find_in_file", Description = "Search a text file under Assets/ for a literal string or regular expression and return line/column matches.", Groups = new[] { "core" })]
        public static JObject find_in_file(JObject args, McpToolContext ctx)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            string pattern = ToolArgs.GetString(args, "pattern", null);
            if (string.IsNullOrEmpty(pattern))
            {
                return ToolResult.Error("Missing required argument: pattern", null, "invalid_params");
            }
            bool useRegex = ToolArgs.GetBool(args, "regex", false);
            bool ignoreCase = ToolArgs.GetBool(args, "ignoreCase", false);
            int maxResults = ToolArgs.GetInt(args, "maxResults", 100);
            if (maxResults < 1)
            {
                maxResults = 100;
            }
            if (maxResults > 1000)
            {
                maxResults = 1000;
            }
            var info = new FileInfo(fullPath);
            if (info.Length > MaxReadBytes)
            {
                return ToolResult.Error("File is too large to search (" + info.Length + " bytes)", null, "too_large");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8).Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = text.Split('\n');
            Regex regex = null;
            if (useRegex)
            {
                RegexOptions options = RegexOptions.Multiline | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                try
                {
                    regex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
                }
                catch (ArgumentException ex)
                {
                    return ToolResult.Error("Invalid regular expression: " + ex.Message, null, "invalid_regex");
                }
            }
            StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var matches = new JArray();
            int total = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int column = -1;
                if (regex != null)
                {
                    try
                    {
                        Match match = regex.Match(line);
                        if (match.Success)
                        {
                            column = match.Index + 1;
                        }
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        return ToolResult.Error("Regular expression timed out", null, "invalid_regex");
                    }
                }
                else
                {
                    int index = line.IndexOf(pattern, comparison);
                    if (index >= 0)
                    {
                        column = index + 1;
                    }
                }
                if (column < 0)
                {
                    continue;
                }
                total++;
                if (matches.Count < maxResults)
                {
                    matches.Add(new JObject
                    {
                        ["line"] = i + 1,
                        ["column"] = column,
                        ["text"] = ToolHelpers.Truncate(line, 500)
                    });
                }
            }
            return ToolResult.Success("Found " + total + " matching line(s)", new JObject
            {
                ["path"] = assetPath,
                ["pattern"] = pattern,
                ["regex"] = useRegex,
                ["count"] = matches.Count,
                ["total"] = total,
                ["truncated"] = total > matches.Count,
                ["matches"] = matches
            });
        }

        public static JObject find_in_file_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Search a text file under Assets/",
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path under Assets/")),
                ToolSchemaBuilder.Prop("pattern", ToolSchemaBuilder.String("Literal text or regular expression to search for")),
                ToolSchemaBuilder.Prop("regex", ToolSchemaBuilder.Boolean("Treat pattern as a regular expression")),
                ToolSchemaBuilder.Prop("ignoreCase", ToolSchemaBuilder.Boolean("Case-insensitive search")),
                ToolSchemaBuilder.Prop("maxResults", ToolSchemaBuilder.Integer("Maximum matches to return (default 100)")));
        }

        [McpTool("manage_script_capabilities", Description = "Report script editing and validation capabilities available in this Unity Editor session.", Groups = new[] { "core" })]
        public static JObject manage_script_capabilities(JObject args, McpToolContext ctx)
        {
            Type roslyn = ScriptingExtTools.FindRoslynCompilationType();
            var data = new JObject
            {
                ["scriptWrite"] = true,
                ["textEdits"] = new JArray("replace", "insert", "delete"),
                ["structuredEdits"] = new JArray("replace_text", "replace_method", "insert_method", "delete_method"),
                ["lineSearch"] = true,
                ["sha256"] = true,
                ["structuralValidation"] = true,
                ["roslynExecuteCode"] = roslyn != null,
                ["roslynAssembly"] = roslyn != null ? roslyn.Assembly.GetName().Name : null,
                ["maxReadBytes"] = MaxReadBytes,
                ["assetsRoot"] = "Assets"
            };
            return ToolResult.Success("Script capabilities", data);
        }

        public static JObject manage_script_capabilities_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Report script editing capabilities");
        }

        [McpTool("apply_text_edits", Description = "Apply line-based replace/insert/delete text edits to a script or text file under Assets/.", Groups = new[] { "core" })]
        public static JObject apply_text_edits(JObject args, McpToolContext ctx)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("File not found: " + assetPath, null, "not_found");
            }
            JArray edits = args != null ? args["edits"] as JArray : null;
            if (edits == null || edits.Count == 0)
            {
                return ToolResult.Error("Missing required argument: edits (non-empty array)", null, "invalid_params");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            string eol = text.Contains("\r\n") ? "\r\n" : "\n";
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            bool trailingNewline = normalized.EndsWith("\n", StringComparison.Ordinal);
            string body = trailingNewline ? normalized.Substring(0, normalized.Length - 1) : normalized;
            List<string> lines = body.Length == 0 ? new List<string>() : new List<string>(body.Split('\n'));
            int originalLineCount = lines.Count;

            var parsed = new List<TextEdit>();
            for (int i = 0; i < edits.Count; i++)
            {
                JObject edit = edits[i] as JObject;
                if (edit == null)
                {
                    return ToolResult.Error("Edit at index " + i + " must be an object", null, "invalid_params");
                }
                string kind = (ToolArgs.GetString(edit, "type", ToolArgs.GetString(edit, "kind", null)) ?? string.Empty).Trim().ToLowerInvariant();
                int startLine = ToolArgs.GetInt(edit, "startLine", 0);
                int endLine = ToolArgs.GetInt(edit, "endLine", startLine);
                string content = ToolArgs.GetString(edit, "content", ToolArgs.GetString(edit, "newText", null));
                if (kind != "replace" && kind != "insert" && kind != "delete")
                {
                    return ToolResult.Error("Edit at index " + i + " has invalid type '" + kind + "' (use replace, insert or delete)", null, "invalid_params");
                }
                if (kind == "insert")
                {
                    if (startLine < 1 || startLine > originalLineCount + 1)
                    {
                        return ToolResult.Error("Insert startLine out of range at index " + i + ": " + startLine + " (valid 1.." + (originalLineCount + 1) + ")", null, "invalid_params");
                    }
                    content = content ?? string.Empty;
                    parsed.Add(new TextEdit { Index = i, Kind = kind, StartLine = startLine, EndLine = startLine - 1, Content = content });
                }
                else
                {
                    if (startLine < 1 || endLine < startLine || endLine > originalLineCount)
                    {
                        return ToolResult.Error("Line range out of bounds at index " + i + ": " + startLine + "-" + endLine + " (valid 1.." + originalLineCount + ")", null, "invalid_params");
                    }
                    if (kind == "replace" && content == null)
                    {
                        return ToolResult.Error("Replace edit at index " + i + " requires content", null, "invalid_params");
                    }
                    parsed.Add(new TextEdit { Index = i, Kind = kind, StartLine = startLine, EndLine = endLine, Content = content });
                }
            }
            parsed.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : a.EndLine.CompareTo(b.EndLine));
            for (int i = 1; i < parsed.Count; i++)
            {
                TextEdit previous = parsed[i - 1];
                TextEdit current = parsed[i];
                if (current.StartLine <= previous.EndLine)
                {
                    return ToolResult.Error("Overlapping edits: index " + previous.Index + " and index " + current.Index, null, "invalid_params");
                }
            }
            for (int i = parsed.Count - 1; i >= 0; i--)
            {
                TextEdit edit = parsed[i];
                if (edit.Kind == "replace")
                {
                    List<string> replacement = SplitEditContent(edit.Content);
                    lines.RemoveRange(edit.StartLine - 1, edit.EndLine - edit.StartLine + 1);
                    lines.InsertRange(edit.StartLine - 1, replacement);
                }
                else if (edit.Kind == "delete")
                {
                    lines.RemoveRange(edit.StartLine - 1, edit.EndLine - edit.StartLine + 1);
                }
                else
                {
                    List<string> inserted = SplitEditContent(edit.Content);
                    lines.InsertRange(edit.StartLine - 1, inserted);
                }
            }
            string result = string.Join(eol, lines.ToArray());
            if (trailingNewline || lines.Count > 0)
            {
                result += eol;
            }
            try
            {
                File.WriteAllText(fullPath, result, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to write file: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success("Applied " + parsed.Count + " edit(s) to " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["applied"] = parsed.Count,
                ["originalLineCount"] = originalLineCount,
                ["lineCount"] = lines.Count,
                ["sha256"] = ToolHelpers.Sha256File(fullPath)
            });
        }

        public static JObject apply_text_edits_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Apply line-based edits to a text file",
                    ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path under Assets/")),
                    ToolSchemaBuilder.Prop("edits", ToolSchemaBuilder.Array(
                        ToolSchemaBuilder.ObjectSchema("Edit",
                            ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("Edit type", "replace", "insert", "delete")),
                            ToolSchemaBuilder.Prop("startLine", ToolSchemaBuilder.Integer("1-based start line; for insert, the line before which content is inserted (lineCount+1 appends)")),
                            ToolSchemaBuilder.Prop("endLine", ToolSchemaBuilder.Integer("1-based inclusive end line for replace/delete")),
                            ToolSchemaBuilder.Prop("content", ToolSchemaBuilder.String("Replacement or inserted text (may contain newlines)")),
                            ToolSchemaBuilder.Prop("newText", ToolSchemaBuilder.String("Alias for content")),
                            ToolSchemaBuilder.Prop("kind", ToolSchemaBuilder.String("Alias for type"))),
                        "Edits to apply"))),
                "path", "edits");
        }

        private sealed class TextEdit
        {
            public int Index;
            public string Kind;
            public int StartLine;
            public int EndLine;
            public string Content;
        }

        private static List<string> SplitEditContent(string content)
        {
            if (content == null)
            {
                return new List<string>();
            }
            string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
            return new List<string>(normalized.Split('\n'));
        }

        [McpTool("script_apply_edits", Description = "Apply structured C# edits to a script: replace_text, replace_method, insert_method, delete_method.", Groups = new[] { "core" })]
        public static JObject script_apply_edits(JObject args, McpToolContext ctx)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Missing or invalid script path; must be an Assets/.../*.cs path", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("Script not found: " + assetPath, null, "not_found");
            }
            JArray edits = args != null ? args["edits"] as JArray : null;
            if (edits == null || edits.Count == 0)
            {
                return ToolResult.Error("Missing required argument: edits (non-empty array)", null, "invalid_params");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            string eol = text.Contains("\r\n") ? "\r\n" : "\n";
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var applied = new JArray();
            for (int i = 0; i < edits.Count; i++)
            {
                JObject edit = edits[i] as JObject;
                if (edit == null)
                {
                    return ToolResult.Error("Edit at index " + i + " must be an object", null, "invalid_params");
                }
                string op = (ToolArgs.GetString(edit, "type", ToolArgs.GetString(edit, "operation", ToolArgs.GetString(edit, "op", null))) ?? string.Empty).Trim().ToLowerInvariant();
                bool ok;
                string error;
                string errorCode;
                switch (op)
                {
                    case "replace_text":
                        ok = ApplyReplaceText(ref normalized, edit, out error, out errorCode);
                        break;
                    case "replace_method":
                        ok = ApplyReplaceMethod(ref normalized, edit, eol, out error, out errorCode);
                        break;
                    case "insert_method":
                        ok = ApplyInsertMethod(ref normalized, edit, eol, out error, out errorCode);
                        break;
                    case "delete_method":
                        ok = ApplyDeleteMethod(ref normalized, edit, eol, out error, out errorCode);
                        break;
                    default:
                        return ToolResult.Error("Edit at index " + i + " has unknown type '" + op + "' (use replace_text, replace_method, insert_method or delete_method)", null, "invalid_params");
                }
                if (!ok)
                {
                    return ToolResult.Error("Edit at index " + i + " (" + op + ") failed: " + error, new JObject { ["index"] = i, ["type"] = op }, errorCode ?? "edit_failed");
                }
                applied.Add(new JObject { ["index"] = i, ["type"] = op });
            }
            try
            {
                File.WriteAllText(fullPath, normalized, Utf8NoBom);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to write script: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success("Applied " + applied.Count + " structured edit(s) to " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["applied"] = applied,
                ["lineCount"] = CountLines(normalized),
                ["sha256"] = ToolHelpers.Sha256File(fullPath)
            });
        }

        public static JObject script_apply_edits_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Apply structured edits to a C# script",
                    ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Assets/.../*.cs path")),
                    ToolSchemaBuilder.Prop("edits", ToolSchemaBuilder.Array(
                        ToolSchemaBuilder.ObjectSchema("Structured edit",
                            ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("Edit type", "replace_text", "replace_method", "insert_method", "delete_method")),
                            ToolSchemaBuilder.Prop("operation", ToolSchemaBuilder.String("Alias for type")),
                            ToolSchemaBuilder.Prop("op", ToolSchemaBuilder.String("Alias for type")),
                            ToolSchemaBuilder.Prop("oldText", ToolSchemaBuilder.String("replace_text: text to find")),
                            ToolSchemaBuilder.Prop("newText", ToolSchemaBuilder.String("replace_text/replace_method/insert_method: replacement or new code")),
                            ToolSchemaBuilder.Prop("all", ToolSchemaBuilder.Boolean("replace_text: replace every occurrence (default false, requires unique match)")),
                            ToolSchemaBuilder.Prop("methodName", ToolSchemaBuilder.String("Method name for replace_method/insert_method/delete_method")),
                            ToolSchemaBuilder.Prop("body", ToolSchemaBuilder.String("replace_method: replacement for the method body contents only")),
                            ToolSchemaBuilder.Prop("className", ToolSchemaBuilder.String("insert_method: class to insert into (defaults to first class)")),
                            ToolSchemaBuilder.Prop("beforeMethod", ToolSchemaBuilder.String("insert_method: optional method name to insert before; default appends at end of class"))),
                        "Structured edits to apply"))),
                "path", "edits");
        }

        private static bool ApplyReplaceText(ref string text, JObject edit, out string error, out string errorCode)
        {
            error = null;
            errorCode = null;
            string oldText = ToolArgs.GetString(edit, "oldText", ToolArgs.GetString(edit, "search", null));
            string newText = ToolArgs.GetString(edit, "newText", ToolArgs.GetString(edit, "replace", null));
            if (string.IsNullOrEmpty(oldText))
            {
                error = "oldText is required";
                errorCode = "invalid_params";
                return false;
            }
            if (newText == null)
            {
                error = "newText is required";
                errorCode = "invalid_params";
                return false;
            }
            string from = oldText.Replace("\r\n", "\n").Replace('\r', '\n');
            string to = newText.Replace("\r\n", "\n").Replace('\r', '\n');
            int first = text.IndexOf(from, StringComparison.Ordinal);
            if (first < 0)
            {
                error = "oldText not found";
                errorCode = "text_not_found";
                return false;
            }
            bool all = ToolArgs.GetBool(edit, "all", false);
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(from, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += from.Length;
                if (!all && count > 1)
                {
                    break;
                }
            }
            if (count > 1 && !all)
            {
                error = "oldText occurs " + count + " times; provide more context or set all=true";
                errorCode = "ambiguous_text";
                return false;
            }
            if (all)
            {
                text = text.Replace(from, to);
            }
            else
            {
                text = text.Substring(0, first) + to + text.Substring(first + from.Length);
            }
            return true;
        }

        private static bool FindMethodBlock(string text, string methodName, out int blockStart, out int blockEnd, out int openBrace, out int closeBrace, out string error)
        {
            blockStart = blockEnd = openBrace = closeBrace = -1;
            error = null;
            if (string.IsNullOrEmpty(methodName))
            {
                error = "methodName is required";
                return false;
            }
            string pattern = @"(?m)^[ \t]*(?:(?:public|private|protected|internal|static|virtual|override|sealed|async|extern|unsafe|new|partial)\s+)*(?:[\w<>,\[\]\.\?]+\s+)?" + Regex.Escape(methodName) + @"\s*\([^;{}]*\)\s*(?:where\s+[^{;]+)?\{";
            Match match = Regex.Match(text, pattern);
            if (!match.Success)
            {
                error = "method not found: " + methodName;
                return false;
            }
            openBrace = text.IndexOf('{', match.Index + match.Length - 1);
            closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0)
            {
                error = "unbalanced braces in method: " + methodName;
                return false;
            }
            blockStart = text.LastIndexOf('\n', Math.Max(0, match.Index - 1));
            blockStart = blockStart < 0 ? 0 : blockStart + 1;
            blockEnd = closeBrace + 1;
            return true;
        }

        private static bool ApplyReplaceMethod(ref string text, JObject edit, string eol, out string error, out string errorCode)
        {
            string methodName = ToolArgs.GetString(edit, "methodName", ToolArgs.GetString(edit, "name", null));
            int blockStart, blockEnd, openBrace, closeBrace;
            if (!FindMethodBlock(text, methodName, out blockStart, out blockEnd, out openBrace, out closeBrace, out error))
            {
                errorCode = error != null && error.StartsWith("methodName", StringComparison.Ordinal) ? "invalid_params" : "method_not_found";
                return false;
            }
            errorCode = null;
            string newText = ToolArgs.GetString(edit, "newText", ToolArgs.GetString(edit, "code", null));
            string body = ToolArgs.GetString(edit, "body", null);
            if (body != null)
            {
                string replacement = body.Replace("\r\n", "\n").Replace('\r', '\n');
                if (text.Contains("\r\n"))
                {
                    replacement = replacement.Replace("\n", eol);
                }
                text = text.Substring(0, openBrace + 1) + replacement + text.Substring(closeBrace);
                return true;
            }
            if (newText == null)
            {
                error = "replace_method requires newText (full method block) or body";
                errorCode = "invalid_params";
                return false;
            }
            string fullReplacement = newText.Replace("\r\n", "\n").Replace('\r', '\n');
            if (eol == "\r\n")
            {
                fullReplacement = fullReplacement.Replace("\n", eol);
            }
            text = text.Substring(0, blockStart) + fullReplacement + text.Substring(blockEnd);
            return true;
        }

        private static bool ApplyInsertMethod(ref string text, JObject edit, string eol, out string error, out string errorCode)
        {
            error = null;
            errorCode = null;
            string code = ToolArgs.GetString(edit, "newText", ToolArgs.GetString(edit, "code", ToolArgs.GetString(edit, "body", null)));
            string methodName = ToolArgs.GetString(edit, "methodName", null);
            if (string.IsNullOrEmpty(code))
            {
                error = "newText (method source) is required";
                errorCode = "invalid_params";
                return false;
            }
            string className = ToolArgs.GetString(edit, "className", null);
            string classPattern = string.IsNullOrEmpty(className)
                ? @"\b(?:class|struct)\s+\w+[^{;]*\{"
                : @"\b(?:class|struct)\s+" + Regex.Escape(className) + @"\b[^{;]*\{";
            Match classMatch = Regex.Match(text, classPattern);
            if (!classMatch.Success)
            {
                error = string.IsNullOrEmpty(className) ? "class not found" : "class not found: " + className;
                errorCode = "class_not_found";
                return false;
            }
            int classOpen = text.IndexOf('{', classMatch.Index + classMatch.Length - 1);
            int classClose = FindMatchingBrace(text, classOpen);
            if (classClose < 0)
            {
                error = "unbalanced braces in class";
                errorCode = "structure_error";
                return false;
            }
            if (!string.IsNullOrEmpty(methodName) && FindMethodBlock(text, methodName, out _, out _, out _, out _, out _))
            {
                error = "method already exists: " + methodName;
                errorCode = "method_exists";
                return false;
            }
            int insertAt = classClose;
            string beforeBrace = text.Substring(0, classClose);
            int lastNewline = beforeBrace.LastIndexOf('\n');
            string closeIndent = lastNewline >= 0 ? beforeBrace.Substring(lastNewline + 1) : beforeBrace;
            if (closeIndent.Trim().Length != 0)
            {
                closeIndent = string.Empty;
            }
            string normalizedCode = code.Replace("\r\n", "\n").Replace('\r', '\n');
            string codeIndent = closeIndent + "    ";
            string[] codeLines = normalizedCode.Split('\n');
            var sb = new StringBuilder();
            bool braceHasOwnLine = insertAt > 0 && text[insertAt - 1] == '\n';
            if (!braceHasOwnLine)
            {
                sb.Append(eol).Append(closeIndent);
            }
            for (int i = 0; i < codeLines.Length; i++)
            {
                sb.Append(codeIndent).Append(codeLines[i]).Append(eol);
            }
            sb.Append(closeIndent);
            text = text.Substring(0, insertAt) + sb + text.Substring(insertAt);
            return true;
        }

        private static bool ApplyDeleteMethod(ref string text, JObject edit, string eol, out string error, out string errorCode)
        {
            string methodName = ToolArgs.GetString(edit, "methodName", ToolArgs.GetString(edit, "name", null));
            int blockStart, blockEnd, openBrace, closeBrace;
            if (!FindMethodBlock(text, methodName, out blockStart, out blockEnd, out openBrace, out closeBrace, out error))
            {
                errorCode = error != null && error.StartsWith("methodName", StringComparison.Ordinal) ? "invalid_params" : "method_not_found";
                return false;
            }
            errorCode = null;
            int removeEnd = blockEnd;
            if (removeEnd < text.Length && text[removeEnd] == '\r')
            {
                removeEnd++;
            }
            if (removeEnd < text.Length && text[removeEnd] == '\n')
            {
                removeEnd++;
            }
            if (blockStart >= 2 && text[blockStart - 1] == '\n' && text[blockStart - 2] == '\n')
            {
                blockStart = blockStart - 1;
            }
            else if (blockStart >= 3 && text[blockStart - 1] == '\n' && text[blockStart - 3] == '\n' && text[blockStart - 2] == '\r')
            {
                blockStart = blockStart - 2;
            }
            text = text.Substring(0, blockStart) + text.Substring(removeEnd);
            return true;
        }

        private static int FindMatchingBrace(string text, int openBraceIndex)
        {
            if (openBraceIndex < 0 || openBraceIndex >= text.Length || text[openBraceIndex] != '{')
            {
                return -1;
            }
            int depth = 0;
            int i = openBraceIndex;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    i = text.IndexOf('\n', i);
                    if (i < 0)
                    {
                        return -1;
                    }
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return -1;
                    }
                    i = end + 2;
                    continue;
                }
                if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i += 2;
                    while (i < text.Length)
                    {
                        if (text[i] == '"')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }
                if (c == '"')
                {
                    i++;
                    while (i < text.Length)
                    {
                        if (text[i] == '\\')
                        {
                            i += 2;
                            continue;
                        }
                        if (text[i] == '"')
                        {
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }
                if (c == '\'')
                {
                    i++;
                    while (i < text.Length)
                    {
                        if (text[i] == '\\')
                        {
                            i += 2;
                            continue;
                        }
                        if (text[i] == '\'')
                        {
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
                i++;
            }
            return -1;
        }

        [McpTool("validate_script", Description = "Validate a C# script for balanced braces, brackets, parentheses and strings (structural check).", Groups = new[] { "core" })]
        public static JObject validate_script(JObject args, McpToolContext ctx)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Missing or invalid script path; must be an Assets/.../*.cs path", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("Script not found: " + assetPath, null, "not_found");
            }
            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            var errors = new JArray();
            var stack = new Stack<BracketInfo>();
            int line = 1;
            int column = 1;
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\n')
                {
                    line++;
                    column = 1;
                    i++;
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    int nl = text.IndexOf('\n', i);
                    if (nl < 0)
                    {
                        break;
                    }
                    i = nl;
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        errors.Add(new JObject { ["line"] = line, ["column"] = column, ["message"] = "Unterminated block comment" });
                        break;
                    }
                    string block = text.Substring(i, end + 2 - i);
                    int newlines = block.Count(ch => ch == '\n');
                    if (newlines > 0)
                    {
                        line += newlines;
                        column = block.Length - block.LastIndexOf('\n');
                    }
                    else
                    {
                        column += block.Length;
                    }
                    i = end + 2;
                    continue;
                }
                if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    int startLine = line;
                    int startColumn = column;
                    i += 2;
                    column += 2;
                    bool closed = false;
                    while (i < text.Length)
                    {
                        char sc = text[i];
                        if (sc == '"')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '"')
                            {
                                i += 2;
                                column += 2;
                                continue;
                            }
                            i++;
                            column++;
                            closed = true;
                            break;
                        }
                        if (sc == '\n')
                        {
                            line++;
                            column = 1;
                        }
                        else
                        {
                            column++;
                        }
                        i++;
                    }
                    if (!closed)
                    {
                        errors.Add(new JObject { ["line"] = startLine, ["column"] = startColumn, ["message"] = "Unterminated verbatim string literal" });
                    }
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    char quote = c;
                    int startLine = line;
                    int startColumn = column;
                    i++;
                    column++;
                    bool closed = false;
                    while (i < text.Length)
                    {
                        char sc = text[i];
                        if (sc == '\\')
                        {
                            i += 2;
                            column += 2;
                            continue;
                        }
                        if (sc == '\n')
                        {
                            break;
                        }
                        if (sc == quote)
                        {
                            i++;
                            column++;
                            closed = true;
                            break;
                        }
                        i++;
                        column++;
                    }
                    if (!closed)
                    {
                        errors.Add(new JObject
                        {
                            ["line"] = startLine,
                            ["column"] = startColumn,
                            ["message"] = quote == '"' ? "Unterminated string literal" : "Unterminated character literal"
                        });
                    }
                    continue;
                }
                if (c == '{' || c == '[' || c == '(')
                {
                    stack.Push(new BracketInfo { Open = c, Line = line, Column = column });
                }
                else if (c == '}' || c == ']' || c == ')')
                {
                    char expected = c == '}' ? '{' : c == ']' ? '[' : '(';
                    if (stack.Count == 0)
                    {
                        errors.Add(new JObject { ["line"] = line, ["column"] = column, ["message"] = "Unexpected closing '" + c + "'" });
                    }
                    else
                    {
                        BracketInfo top = stack.Pop();
                        if (top.Open != expected)
                        {
                            errors.Add(new JObject
                            {
                                ["line"] = line,
                                ["column"] = column,
                                ["message"] = "Mismatched '" + c + "'; expected closing for '" + top.Open + "' opened at line " + top.Line + ", column " + top.Column
                            });
                        }
                    }
                }
                i++;
                column++;
            }
            while (stack.Count > 0)
            {
                BracketInfo open = stack.Pop();
                errors.Add(new JObject
                {
                    ["line"] = open.Line,
                    ["column"] = open.Column,
                    ["message"] = "Unclosed '" + open.Open + "'"
                });
            }
            bool valid = errors.Count == 0;
            return ToolResult.Success(valid ? "Script structure is balanced" : "Script has " + errors.Count + " structural error(s)", new JObject
            {
                ["path"] = assetPath,
                ["valid"] = valid,
                ["mode"] = "structural",
                ["errorCount"] = errors.Count,
                ["errors"] = errors,
                ["lineCount"] = CountLines(text),
                ["sha256"] = ToolHelpers.Sha256File(fullPath)
            });
        }

        public static JObject validate_script_Schema()
        {
            return ToolSchemaBuilder.ObjectSchema("Structurally validate a C# script",
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Assets/.../*.cs path")));
        }

        private struct BracketInfo
        {
            public char Open;
            public int Line;
            public int Column;
        }

        private static string FindInvalidDeclaredTypeName(string content)
        {
            MatchCollection matches = Regex.Matches(content, @"\b(?:class|struct|interface|enum|record)\s+([^\s:{<(]+)");
            foreach (Match match in matches)
            {
                string candidate = match.Groups[1].Value;
                if (!string.IsNullOrEmpty(candidate) && !IsValidIdentifier(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static bool IsValidIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            if (!char.IsLetter(name[0]) && name[0] != '_')
            {
                return false;
            }
            for (int i = 1; i < name.Length; i++)
            {
                if (!char.IsLetterOrDigit(name[i]) && name[i] != '_')
                {
                    return false;
                }
            }
            return true;
        }

        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }
            int count = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    count++;
                }
            }
            if (text.EndsWith("\n", StringComparison.Ordinal))
            {
                count--;
            }
            return count;
        }
    }
}
