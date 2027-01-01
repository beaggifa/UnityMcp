using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class DocsTools
    {
        private static readonly object TypeCacheLock = new object();
        private static List<Type> _typeCache;
        private static int _cachedAssemblyCount = -1;

        private static readonly object DocsCacheLock = new object();
        private static string _docsRoot;
        private static bool _docsRootResolved;
        private static List<string> _scriptReferencePages;
        private static List<string> _manualPages;

        [McpTool("unity_docs", Description = "Search local Unity documentation and build ScriptReference URLs for types and members.", Groups = new[] { "docs" })]
        public static JObject unity_docs(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "search":
                    return DocsSearch(args);
                case "get":
                    return DocsGet(args);
                case "url":
                    return DocsUrlAction(args);
                case "status":
                case "":
                    return DocsStatus();
                default:
                    return ToolResult.Error("Unknown action for unity_docs: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject unity_docs_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Search local Unity docs and build ScriptReference URLs.",
                new[] { "search", "get", "url", "status" },
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Search text")),
                ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("Type name (full or short)")),
                ToolSchemaBuilder.Prop("member", ToolSchemaBuilder.String("Optional member name")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results (default 20)")));
        }

        [McpTool("unity_reflect", Description = "Reflect over loaded Unity and project assemblies to find types, members and signatures.", Groups = new[] { "docs" })]
        public static JObject unity_reflect(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "find_type":
                case "search_type":
                    return ReflectFindType(args);
                case "get_type":
                    return ReflectGetType(args);
                case "get_member":
                    return ReflectGetMember(args);
                case "list_assemblies":
                    return ReflectListAssemblies();
                default:
                    return ToolResult.Error("Unknown action for unity_reflect: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject unity_reflect_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Reflect types and members from loaded assemblies.",
                new[] { "find_type", "get_type", "get_member", "list_assemblies" },
                ToolSchemaBuilder.Prop("query", ToolSchemaBuilder.String("Type search text for find_type")),
                ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("Type name for get_type/get_member")),
                ToolSchemaBuilder.Prop("member", ToolSchemaBuilder.String("Member name for get_member")),
                ToolSchemaBuilder.Prop("namespace", ToolSchemaBuilder.String("Optional namespace filter")),
                ToolSchemaBuilder.Prop("assembly", ToolSchemaBuilder.String("Optional assembly name filter")),
                ToolSchemaBuilder.Prop("includeMembers", ToolSchemaBuilder.Boolean("Include members in get_type (default true)")),
                ToolSchemaBuilder.Prop("includeInherited", ToolSchemaBuilder.Boolean("Include inherited members (default false)")),
                ToolSchemaBuilder.Prop("includeNonPublic", ToolSchemaBuilder.Boolean("Include non-public members (default false)")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results (default 20)")),
                ToolSchemaBuilder.Prop("maxMembers", ToolSchemaBuilder.Integer("Maximum members returned (default 200)")));
        }

        private static string DocsUrlBase()
        {
            string version = Application.unityVersion ?? "6000.0";
            string[] parts = version.Split('.');
            string versionPath = parts.Length >= 2 ? parts[0] + "." + parts[1] : version;
            return "https://docs.unity3d.com/" + versionPath + "/Documentation/ScriptReference";
        }

        private static string DocsPageName(Type type)
        {
            string full = type.FullName ?? type.Name;
            full = full.Replace('+', '.');
            if (full.StartsWith("UnityEngine.", StringComparison.Ordinal))
            {
                full = full.Substring("UnityEngine.".Length);
            }
            else if (full.StartsWith("UnityEditor.", StringComparison.Ordinal))
            {
                full = full.Substring("UnityEditor.".Length);
            }
            return full;
        }

        private static string BuildDocUrl(Type type, string member)
        {
            string page = DocsPageName(type);
            if (!string.IsNullOrEmpty(member))
            {
                page += "." + member;
            }
            page = page.Replace(' ', '-');
            return DocsUrlBase() + "/" + page + ".html";
        }

        private static void ResolveDocsRoot()
        {
            if (_docsRootResolved)
            {
                return;
            }
            lock (DocsCacheLock)
            {
                if (_docsRootResolved)
                {
                    return;
                }
                _docsRootResolved = true;
                try
                {
                    string contents = EditorApplication.applicationContentsPath;
                    if (!string.IsNullOrEmpty(contents))
                    {
                        string[] candidates =
                        {
                            Path.Combine(contents, "Documentation", "en"),
                            Path.Combine(contents, "Documentation", "en", "ScriptReference"),
                            Path.Combine(contents, "Documentation")
                        };
                        foreach (string candidate in candidates)
                        {
                            if (Directory.Exists(candidate))
                            {
                                _docsRoot = candidate;
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    _docsRoot = null;
                }
            }
        }

        private static string FindDocsFolder(string leaf)
        {
            ResolveDocsRoot();
            if (string.IsNullOrEmpty(_docsRoot))
            {
                return null;
            }
            string direct = Path.Combine(_docsRoot, leaf);
            if (Directory.Exists(direct))
            {
                return direct;
            }
            string parent = Path.Combine(_docsRoot, "en", leaf);
            if (Directory.Exists(parent))
            {
                return parent;
            }
            return null;
        }

        private static List<string> LoadDocPages(string leaf)
        {
            string folder = FindDocsFolder(leaf);
            if (folder == null)
            {
                return new List<string>();
            }
            try
            {
                return Directory.GetFiles(folder, "*.html", SearchOption.AllDirectories)
                    .Select(p => p.Substring(folder.Length).TrimStart('\\', '/').Replace('\\', '/'))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static JObject DocsStatus()
        {
            ResolveDocsRoot();
            bool installed = !string.IsNullOrEmpty(_docsRoot);
            return ToolResult.Success(installed ? "Local Unity documentation found" : "Local Unity documentation is not installed (install the Documentation component in Unity Hub or use online docs)", new JObject
            {
                ["docsInstalled"] = installed,
                ["docsRoot"] = installed ? _docsRoot : null,
                ["unityVersion"] = Application.unityVersion,
                ["docsUrlBase"] = DocsUrlBase(),
                ["hint"] = installed ? null : "Unity Hub -> Installs -> Add modules -> Documentation (offline). The returned docsUrlBase can be opened in a browser."
            });
        }

        private static JObject DocsSearch(JObject args)
        {
            string query = ToolArgs.GetString(args, "query", ToolArgs.GetString(args, "q", null));
            if (string.IsNullOrEmpty(query))
            {
                return ToolResult.Error("Missing required argument: query", null, "invalid_params");
            }
            int limit = ToolArgs.GetInt(args, "limit", 20);
            if (limit < 1)
            {
                limit = 20;
            }
            ResolveDocsRoot();
            bool installed = !string.IsNullOrEmpty(_docsRoot);
            string token = query.Trim().ToLowerInvariant().Replace(' ', '-');
            string[] words = query.Trim().ToLowerInvariant().Split(new[] { ' ', '.', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var matches = new JArray();
            int total = 0;
            if (installed)
            {
                lock (DocsCacheLock)
                {
                    if (_scriptReferencePages == null)
                    {
                        _scriptReferencePages = LoadDocPages("ScriptReference");
                    }
                    if (_manualPages == null)
                    {
                        _manualPages = LoadDocPages("Manual");
                    }
                }
                foreach (string page in _scriptReferencePages)
                {
                    string pageName = page.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? page.Substring(0, page.Length - 5) : page;
                    string lower = pageName.ToLowerInvariant();
                    bool hit = lower.Contains(token) || (words.Length > 1 && words.All(w => lower.Contains(w)));
                    if (!hit)
                    {
                        continue;
                    }
                    total++;
                    if (matches.Count < limit)
                    {
                        matches.Add(new JObject
                        {
                            ["kind"] = "ScriptReference",
                            ["page"] = pageName,
                            ["url"] = DocsUrlBase() + "/" + pageName + ".html"
                        });
                    }
                }
            }
            var typeMatches = new JArray();
            List<Type> found = FindTypesByQuery(query, null, null, limit);
            for (int i = 0; i < found.Count; i++)
            {
                Type type = found[i];
                typeMatches.Add(new JObject
                {
                    ["fullName"] = type.FullName,
                    ["name"] = type.Name,
                    ["assembly"] = type.Assembly.GetName().Name,
                    ["url"] = BuildDocUrl(type, null)
                });
            }
            return ToolResult.Success(installed ? "Documentation search completed" : "Local documentation is not installed; showing offline type matches and online URLs", new JObject
            {
                ["query"] = query,
                ["docsInstalled"] = installed,
                ["docsRoot"] = installed ? _docsRoot : null,
                ["count"] = matches.Count,
                ["total"] = total,
                ["truncated"] = total > matches.Count,
                ["matches"] = matches,
                ["typeMatches"] = typeMatches,
                ["docsUrlBase"] = DocsUrlBase(),
                ["hint"] = installed ? null : "Install the Documentation module in Unity Hub for offline docs, or open the docsUrlBase online."
            });
        }

        private static JObject DocsGet(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: type", null, "invalid_params");
            }
            string member = ToolArgs.GetString(args, "member", null);
            Type type = ToolHelpers.FindTypeByFullName(typeName) ?? ToolHelpers.FindTypeByFullNameLoose(typeName);
            if (type == null)
            {
                return ToolResult.Error("Type not found: " + typeName, new JObject { ["type"] = typeName }, "not_found");
            }
            string url = BuildDocUrl(type, member);
            string pageName = DocsPageName(type) + (string.IsNullOrEmpty(member) ? string.Empty : "." + member);
            ResolveDocsRoot();
            bool installed = !string.IsNullOrEmpty(_docsRoot);
            string excerpt = null;
            string localPath = null;
            if (installed)
            {
                string folder = FindDocsFolder("ScriptReference");
                if (folder != null)
                {
                    string candidate = Path.Combine(folder, pageName.Replace('/', Path.DirectorySeparatorChar) + ".html");
                    if (File.Exists(candidate))
                    {
                        localPath = candidate;
                        try
                        {
                            string html = File.ReadAllText(candidate, Encoding.UTF8);
                            excerpt = ExtractText(html, 2000);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            return ToolResult.Success("Documentation entry for " + type.Name, new JObject
            {
                ["type"] = type.FullName,
                ["member"] = member,
                ["docsInstalled"] = installed,
                ["localFile"] = localPath,
                ["url"] = url,
                ["excerpt"] = excerpt,
                ["hint"] = installed ? null : "Local documentation is not installed; open the url in a browser."
            });
        }

        private static JObject DocsUrlAction(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: type", null, "invalid_params");
            }
            string member = ToolArgs.GetString(args, "member", null);
            Type type = ToolHelpers.FindTypeByFullName(typeName) ?? ToolHelpers.FindTypeByFullNameLoose(typeName);
            if (type == null)
            {
                return ToolResult.Error("Type not found: " + typeName, new JObject { ["type"] = typeName }, "not_found");
            }
            return ToolResult.Success("Documentation URL", new JObject
            {
                ["type"] = type.FullName,
                ["member"] = member,
                ["url"] = BuildDocUrl(type, member),
                ["docsUrlBase"] = DocsUrlBase()
            });
        }

        private static string ExtractText(string html, int maxLength)
        {
            if (string.IsNullOrEmpty(html))
            {
                return string.Empty;
            }
            string noScripts = Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            string text = Regex.Replace(noScripts, "<[^>]+>", " ");
            text = System.Net.WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, "\\s+", " ").Trim();
            return ToolHelpers.Truncate(text, maxLength);
        }

        private static List<Type> GetLoadedTypes()
        {
            lock (TypeCacheLock)
            {
                Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
                if (_typeCache != null && _cachedAssemblyCount == assemblies.Length)
                {
                    return _typeCache;
                }
                var list = new List<Type>(65536);
                for (int i = 0; i < assemblies.Length; i++)
                {
                    Assembly assembly = assemblies[i];
                    if (assembly.IsDynamic)
                    {
                        continue;
                    }
                    Type[] types;
                    try
                    {
                        types = assembly.GetTypes();
                    }
                    catch (ReflectionTypeLoadException ex)
                    {
                        types = ex.Types.Where(t => t != null).ToArray();
                    }
                    catch
                    {
                        continue;
                    }
                    for (int j = 0; j < types.Length; j++)
                    {
                        Type type = types[j];
                        if (type == null || type.FullName == null)
                        {
                            continue;
                        }
                        if (type.Name.IndexOf('<') >= 0)
                        {
                            continue;
                        }
                        list.Add(type);
                    }
                }
                _typeCache = list;
                _cachedAssemblyCount = assemblies.Length;
                return list;
            }
        }

        private static List<Type> FindTypesByQuery(string query, string namespaceFilter, string assemblyFilter, int limit)
        {
            List<Type> all = GetLoadedTypes();
            string q = (query ?? string.Empty).Trim();
            var scored = new List<KeyValuePair<int, Type>>();
            for (int i = 0; i < all.Count; i++)
            {
                Type type = all[i];
                if (!string.IsNullOrEmpty(namespaceFilter) && (type.Namespace == null || type.Namespace.IndexOf(namespaceFilter, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(assemblyFilter) && !string.Equals(type.Assembly.GetName().Name, assemblyFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                int score = -1;
                if (string.Equals(type.Name, q, StringComparison.OrdinalIgnoreCase))
                {
                    score = 0;
                }
                else if (type.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                {
                    score = 1;
                }
                else if (type.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score = 2;
                }
                else if (type.FullName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score = 3;
                }
                if (score >= 0)
                {
                    scored.Add(new KeyValuePair<int, Type>(score, type));
                }
            }
            return scored
                .OrderBy(p => p.Key)
                .ThenBy(p => p.Value.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Value)
                .Take(Math.Max(1, limit))
                .ToList();
        }

        private static JObject ReflectFindType(JObject args)
        {
            string query = ToolArgs.GetString(args, "query", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(query))
            {
                return ToolResult.Error("Missing required argument: query", null, "invalid_params");
            }
            int limit = ToolArgs.GetInt(args, "limit", 20);
            if (limit < 1)
            {
                limit = 20;
            }
            List<Type> results = FindTypesByQuery(query, ToolArgs.GetString(args, "namespace", null), ToolArgs.GetString(args, "assembly", null), limit);
            var types = new JArray();
            for (int i = 0; i < results.Count; i++)
            {
                types.Add(TypeSummary(results[i]));
            }
            return ToolResult.Success("Found " + types.Count + " type(s)", new JObject
            {
                ["query"] = query,
                ["count"] = types.Count,
                ["types"] = types
            });
        }

        private static JObject TypeSummary(Type type)
        {
            return new JObject
            {
                ["fullName"] = type.FullName,
                ["name"] = type.Name,
                ["namespace"] = type.Namespace,
                ["assembly"] = type.Assembly.GetName().Name,
                ["kind"] = TypeKind(type),
                ["isPublic"] = type.IsPublic || type.IsNestedPublic,
                ["baseType"] = type.BaseType != null ? type.BaseType.FullName : null
            };
        }

        private static string TypeKind(Type type)
        {
            if (type.IsEnum)
            {
                return "enum";
            }
            if (type.IsInterface)
            {
                return "interface";
            }
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                return "delegate";
            }
            if (type.IsValueType)
            {
                return "struct";
            }
            return "class";
        }

        private static JObject ReflectGetType(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: type", null, "invalid_params");
            }
            Type type = ToolHelpers.FindTypeByFullName(typeName) ?? ToolHelpers.FindTypeByFullNameLoose(typeName);
            if (type == null)
            {
                return ToolResult.Error("Type not found: " + typeName, new JObject { ["type"] = typeName }, "not_found");
            }
            bool includeMembers = ToolArgs.GetBool(args, "includeMembers", true);
            bool includeInherited = ToolArgs.GetBool(args, "includeInherited", false);
            bool includeNonPublic = ToolArgs.GetBool(args, "includeNonPublic", false);
            int maxMembers = ToolArgs.GetInt(args, "maxMembers", 200);
            if (maxMembers < 1)
            {
                maxMembers = 200;
            }
            JObject data = TypeSummary(type);
            data["isAbstract"] = type.IsAbstract;
            data["isSealed"] = type.IsSealed;
            data["isGenericType"] = type.IsGenericType;
            data["docsUrl"] = BuildDocUrl(type, null);
            var interfaces = new JArray();
            foreach (Type iface in type.GetInterfaces().OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase))
            {
                interfaces.Add(iface.FullName);
            }
            data["interfaces"] = interfaces;
            if (includeMembers)
            {
                data["members"] = DescribeMembers(type, null, includeInherited, includeNonPublic, maxMembers, out bool truncated);
                data["membersTruncated"] = truncated;
            }
            return ToolResult.Success("Type info for " + type.Name, data);
        }

        private static JObject ReflectGetMember(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "name", null));
            if (string.IsNullOrEmpty(typeName))
            {
                return ToolResult.Error("Missing required argument: type", null, "invalid_params");
            }
            string memberName = ToolArgs.GetString(args, "member", ToolArgs.GetString(args, "member_name", null));
            if (string.IsNullOrEmpty(memberName))
            {
                return ToolResult.Error("Missing required argument: member", null, "invalid_params");
            }
            Type type = ToolHelpers.FindTypeByFullName(typeName) ?? ToolHelpers.FindTypeByFullNameLoose(typeName);
            if (type == null)
            {
                return ToolResult.Error("Type not found: " + typeName, new JObject { ["type"] = typeName }, "not_found");
            }
            bool includeNonPublic = ToolArgs.GetBool(args, "includeNonPublic", false);
            bool includeInherited = ToolArgs.GetBool(args, "includeInherited", true);
            int maxMembers = ToolArgs.GetInt(args, "maxMembers", 50);
            if (maxMembers < 1)
            {
                maxMembers = 50;
            }
            JArray members = DescribeMembers(type, memberName, includeInherited, includeNonPublic, maxMembers, out bool truncated);
            if (members.Count == 0)
            {
                return ToolResult.Error("Member not found: " + type.Name + "." + memberName, new JObject
                {
                    ["type"] = type.FullName,
                    ["member"] = memberName
                }, "not_found");
            }
            return ToolResult.Success("Found " + members.Count + " member(s)", new JObject
            {
                ["type"] = type.FullName,
                ["member"] = memberName,
                ["count"] = members.Count,
                ["truncated"] = truncated,
                ["docsUrl"] = BuildDocUrl(type, memberName),
                ["members"] = members
            });
        }

        private static JArray DescribeMembers(Type type, string nameFilter, bool includeInherited, bool includeNonPublic, int maxMembers, out bool truncated)
        {
            truncated = false;
            var members = new JArray();
            BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            if (includeNonPublic)
            {
                flags |= BindingFlags.NonPublic;
            }
            if (!includeInherited)
            {
                flags |= BindingFlags.DeclaredOnly;
            }
            else
            {
                flags |= BindingFlags.FlattenHierarchy;
            }
            MemberInfo[] all = type.GetMembers(flags);
            foreach (MemberInfo member in all.OrderBy(m => m.MemberType).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (member.MemberType == MemberTypes.NestedType)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(nameFilter) && !string.Equals(member.Name, nameFilter, StringComparison.OrdinalIgnoreCase) && !string.Equals(member.Name, ".ctor", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (member.DeclaringType == typeof(object) && includeInherited && includeNonPublic == false && nameFilter == null)
                {
                    continue;
                }
                JObject described = DescribeMember(member);
                if (described == null)
                {
                    continue;
                }
                if (members.Count >= maxMembers)
                {
                    truncated = true;
                    break;
                }
                members.Add(described);
            }
            return members;
        }

        private static JObject DescribeMember(MemberInfo member)
        {
            try
            {
                switch (member.MemberType)
                {
                    case MemberTypes.Method:
                        {
                            MethodInfo method = (MethodInfo)member;
                            if (method.IsSpecialName)
                            {
                                return null;
                            }
                            return new JObject
                            {
                                ["kind"] = "method",
                                ["name"] = method.Name,
                                ["signature"] = FormatMethod(method),
                                ["isStatic"] = method.IsStatic,
                                ["isPublic"] = method.IsPublic,
                                ["returnType"] = PrettyTypeName(method.ReturnType),
                                ["parameters"] = FormatParameters(method.GetParameters())
                            };
                        }
                    case MemberTypes.Constructor:
                        {
                            ConstructorInfo ctor = (ConstructorInfo)member;
                            return new JObject
                            {
                                ["kind"] = "constructor",
                                ["name"] = ".ctor",
                                ["signature"] = ctor.DeclaringType.Name + "(" + FormatParameterList(ctor.GetParameters()) + ")",
                                ["isStatic"] = ctor.IsStatic,
                                ["isPublic"] = ctor.IsPublic,
                                ["parameters"] = FormatParameters(ctor.GetParameters())
                            };
                        }
                    case MemberTypes.Property:
                        {
                            PropertyInfo property = (PropertyInfo)member;
                            bool canRead = property.GetGetMethod(true) != null;
                            bool canWrite = property.GetSetMethod(true) != null;
                            return new JObject
                            {
                                ["kind"] = "property",
                                ["name"] = property.Name,
                                ["signature"] = PrettyTypeName(property.PropertyType) + " " + property.Name + " { " + (canRead ? "get; " : string.Empty) + (canWrite ? "set; " : string.Empty) + "}",
                                ["isStatic"] = (property.GetGetMethod(true) ?? property.GetSetMethod(true) ?? (MethodInfo)null) != null && (property.GetGetMethod(true) ?? property.GetSetMethod(true)).IsStatic,
                                ["isPublic"] = canRead || canWrite,
                                ["propertyType"] = PrettyTypeName(property.PropertyType),
                                ["canRead"] = canRead,
                                ["canWrite"] = canWrite
                            };
                        }
                    case MemberTypes.Field:
                        {
                            FieldInfo field = (FieldInfo)member;
                            return new JObject
                            {
                                ["kind"] = "field",
                                ["name"] = field.Name,
                                ["signature"] = PrettyTypeName(field.FieldType) + " " + field.Name,
                                ["isStatic"] = field.IsStatic,
                                ["isPublic"] = field.IsPublic,
                                ["fieldType"] = PrettyTypeName(field.FieldType)
                            };
                        }
                    case MemberTypes.Event:
                        {
                            EventInfo evt = (EventInfo)member;
                            return new JObject
                            {
                                ["kind"] = "event",
                                ["name"] = evt.Name,
                                ["signature"] = "event " + PrettyTypeName(evt.EventHandlerType) + " " + evt.Name,
                                ["isStatic"] = false,
                                ["isPublic"] = true
                            };
                        }
                    default:
                        return null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static string FormatMethod(MethodInfo method)
        {
            string prefix = PrettyTypeName(method.ReturnType) + " " + method.Name;
            if (method.IsGenericMethodDefinition)
            {
                prefix += "<" + string.Join(", ", method.GetGenericArguments().Select(a => a.Name).ToArray()) + ">";
            }
            return prefix + "(" + FormatParameterList(method.GetParameters()) + ")";
        }

        private static string FormatParameterList(ParameterInfo[] parameters)
        {
            return string.Join(", ", parameters.Select(p =>
            {
                string text = PrettyTypeName(p.ParameterType) + " " + p.Name;
                if (p.IsOptional)
                {
                    text += " = " + (p.DefaultValue != null ? p.DefaultValue.ToString() : "null");
                }
                return text;
            }).ToArray());
        }

        private static JArray FormatParameters(ParameterInfo[] parameters)
        {
            var array = new JArray();
            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterInfo p = parameters[i];
                array.Add(new JObject
                {
                    ["name"] = p.Name,
                    ["type"] = PrettyTypeName(p.ParameterType),
                    ["optional"] = p.IsOptional,
                    ["out"] = p.IsOut,
                    ["params"] = p.GetCustomAttributes(typeof(ParamArrayAttribute), false).Length > 0
                });
            }
            return array;
        }

        private static string PrettyTypeName(Type type)
        {
            if (type == null)
            {
                return "void";
            }
            if (type == typeof(void))
            {
                return "void";
            }
            if (type.IsByRef)
            {
                return PrettyTypeName(type.GetElementType()) + "&";
            }
            if (type.IsArray)
            {
                return PrettyTypeName(type.GetElementType()) + "[]";
            }
            if (type.IsGenericType)
            {
                string name = type.Name;
                int tick = name.IndexOf('`');
                if (tick >= 0)
                {
                    name = name.Substring(0, tick);
                }
                return name + "<" + string.Join(", ", type.GetGenericArguments().Select(PrettyTypeName).ToArray()) + ">";
            }
            return type.Name;
        }

        private static JObject ReflectListAssemblies()
        {
            var list = new JArray();
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly assembly = assemblies[i];
                if (assembly.IsDynamic)
                {
                    continue;
                }
                string location = null;
                try
                {
                    location = McpCompat.GetAssemblyLocation(assembly);
                }
                catch
                {
                }
                list.Add(new JObject
                {
                    ["name"] = assembly.GetName().Name,
                    ["version"] = assembly.GetName().Version != null ? assembly.GetName().Version.ToString() : null,
                    ["location"] = location
                });
            }
            return ToolResult.Success("Loaded assemblies: " + list.Count, new JObject
            {
                ["count"] = list.Count,
                ["assemblies"] = list
            });
        }
    }
}
