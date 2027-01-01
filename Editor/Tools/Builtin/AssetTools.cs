using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class AssetTools
    {
        [McpTool("manage_asset", Description = "Search, inspect, import, move, copy, delete and organize assets under Assets/.", Groups = new[] { "core" })]
        public static JObject manage_asset(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "find":
                    return Find(args);
                case "get_info":
                    return GetInfo(args);
                case "read_text":
                    return ReadText(args);
                case "write_text":
                    return WriteText(args);
                case "import":
                    return Import(args);
                case "import_external_model":
                    return ImportExternalModel(args);
                case "get_dependencies":
                    return GetDependencies(args);
                case "refresh":
                    return Refresh();
                case "create_folder":
                    return CreateFolder(args);
                case "delete":
                    return Delete(args);
                case "move":
                    return Move(args);
                case "copy":
                    return Copy(args);
                default:
                    return ToolResult.Error("Unknown action for manage_asset: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_asset_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Search, inspect, import and organize assets under Assets/.",
                new[] { "find", "get_info", "read_text", "write_text", "import", "import_external_model", "get_dependencies", "refresh", "create_folder", "delete", "move", "copy" },
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path under Assets/")),
                ToolSchemaBuilder.Prop("content", ToolSchemaBuilder.String("UTF-8 text content for write_text")),
                ToolSchemaBuilder.Prop("startLine", ToolSchemaBuilder.Integer("1-based inclusive start line for read_text")),
                ToolSchemaBuilder.Prop("endLine", ToolSchemaBuilder.Integer("1-based inclusive end line for read_text")),
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Search text or AssetDatabase filter for find")),
                ToolSchemaBuilder.Prop("filter", ToolSchemaBuilder.String("Optional AssetDatabase type filter, e.g. t:Texture2D or t:Prefab")),
                ToolSchemaBuilder.Prop("folder", ToolSchemaBuilder.String("Folder to search within (default Assets)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for find (default 100)")),
                ToolSchemaBuilder.Prop("recursive", ToolSchemaBuilder.Boolean("Include indirect dependencies for get_dependencies")),
                ToolSchemaBuilder.Prop("sourcePath", ToolSchemaBuilder.String("Absolute path of an external model file for import_external_model")),
                ToolSchemaBuilder.Prop("destination", ToolSchemaBuilder.String("Destination asset path for import_external_model/move/copy")),
                ToolSchemaBuilder.Prop("source", ToolSchemaBuilder.String("Source asset path for move/copy")),
                ToolSchemaBuilder.Prop("overwrite", ToolSchemaBuilder.Boolean("Overwrite existing destination on import_external_model")));
        }

        private static JObject Find(JObject args)
        {
            string folder = ToolArgs.GetString(args, "folder", "Assets");
            string normalizedFolder = ToolHelpers.NormalizeAssetPath(string.IsNullOrEmpty(folder) ? "Assets" : folder);
            if (normalizedFolder == null)
            {
                return ToolResult.Error("Invalid folder; must be under Assets/", null, "invalid_path");
            }
            if (!AssetDatabase.IsValidFolder(normalizedFolder))
            {
                return ToolResult.Error("Folder not found in AssetDatabase: " + normalizedFolder, null, "not_found");
            }
            string query = (ToolArgs.GetString(args, "query", ToolArgs.GetString(args, "name", string.Empty)) ?? string.Empty).Trim();
            string filter = ToolArgs.GetString(args, "filter", null);
            string type = ToolArgs.GetString(args, "type", null);
            string search = query;
            if (!string.IsNullOrEmpty(filter))
            {
                search = string.IsNullOrEmpty(search) ? filter : search + " " + filter;
            }
            if (!string.IsNullOrEmpty(type))
            {
                string token = type.StartsWith("t:", StringComparison.OrdinalIgnoreCase) ? type : "t:" + type;
                search = string.IsNullOrEmpty(search) ? token : search + " " + token;
            }
            if (string.IsNullOrEmpty(search))
            {
                search = "t:Object";
            }
            int limit = ToolArgs.GetInt(args, "limit", 100);
            if (limit < 1)
            {
                limit = 100;
            }
            if (limit > 1000)
            {
                limit = 1000;
            }
            string[] guidPaths;
            try
            {
                guidPaths = AssetDatabase.FindAssets(search, new[] { normalizedFolder });
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Asset search failed: " + ex.Message, ToolHelpers.SerializeException(ex), "invalid_params");
            }
            var paths = new List<string>();
            for (int i = 0; i < guidPaths.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guidPaths[i]);
                if (!string.IsNullOrEmpty(assetPath) && !paths.Contains(assetPath))
                {
                    paths.Add(assetPath);
                }
            }
            paths.Sort(StringComparer.OrdinalIgnoreCase);
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                items.Add(AssetSummary(paths[i]));
            }
            return ToolResult.Success("Found " + paths.Count + " asset(s)", new JObject
            {
                ["search"] = search,
                ["folder"] = normalizedFolder,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["assets"] = items
            });
        }

        private static JObject AssetSummary(string assetPath)
        {
            Type mainType = AssetDatabase.GetMainAssetTypeAtPath(assetPath);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            var item = new JObject
            {
                ["path"] = assetPath,
                ["name"] = Path.GetFileName(assetPath),
                ["guid"] = guid,
                ["type"] = mainType != null ? mainType.Name : (AssetDatabase.IsValidFolder(assetPath) ? "Folder" : "Unknown")
            };
            return item;
        }

        private static JObject GetInfo(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            bool isFolder = AssetDatabase.IsValidFolder(assetPath);
            bool exists = isFolder || (fullPath != null && File.Exists(fullPath));
            if (!exists)
            {
                return ToolResult.Error("Asset not found: " + assetPath, null, "not_found");
            }
            Type mainType = isFolder ? null : AssetDatabase.GetMainAssetTypeAtPath(assetPath);
            AssetImporter importer = isFolder ? null : AssetImporter.GetAtPath(assetPath);
            var data = new JObject
            {
                ["path"] = assetPath,
                ["name"] = Path.GetFileName(assetPath),
                ["exists"] = true,
                ["isFolder"] = isFolder,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["mainAssetType"] = mainType != null ? mainType.FullName : (isFolder ? "Folder" : null),
                ["importerType"] = importer != null ? importer.GetType().Name : null,
                ["extension"] = isFolder ? null : Path.GetExtension(assetPath),
                ["labels"] = new JArray(AssetDatabase.GetLabels(AssetDatabase.LoadMainAssetAtPath(assetPath)) ?? new string[0]),
                ["assetBundleName"] = AssetDatabase.GetImplicitAssetBundleName(assetPath)
            };
            if (!isFolder && fullPath != null && File.Exists(fullPath))
            {
                var info = new FileInfo(fullPath);
                data["bytes"] = info.Length;
                data["modifiedUtc"] = info.LastWriteTimeUtc.ToString("o");
                data["sha256"] = ToolHelpers.Sha256File(fullPath);
            }
            if (isFolder)
            {
                string[] subFolders = AssetDatabase.GetSubFolders(assetPath);
                data["subFolderCount"] = subFolders.Length;
            }
            return ToolResult.Success("Asset info", data);
        }

        private const int MaxTextBytes = 1024 * 1024;
        private static readonly System.Text.UTF8Encoding Utf8NoBom = new System.Text.UTF8Encoding(false);

        private static JObject ReadText(JObject args)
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
            if (info.Length > MaxTextBytes)
            {
                return ToolResult.Error("File is too large to read as text (" + info.Length + " bytes; max " + MaxTextBytes + ")", new JObject { ["path"] = assetPath, ["bytes"] = info.Length }, "too_large");
            }
            byte[] raw = File.ReadAllBytes(fullPath);
            int probe = Math.Min(raw.Length, 8192);
            for (int i = 0; i < probe; i++)
            {
                if (raw[i] == 0)
                {
                    return ToolResult.Error("File appears to be binary: " + assetPath, new JObject { ["path"] = assetPath, ["bytes"] = raw.Length }, "binary_file");
                }
            }
            int offset = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
            string text = System.Text.Encoding.UTF8.GetString(raw, offset, raw.Length - offset).Replace("\r\n", "\n").Replace('\r', '\n');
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

        private static JObject WriteText(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null)
            {
                return ToolResult.Error("Path must be under Assets/", null, "invalid_path");
            }
            string content = ToolArgs.GetString(args, "content", null);
            if (content == null)
            {
                return ToolResult.Error("Missing required argument: content", null, "invalid_params");
            }
            byte[] bytes = Utf8NoBom.GetBytes(content);
            if (bytes.Length > MaxTextBytes)
            {
                return ToolResult.Error("Content is too large to write (" + bytes.Length + " bytes; max " + MaxTextBytes + ")", new JObject { ["bytes"] = bytes.Length }, "too_large");
            }
            bool existed = File.Exists(fullPath);
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                File.WriteAllBytes(fullPath, bytes);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to write text asset: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success(existed ? "Text asset written: " + assetPath : "Text asset created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["created"] = !existed,
                ["bytes"] = bytes.Length,
                ["lineCount"] = content.Length == 0 ? 0 : content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Length,
                ["sha256"] = ToolHelpers.Sha256File(fullPath)
            });
        }

        private static JObject Import(JObject args)
        {            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
            {
                return ToolResult.Error("Path not found: " + assetPath, null, "not_found");
            }
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            AssetImporter importer = AssetImporter.GetAtPath(assetPath);
            return ToolResult.Success("Asset imported: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["importerType"] = importer != null ? importer.GetType().Name : null,
                ["mainAssetType"] = AssetDatabase.GetMainAssetTypeAtPath(assetPath) != null ? AssetDatabase.GetMainAssetTypeAtPath(assetPath).FullName : null
            });
        }

        private static JObject ImportExternalModel(JObject args)
        {
            string sourcePath = ToolArgs.GetString(args, "sourcePath", ToolArgs.GetString(args, "source_path", ToolArgs.GetString(args, "source", null)));
            if (string.IsNullOrEmpty(sourcePath))
            {
                return ToolResult.Error("Missing required argument: sourcePath (absolute path of an external model file)", null, "invalid_params");
            }
            sourcePath = sourcePath.Trim();
            if (sourcePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    sourcePath = new Uri(sourcePath).LocalPath;
                }
                catch
                {
                    // keep original text; File.Exists below will report not found
                }
            }
            string fullSource = Path.GetFullPath(sourcePath);
            if (!File.Exists(fullSource))
            {
                return ToolResult.Error("Source model file not found: " + sourcePath, null, "not_found");
            }
            string extension = Path.GetExtension(fullSource).ToLowerInvariant();
            string[] allowed = { ".fbx", ".obj", ".dae", ".3ds", ".blend", ".dxf", ".max", ".ma", ".mb" };
            if (Array.IndexOf(allowed, extension) < 0)
            {
                return ToolResult.Error("Unsupported model extension '" + extension + "' (supported: " + string.Join(", ", allowed) + ")", new JObject { ["extension"] = extension }, "invalid_params");
            }
            string destination = ToolArgs.GetString(args, "destination", ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "dest", null)));
            if (string.IsNullOrEmpty(destination))
            {
                destination = "Assets/Models/" + Path.GetFileName(fullSource);
            }
            string normalizedDest = ToolHelpers.NormalizeAssetPath(destination);
            if (normalizedDest == null)
            {
                return ToolResult.Error("Invalid destination path; must be under Assets/", null, "invalid_path");
            }
            if (AssetDatabase.IsValidFolder(normalizedDest) || Directory.Exists(ToolHelpers.AssetPathToFullPath(normalizedDest)))
            {
                normalizedDest = normalizedDest.TrimEnd('/') + "/" + Path.GetFileName(fullSource);
            }
            string fullDest = ToolHelpers.AssetPathToFullPath(normalizedDest);
            if (fullDest == null)
            {
                return ToolResult.Error("Invalid destination path", null, "invalid_path");
            }
            if (string.Equals(Path.GetFullPath(fullSource), Path.GetFullPath(fullDest), StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Source and destination are the same file", null, "invalid_operation");
            }
            bool overwrite = ToolArgs.GetBool(args, "overwrite", false);
            bool existed = File.Exists(fullDest);
            if (existed && !overwrite)
            {
                return ToolResult.Error("Destination already exists: " + normalizedDest + " (set overwrite=true to replace)", new JObject { ["path"] = normalizedDest }, "already_exists");
            }
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(normalizedDest);
                File.Copy(fullSource, fullDest, true);
                AssetDatabase.ImportAsset(normalizedDest, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to import model: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            AssetImporter importer = AssetImporter.GetAtPath(normalizedDest);
            return ToolResult.Success("External model imported to " + normalizedDest, new JObject
            {
                ["path"] = normalizedDest,
                ["guid"] = AssetDatabase.AssetPathToGUID(normalizedDest),
                ["sourcePath"] = fullSource,
                ["bytes"] = new FileInfo(fullDest).Length,
                ["overwritten"] = existed,
                ["importerType"] = importer != null ? importer.GetType().Name : null
            });
        }

        private static JObject GetDependencies(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path; must be under Assets/", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || (!File.Exists(fullPath) && !AssetDatabase.IsValidFolder(assetPath)))
            {
                return ToolResult.Error("Asset not found: " + assetPath, null, "not_found");
            }
            bool recursive = ToolArgs.GetBool(args, "recursive", false);
            string[] dependencies = AssetDatabase.GetDependencies(assetPath, recursive) ?? new string[0];
            var list = new JArray();
            var builtIn = new JArray();
            for (int i = 0; i < dependencies.Length; i++)
            {
                if (dependencies[i].StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(dependencies[i]);
                }
                else
                {
                    builtIn.Add(dependencies[i]);
                }
            }
            return ToolResult.Success("Dependencies for " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["recursive"] = recursive,
                ["count"] = dependencies.Length,
                ["assets"] = list,
                ["builtIn"] = builtIn
            });
        }

        private static JObject Refresh()
        {
            AssetDatabase.Refresh();
            return ToolResult.Success("AssetDatabase refreshed", new JObject
            {
                ["refreshed"] = true,
                ["assetCount"] = AssetDatabase.GetAllAssetPaths().Length
            });
        }

        private static JObject CreateFolder(JObject args)
        {
            string folder = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", ToolArgs.GetString(args, "folder", null)));
            if (folder == null)
            {
                return ToolResult.Error("Missing or invalid folder path; must be under Assets/", null, "invalid_path");
            }
            bool existed = AssetDatabase.IsValidFolder(folder);
            ToolHelpers.EnsureAssetFolder(folder);
            if (!AssetDatabase.IsValidFolder(folder))
            {
                return ToolResult.Error("Failed to create folder: " + folder, null, "exception");
            }
            return ToolResult.Success(existed ? "Folder already exists: " + folder : "Folder created: " + folder, new JObject
            {
                ["path"] = folder,
                ["guid"] = AssetDatabase.AssetPathToGUID(folder),
                ["created"] = !existed
            });
        }

        private static JObject Delete(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || string.Equals(assetPath, "Assets", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Missing or invalid path; cannot delete the Assets root", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            bool exists = AssetDatabase.IsValidFolder(assetPath) || (fullPath != null && File.Exists(fullPath));
            if (!exists)
            {
                return ToolResult.Error("Asset not found: " + assetPath, null, "not_found");
            }
            bool deleted = AssetDatabase.DeleteAsset(assetPath);
            return ToolResult.Success(deleted ? "Asset deleted: " + assetPath : "Failed to delete asset: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["deleted"] = deleted
            });
        }

        private static JObject Move(JObject args)
        {
            string source = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "source", ToolArgs.GetString(args, "from", ToolArgs.GetString(args, "path", null))));
            string destination = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "destination", ToolArgs.GetString(args, "to", null)));
            if (source == null || destination == null)
            {
                return ToolResult.Error("Move requires source and destination asset paths under Assets/", null, "invalid_path");
            }
            if (!AssetExists(source))
            {
                return ToolResult.Error("Source not found: " + source, null, "not_found");
            }
            if (AssetExists(destination))
            {
                return ToolResult.Error("Destination already exists: " + destination, null, "already_exists");
            }
            if (!AssetDatabase.IsValidFolder(destination))
            {
                string parent = destination.Contains("/") ? destination.Substring(0, destination.LastIndexOf('/')) : "Assets";
                if (!AssetDatabase.IsValidFolder(parent))
                {
                    ToolHelpers.EnsureAssetFolder(parent);
                }
            }
            string error = AssetDatabase.MoveAsset(source, destination);
            if (!string.IsNullOrEmpty(error))
            {
                return ToolResult.Error("Move failed: " + error, new JObject { ["source"] = source, ["destination"] = destination }, "exception");
            }
            return ToolResult.Success("Moved " + source + " to " + destination, new JObject
            {
                ["source"] = source,
                ["destination"] = destination,
                ["guid"] = AssetDatabase.AssetPathToGUID(destination)
            });
        }

        private static JObject Copy(JObject args)
        {
            string source = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "source", ToolArgs.GetString(args, "from", ToolArgs.GetString(args, "path", null))));
            string destination = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "destination", ToolArgs.GetString(args, "to", null)));
            if (source == null || destination == null)
            {
                return ToolResult.Error("Copy requires source and destination asset paths under Assets/", null, "invalid_path");
            }
            if (!AssetExists(source))
            {
                return ToolResult.Error("Source not found: " + source, null, "not_found");
            }
            if (AssetExists(destination))
            {
                return ToolResult.Error("Destination already exists: " + destination, null, "already_exists");
            }
            if (!AssetDatabase.IsValidFolder(destination))
            {
                string parent = destination.Contains("/") ? destination.Substring(0, destination.LastIndexOf('/')) : "Assets";
                if (!AssetDatabase.IsValidFolder(parent))
                {
                    ToolHelpers.EnsureAssetFolder(parent);
                }
            }
            bool copied = AssetDatabase.CopyAsset(source, destination);
            if (!copied)
            {
                return ToolResult.Error("Copy failed", new JObject { ["source"] = source, ["destination"] = destination }, "exception");
            }
            return ToolResult.Success("Copied " + source + " to " + destination, new JObject
            {
                ["source"] = source,
                ["destination"] = destination,
                ["guid"] = AssetDatabase.AssetPathToGUID(destination)
            });
        }

        private static bool AssetExists(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
            {
                return true;
            }
            string full = ToolHelpers.AssetPathToFullPath(assetPath);
            return full != null && File.Exists(full);
        }
    }
}
