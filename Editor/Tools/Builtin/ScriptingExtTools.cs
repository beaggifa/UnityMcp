using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class ScriptingExtTools
    {
        [McpTool("execute_code", Description = "Compile and run a C# snippet or full class in the Unity Editor using Roslyn (when Microsoft.CodeAnalysis.CSharp is available).", Groups = new[] { "scripting_ext" }, TimeoutSeconds = 60)]
        public static JObject execute_code(JObject args, McpToolContext ctx)
        {
            string code = ToolArgs.GetString(args, "code", ToolArgs.GetString(args, "source", null));
            if (string.IsNullOrWhiteSpace(code))
            {
                return ToolResult.Error("Missing required argument: code", null, "invalid_params");
            }
            Type compilationType = FindRoslynCompilationType();
            if (compilationType == null)
            {
                return ToolResult.Error("Roslyn (Microsoft.CodeAnalysis.CSharp) is not available in this Unity Editor process; execute_code cannot run", new JObject
                {
                    ["roslynAvailable"] = false
                }, "roslyn_unavailable");
            }
            try
            {
                return CompileAndRun(compilationType, code);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("execute_code failed: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
        }

        public static JObject execute_code_Schema()
        {
            return ToolSchemaBuilder.Require(
                ToolSchemaBuilder.ObjectSchema("Compile and execute C# code in the Unity Editor process via Roslyn. Statements are wrapped in a static Execute method; full class sources are compiled as-is and their Execute() method (or first parameterless static method) is invoked.",
                    ToolSchemaBuilder.Prop("code", ToolSchemaBuilder.String("C# statements (with optional return) or a full compilation unit containing a static Execute() method")),
                    ToolSchemaBuilder.Prop("source", ToolSchemaBuilder.String("Alias for code"))),
                "code");
        }

        public static Type FindRoslynCompilationType()
        {
            try
            {
                Type direct = Type.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilation, Microsoft.CodeAnalysis.CSharp", false);
                if (direct != null)
                {
                    return direct;
                }
                foreach (Assembly assembly in McpCompat.GetLoadedAssemblies())
                {
                    if (string.Equals(assembly.GetName().Name, "Microsoft.CodeAnalysis.CSharp", StringComparison.OrdinalIgnoreCase))
                    {
                        Type type = assembly.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilation");
                        if (type != null)
                        {
                            return type;
                        }
                    }
                }
                Assembly loaded = Assembly.Load(new AssemblyName("Microsoft.CodeAnalysis.CSharp"));
                return loaded != null ? loaded.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilation") : null;
            }
            catch
            {
                return null;
            }
        }

        private static JObject CompileAndRun(Type compilationType, string code)
        {
            string source = BuildExecutableSource(code);
            MethodInfo createMethod = FindCompilationCreate(compilationType);
            if (createMethod == null)
            {
                return ToolResult.Error("Unsupported Roslyn version: CSharpCompilation.Create with options was not found", null, "roslyn_unsupported");
            }
            ParameterInfo[] createParams = createMethod.GetParameters();
            Type syntaxTreeEnumerable = createParams[1].ParameterType;
            Type metadataRefEnumerable = createParams[2].ParameterType;
            Type syntaxTreeType = syntaxTreeEnumerable.IsGenericType ? syntaxTreeEnumerable.GetGenericArguments()[0] : syntaxTreeEnumerable.GetElementType();
            Type metadataRefType = metadataRefEnumerable.IsGenericType ? metadataRefEnumerable.GetGenericArguments()[0] : metadataRefEnumerable.GetElementType();
            Type optionsType = createParams[3].ParameterType;

            MethodInfo parseText = FindSyntaxTreeParseText(compilationType.Assembly);
            if (parseText == null)
            {
                return ToolResult.Error("Unsupported Roslyn version: CSharpSyntaxTree.ParseText was not found", null, "roslyn_unsupported");
            }
            ParameterInfo[] parseParams = parseText.GetParameters();
            var parseArgs = new object[parseParams.Length];
            parseArgs[0] = source;
            for (int i = 1; i < parseParams.Length; i++)
            {
                parseArgs[i] = DefaultValueFor(parseParams[i].ParameterType);
            }
            object syntaxTree = parseText.Invoke(null, parseArgs);

            Array trees = Array.CreateInstance(syntaxTreeType, 1);
            trees.SetValue(syntaxTree, 0);

            ConstructorInfo optionsCtor = FindOptionsConstructor(optionsType);
            if (optionsCtor == null)
            {
                return ToolResult.Error("Unsupported Roslyn version: CSharpCompilationOptions constructor was not found", null, "roslyn_unsupported");
            }
            Type outputKindType = optionsCtor.GetParameters()[0].ParameterType;
            object outputKind = Enum.Parse(outputKindType, "DynamicallyLinkedLibrary");
            object options = optionsCtor.Invoke(new[] { outputKind });

            MethodInfo createReference = metadataRefType.GetMethod("CreateFromFile", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (createReference == null)
            {
                return ToolResult.Error("Unsupported Roslyn version: MetadataReference.CreateFromFile was not found", null, "roslyn_unsupported");
            }
            var referenceList = new List<object>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in CollectReferencePaths())
            {
                if (!seenPaths.Add(path))
                {
                    continue;
                }
                try
                {
                    object reference = createReference.Invoke(null, new object[] { path });
                    if (reference != null)
                    {
                        referenceList.Add(reference);
                    }
                }
                catch
                {
                    // skip assemblies that cannot be referenced (e.g. dynamic or in-memory)
                }
            }
            Array references = Array.CreateInstance(metadataRefType, referenceList.Count);
            for (int i = 0; i < referenceList.Count; i++)
            {
                references.SetValue(referenceList[i], i);
            }

            object compilation = createMethod.Invoke(null, new object[] { "UnityMcpDynamicSnippet", trees, references, options });
            JArray diagnostics = CollectDiagnostics(compilationType, compilation, out bool hasErrors);
            if (hasErrors)
            {
                return ToolResult.Error("Compilation failed", new JObject
                {
                    ["diagnostics"] = diagnostics,
                    ["referenceCount"] = referenceList.Count
                }, "compile_error");
            }
            MethodInfo emit = compilationType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "Emit" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Stream));
            if (emit == null)
            {
                return ToolResult.Error("Unsupported Roslyn version: Compilation.Emit(Stream) was not found", null, "roslyn_unsupported");
            }
            using (var stream = new MemoryStream())
            {
                object emitResult = emit.Invoke(compilation, new object[] { stream });
                bool success = emitResult != null && GetBoolProperty(emitResult, "Success");
                if (!success)
                {
                    JArray emitDiagnostics = GetDiagnosticsFromResult(emitResult);
                    return ToolResult.Error("Compilation emit failed", new JObject { ["diagnostics"] = emitDiagnostics }, "compile_error");
                }
                byte[] bytes = stream.ToArray();
                Assembly assembly = McpCompat.LoadAssemblyFromBytes(bytes);
                if (assembly == null)
                {
                    return ToolResult.Error("Failed to load compiled assembly", null, "load_failed");
                }
                Type entryType = FindEntryType(assembly);
                if (entryType == null)
                {
                    return ToolResult.Error("Compiled assembly has no static Execute method or parameterless static method to invoke", null, "no_entry_point");
                }
                MethodInfo entry = FindEntryMethod(entryType);
                if (entry == null)
                {
                    return ToolResult.Error("No parameterless static method found on " + entryType.FullName, null, "no_entry_point");
                }
                object[] invokeArgs = entry.GetParameters().Length == 0 ? new object[0] : null;
                if (invokeArgs == null)
                {
                    return ToolResult.Error("Entry method " + entry.Name + " must have no parameters", null, "no_entry_point");
                }
                object result;
                try
                {
                    result = entry.Invoke(null, invokeArgs);
                }
                catch (TargetInvocationException tie)
                {
                    Exception inner = tie.InnerException ?? tie;
                    return ToolResult.Error("Code threw " + inner.GetType().Name + ": " + inner.Message, new JObject
                    {
                        ["entryType"] = entryType.FullName,
                        ["entryMethod"] = entry.Name,
                        ["exception"] = inner.GetType().FullName,
                        ["stackTrace"] = inner.StackTrace ?? string.Empty
                    }, "runtime_exception");
                }
                return ToolResult.Success("Code executed", new JObject
                {
                    ["entryType"] = entryType.FullName,
                    ["entryMethod"] = entry.Name,
                    ["result"] = ToJToken(result),
                    ["diagnostics"] = diagnostics,
                    ["referenceCount"] = referenceList.Count
                });
            }
        }

        private static string BuildExecutableSource(string code)
        {
            bool looksLikeFullSource = Regex.IsMatch(code, @"\b(?:class|struct)\s+\w+");
            if (looksLikeFullSource)
            {
                return code;
            }
            bool hasReturn = Regex.IsMatch(code, @"\breturn\b");
            string preamble = "using System;\nusing System.Linq;\nusing System.Collections.Generic;\nusing System.Text;\nusing UnityEngine;\nusing UnityEditor;\nusing Newtonsoft.Json.Linq;\n\n";
            if (hasReturn)
            {
                return preamble + "public static class __McpCode\n{\n    public static object Execute()\n    {\n" + code + "\n    }\n}\n";
            }
            return preamble + "public static class __McpCode\n{\n    public static object Execute()\n    {\n" + code + "\n        return null;\n    }\n}\n";
        }

        private static MethodInfo FindCompilationCreate(Type compilationType)
        {
            return compilationType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "Create" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(string))
                .FirstOrDefault(m => m.GetParameters()[3].ParameterType.Name == "CSharpCompilationOptions");
        }

        private static MethodInfo FindSyntaxTreeParseText(Assembly csharpAssembly)
        {
            Type treeType = csharpAssembly.GetType("Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree");
            if (treeType == null)
            {
                return null;
            }
            return treeType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "ParseText" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string))
                .OrderBy(m => m.GetParameters().Length)
                .FirstOrDefault();
        }

        private static ConstructorInfo FindOptionsConstructor(Type optionsType)
        {
            return optionsType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Where(c => c.GetParameters().Length >= 1 && c.GetParameters()[0].ParameterType.Name == "OutputKind")
                .OrderBy(c => c.GetParameters().Length)
                .FirstOrDefault();
        }

        private static object DefaultValueFor(Type type)
        {
            if (type == typeof(CancellationToken))
            {
                return CancellationToken.None;
            }
            if (type.IsValueType)
            {
                return Activator.CreateInstance(type);
            }
            return null;
        }

        private static IEnumerable<string> CollectReferencePaths()
        {
            var paths = new List<string>();
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                string location = null;
                try
                {
                    location = McpCompat.GetAssemblyLocation(assemblies[i]);
                }
                catch
                {
                }
                if (!string.IsNullOrEmpty(location) && File.Exists(location) && location.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(location);
                }
            }
            Type[] requiredTypes = { typeof(object), typeof(Enumerable), typeof(Debug), typeof(UnityEditor.Editor), typeof(JsonConvert), typeof(JObject) };
            for (int i = 0; i < requiredTypes.Length; i++)
            {
                try
                {
                    string location = McpCompat.GetAssemblyLocation(requiredTypes[i].Assembly);
                    if (!string.IsNullOrEmpty(location) && File.Exists(location))
                    {
                        paths.Add(location);
                    }
                }
                catch
                {
                }
            }
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static JArray CollectDiagnostics(Type compilationType, object compilation, out bool hasErrors)
        {
            hasErrors = false;
            var result = new JArray();
            MethodInfo getDiagnostics = compilationType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "GetDiagnostics")
                .OrderBy(m => m.GetParameters().Length)
                .FirstOrDefault();
            if (getDiagnostics == null)
            {
                return result;
            }
            ParameterInfo[] parameters = getDiagnostics.GetParameters();
            var args = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                args[i] = DefaultValueFor(parameters[i].ParameterType);
            }
            object diagnosticsObj = getDiagnostics.Invoke(compilation, args);
            System.Collections.IEnumerable enumerable = diagnosticsObj as System.Collections.IEnumerable;
            if (enumerable == null)
            {
                return result;
            }
            foreach (object diagnostic in enumerable)
            {
                if (diagnostic == null)
                {
                    continue;
                }
                string severity = GetPropertyString(diagnostic, "Severity");
                string message = diagnostic.ToString();
                if (severity == "Error")
                {
                    hasErrors = true;
                }
                result.Add(new JObject
                {
                    ["severity"] = severity,
                    ["id"] = GetPropertyString(diagnostic, "Id"),
                    ["message"] = ToolHelpers.Truncate(message, 1000)
                });
            }
            return result;
        }

        private static JArray GetDiagnosticsFromResult(object emitResult)
        {
            var result = new JArray();
            if (emitResult == null)
            {
                return result;
            }
            System.Collections.IEnumerable diagnostics = emitResult.GetType().GetProperty("Diagnostics") != null
                ? emitResult.GetType().GetProperty("Diagnostics").GetValue(emitResult, null) as System.Collections.IEnumerable
                : null;
            if (diagnostics == null)
            {
                return result;
            }
            foreach (object diagnostic in diagnostics)
            {
                if (diagnostic == null)
                {
                    continue;
                }
                result.Add(new JObject
                {
                    ["severity"] = GetPropertyString(diagnostic, "Severity"),
                    ["id"] = GetPropertyString(diagnostic, "Id"),
                    ["message"] = ToolHelpers.Truncate(diagnostic.ToString(), 1000)
                });
            }
            return result;
        }

        private static string GetPropertyString(object target, string name)
        {
            PropertyInfo property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null)
            {
                return string.Empty;
            }
            object value = property.GetValue(target, null);
            return value != null ? value.ToString() : string.Empty;
        }

        private static bool GetBoolProperty(object target, string name)
        {
            PropertyInfo property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null)
            {
                return false;
            }
            object value = property.GetValue(target, null);
            return value is bool && (bool)value;
        }

        private static Type FindEntryType(Assembly assembly)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray();
            }
            Type byName = types.FirstOrDefault(t => t.Name == "__McpCode");
            if (byName != null && FindEntryMethod(byName) != null)
            {
                return byName;
            }
            return types.FirstOrDefault(t => FindEntryMethod(t) != null);
        }

        private static MethodInfo FindEntryMethod(Type type)
        {
            MethodInfo execute = type.GetMethod("Execute", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (execute != null)
            {
                return execute;
            }
            return type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.GetParameters().Length == 0 && !m.IsGenericMethod && m.DeclaringType == type);
        }

        private static JToken ToJToken(object value)
        {
            if (value == null)
            {
                return JValue.CreateNull();
            }
            JToken token = value as JToken;
            if (token != null)
            {
                return token.DeepClone();
            }
            if (value is string || value is bool || value is int || value is long || value is float || value is double || value is decimal || value is byte || value is short)
            {
                return new JValue(value);
            }
            try
            {
                var settings = new JsonSerializerSettings
                {
                    ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                    MaxDepth = 8,
                    NullValueHandling = NullValueHandling.Include
                };
                return JToken.FromObject(value, JsonSerializer.Create(settings));
            }
            catch
            {
                return new JValue(value.ToString());
            }
        }

        [McpTool("manage_scriptable_object", Description = "Create, inspect, modify, list and delete ScriptableObject assets under Assets/.", Groups = new[] { "scripting_ext" })]
        public static JObject manage_scriptable_object(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create":
                    return CreateObject(args);
                case "get":
                    return GetObject(args);
                case "set":
                    return SetObject(args);
                case "delete":
                    return DeleteObject(args);
                case "list":
                    return ListObjects(args);
                default:
                    return ToolResult.Error("Unknown action for manage_scriptable_object: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_scriptable_object_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create, inspect, modify, list and delete ScriptableObject assets.",
                new[] { "create", "get", "set", "delete", "list" },
                ToolSchemaBuilder.Prop("type", ToolSchemaBuilder.String("ScriptableObject type name (short or full)")),
                ToolSchemaBuilder.Prop("path", ToolSchemaBuilder.String("Asset path Assets/.../*.asset")),
                ToolSchemaBuilder.Prop("properties", ToolSchemaBuilder.AnyObject("Serialized field values keyed by property name")),
                ToolSchemaBuilder.Prop("limit", ToolSchemaBuilder.Integer("Maximum results for list")));
        }

        private static Type ResolveScriptableObjectType(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            string target = name.Trim();
            IEnumerable<Type> types = TypeCache.GetTypesDerivedFrom<ScriptableObject>();
            Type match = null;
            foreach (Type type in types)
            {
                if (type.IsAbstract || type.IsGenericTypeDefinition)
                {
                    continue;
                }
                if (string.Equals(type.FullName, target, StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }
                if (string.Equals(type.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    if (match == null || type.Namespace == "UnityEngine" || (type.Namespace != null && type.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal)))
                    {
                        match = type;
                    }
                }
            }
            return match;
        }

        private static JObject CreateObject(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "className", null));
            Type type = ResolveScriptableObjectType(typeName);
            if (type == null)
            {
                return ToolResult.Error("ScriptableObject type not found: " + typeName, null, "type_not_found");
            }
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null || !assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error("Invalid asset path; expected Assets/.../*.asset", null, "invalid_path");
            }
            if (File.Exists(ToolHelpers.AssetPathToFullPath(assetPath)))
            {
                return ToolResult.Error("Asset already exists: " + assetPath, new JObject { ["path"] = assetPath }, "already_exists");
            }
            ScriptableObject instance;
            try
            {
                instance = ScriptableObject.CreateInstance(type);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("Failed to create instance of " + type.Name + ": " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties != null && properties.Count > 0)
            {
                var serialized = new SerializedObject(instance);
                string error = ApplyProperties(serialized, instance, properties);
                if (error != null)
                {
                    UnityEngine.Object.DestroyImmediate(instance);
                    return ToolResult.Error(error, new JObject { ["type"] = type.Name }, "invalid_property");
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            try
            {
                ToolHelpers.EnsureAssetFolderForFile(assetPath);
                AssetDatabase.CreateAsset(instance, assetPath);
                EditorUtility.SetDirty(instance);
                AssetDatabase.SaveAssets();
            }
            catch (Exception ex)
            {
                UnityEngine.Object.DestroyImmediate(instance);
                return ToolResult.Error("Failed to save asset: " + ex.Message, ToolHelpers.SerializeException(ex), "exception");
            }
            return ToolResult.Success("ScriptableObject created: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["type"] = type.FullName,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["properties"] = DumpObject(instance)
            });
        }

        private static JObject GetObject(JObject args)
        {
            ScriptableObject instance = LoadByPath(args, out string assetPath, out string error, out string errorCode);
            if (instance == null)
            {
                return ToolResult.Error(error, null, errorCode);
            }
            return ToolResult.Success("ScriptableObject details", new JObject
            {
                ["path"] = assetPath,
                ["type"] = instance.GetType().FullName,
                ["guid"] = AssetDatabase.AssetPathToGUID(assetPath),
                ["properties"] = DumpObject(instance)
            });
        }

        private static JObject SetObject(JObject args)
        {
            ScriptableObject instance = LoadByPath(args, out string assetPath, out string error, out string errorCode);
            if (instance == null)
            {
                return ToolResult.Error(error, null, errorCode);
            }
            JObject properties = args != null ? args["properties"] as JObject : null;
            if (properties == null || properties.Count == 0)
            {
                return ToolResult.Error("Missing required argument: properties (non-empty object)", null, "invalid_params");
            }
            var serialized = new SerializedObject(instance);
            string applyError = ApplyProperties(serialized, instance, properties);
            if (applyError != null)
            {
                return ToolResult.Error(applyError, new JObject { ["properties"] = new JArray(properties.Properties().Select(p => p.Name)) }, "invalid_property");
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(instance);
            AssetDatabase.SaveAssets();
            return ToolResult.Success("ScriptableObject updated: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["type"] = instance.GetType().FullName,
                ["properties"] = DumpObject(instance)
            });
        }

        private static JObject DeleteObject(JObject args)
        {
            string assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                return ToolResult.Error("Missing or invalid path", null, "invalid_path");
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                return ToolResult.Error("Asset not found: " + assetPath, null, "not_found");
            }
            bool deleted = AssetDatabase.DeleteAsset(assetPath);
            return ToolResult.Success(deleted ? "Deleted " + assetPath : "Delete failed: " + assetPath, new JObject
            {
                ["path"] = assetPath,
                ["deleted"] = deleted
            });
        }

        private static JObject ListObjects(JObject args)
        {
            string typeName = ToolArgs.GetString(args, "type", ToolArgs.GetString(args, "className", null));
            string search = "t:ScriptableObject";
            Type filterType = null;
            if (!string.IsNullOrEmpty(typeName))
            {
                filterType = ResolveScriptableObjectType(typeName);
                if (filterType == null)
                {
                    return ToolResult.Error("ScriptableObject type not found: " + typeName, null, "type_not_found");
                }
                search = "t:" + filterType.Name;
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
            string[] guids = AssetDatabase.FindAssets(search, new[] { "Assets" });
            var paths = guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            if (filterType != null)
            {
                paths = paths.Where(p =>
                {
                    ScriptableObject candidate = AssetDatabase.LoadAssetAtPath<ScriptableObject>(p);
                    return candidate != null && candidate.GetType() == filterType;
                }).ToList();
                if (paths.Count == 0)
                {
                    foreach (string assetPath in AssetDatabase.GetAllAssetPaths())
                    {
                        if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal) || !assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        ScriptableObject candidate = AssetDatabase.LoadAssetAtPath<ScriptableObject>(assetPath);
                        if (candidate != null && candidate.GetType() == filterType)
                        {
                            paths.Add(assetPath);
                        }
                    }
                    paths = paths.Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
            var items = new JArray();
            for (int i = 0; i < paths.Count && i < limit; i++)
            {
                ScriptableObject obj = AssetDatabase.LoadAssetAtPath<ScriptableObject>(paths[i]);
                items.Add(new JObject
                {
                    ["path"] = paths[i],
                    ["type"] = obj != null ? obj.GetType().FullName : null,
                    ["guid"] = AssetDatabase.AssetPathToGUID(paths[i])
                });
            }
            return ToolResult.Success("Found " + paths.Count + " ScriptableObject asset(s)", new JObject
            {
                ["search"] = search,
                ["count"] = items.Count,
                ["total"] = paths.Count,
                ["truncated"] = paths.Count > items.Count,
                ["assets"] = items
            });
        }

        private static ScriptableObject LoadByPath(JObject args, out string assetPath, out string error, out string errorCode)
        {
            error = null;
            errorCode = null;
            assetPath = ToolHelpers.NormalizeAssetPath(ToolArgs.GetString(args, "path", null));
            if (assetPath == null)
            {
                error = "Missing or invalid path; must be under Assets/";
                errorCode = "invalid_path";
                return null;
            }
            string fullPath = ToolHelpers.AssetPathToFullPath(assetPath);
            if (fullPath == null || !File.Exists(fullPath))
            {
                error = "Asset not found: " + assetPath;
                errorCode = "not_found";
                return null;
            }
            ScriptableObject instance = AssetDatabase.LoadAssetAtPath<ScriptableObject>(assetPath);
            if (instance == null)
            {
                error = "Asset is not a ScriptableObject: " + assetPath;
                errorCode = "not_scriptable_object";
                return null;
            }
            return instance;
        }

        private static JObject DumpObject(ScriptableObject instance)
        {
            var serialized = new SerializedObject(instance);
            var obj = new JObject();
            SerializedProperty iterator = serialized.GetIterator();
            bool hasNext = iterator.NextVisible(true);
            while (hasNext)
            {
                if (iterator.depth == 0)
                {
                    obj[iterator.name] = DumpProperty(iterator.Copy(), 0);
                }
                hasNext = iterator.NextVisible(false);
            }
            return obj;
        }

        private static JObject DumpChildren(SerializedProperty parent)
        {
            var obj = new JObject();
            SerializedProperty iterator = parent.Copy();
            int baseDepth = iterator.depth;
            bool hasNext = iterator.NextVisible(true);
            while (hasNext && iterator.depth > baseDepth)
            {
                if (iterator.depth == baseDepth + 1)
                {
                    obj[iterator.name] = DumpProperty(iterator.Copy(), 0);
                }
                hasNext = iterator.NextVisible(false);
            }
            return obj;
        }

        private static JToken DumpProperty(SerializedProperty property, int depth)
        {
            if (property.isArray && property.propertyType != SerializedPropertyType.String)
            {
                var array = new JArray();
                int count = Math.Min(property.arraySize, 200);
                for (int i = 0; i < count; i++)
                {
                    SerializedProperty element = property.GetArrayElementAtIndex(i);
                    if (element.propertyType == SerializedPropertyType.Generic && !element.isArray)
                    {
                        array.Add(depth < 2 ? DumpChildren(element) : new JObject());
                    }
                    else
                    {
                        array.Add(DumpProperty(element, depth + 1));
                    }
                }
                return array;
            }
            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer:
                    return new JValue(property.intValue);
                case SerializedPropertyType.Boolean:
                    return new JValue(property.boolValue);
                case SerializedPropertyType.Float:
                    return new JValue(property.floatValue);
                case SerializedPropertyType.String:
                    return new JValue(property.stringValue);
                case SerializedPropertyType.Color:
                    return ToolHelpers.ToColorToken(property.colorValue);
                case SerializedPropertyType.ObjectReference:
                    UnityEngine.Object obj = property.objectReferenceValue;
                    if (obj == null)
                    {
                        return JValue.CreateNull();
                    }
                    string assetPath = AssetDatabase.GetAssetPath(obj);
                    return string.IsNullOrEmpty(assetPath) ? new JValue(obj.name) : new JValue(assetPath);
                case SerializedPropertyType.LayerMask:
                    return new JValue(property.intValue);
                case SerializedPropertyType.Enum:
                    string[] enumNames = property.enumNames;
                    int index = property.enumValueIndex;
                    if (enumNames != null && index >= 0 && index < enumNames.Length)
                    {
                        return new JValue(enumNames[index]);
                    }
                    return new JValue(property.intValue);
                case SerializedPropertyType.Vector2:
                    return new JArray(property.vector2Value.x, property.vector2Value.y);
                case SerializedPropertyType.Vector3:
                    return ToolHelpers.ToVector3Token(property.vector3Value);
                case SerializedPropertyType.Vector4:
                    return new JArray(property.vector4Value.x, property.vector4Value.y, property.vector4Value.z, property.vector4Value.w);
                case SerializedPropertyType.Rect:
                    Rect rect = property.rectValue;
                    return new JObject { ["x"] = rect.x, ["y"] = rect.y, ["width"] = rect.width, ["height"] = rect.height };
                case SerializedPropertyType.Bounds:
                    Bounds bounds = property.boundsValue;
                    return new JObject { ["center"] = ToolHelpers.ToVector3Token(bounds.center), ["extents"] = ToolHelpers.ToVector3Token(bounds.extents) };
                case SerializedPropertyType.Quaternion:
                    Quaternion q = property.quaternionValue;
                    return new JArray(q.x, q.y, q.z, q.w);
                case SerializedPropertyType.AnimationCurve:
                    return new JValue(property.animationCurveValue != null ? property.animationCurveValue.ToString() : "null");
                case SerializedPropertyType.Generic:
                    return depth < 2 ? DumpChildren(property) : new JObject();
                default:
                    return new JValue(property.ToString());
            }
        }

        private static string ApplyProperties(SerializedObject serialized, UnityEngine.Object target, JObject properties)
        {
            foreach (JProperty property in properties.Properties())
            {
                SerializedProperty sp = FindPropertyPath(serialized, property.Name);
                if (sp != null)
                {
                    string error = SetSerializedProperty(sp, property.Value, 0);
                    if (error != null)
                    {
                        return error;
                    }
                    continue;
                }
                if (property.Name.IndexOf('.') >= 0)
                {
                    string[] segments = property.Name.Split('.');
                    SerializedProperty current = FindDirectProperty(serialized, segments[0]);
                    if (current == null)
                    {
                        return "Serialized property not found: " + property.Name;
                    }
                    for (int i = 1; i < segments.Length && current != null; i++)
                    {
                        current = FindChildProperty(current, segments[i]);
                    }
                    if (current == null)
                    {
                        return "Serialized property not found: " + property.Name;
                    }
                    string nestedError = SetSerializedProperty(current, property.Value, 0);
                    if (nestedError != null)
                    {
                        return nestedError;
                    }
                    continue;
                }
                string reflectionError = SetViaReflection(target, property.Name, property.Value);
                if (reflectionError != null)
                {
                    return reflectionError;
                }
            }
            return null;
        }

        private static SerializedProperty FindPropertyPath(SerializedObject serialized, string name)
        {
            SerializedProperty direct = serialized.FindProperty(name);
            if (direct != null)
            {
                return direct;
            }
            SerializedProperty iterator = serialized.GetIterator();
            bool hasNext = iterator.NextVisible(true);
            while (hasNext)
            {
                if (string.Equals(iterator.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return serialized.FindProperty(iterator.propertyPath);
                }
                hasNext = iterator.NextVisible(true);
            }
            return null;
        }

        private static SerializedProperty FindDirectProperty(SerializedObject serialized, string name)
        {
            SerializedProperty direct = serialized.FindProperty(name);
            if (direct != null)
            {
                return direct;
            }
            SerializedProperty iterator = serialized.GetIterator();
            bool hasNext = iterator.NextVisible(true);
            while (hasNext)
            {
                if (iterator.depth == 0 && string.Equals(iterator.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return serialized.FindProperty(iterator.propertyPath);
                }
                hasNext = iterator.NextVisible(false);
                if (iterator.depth <= 0 && !hasNext)
                {
                    break;
                }
                if (iterator.depth == 0 && string.Equals(iterator.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return serialized.FindProperty(iterator.propertyPath);
                }
            }
            return null;
        }

        private static SerializedProperty FindChildProperty(SerializedProperty parent, string name)
        {
            SerializedProperty iterator = parent.Copy();
            int baseDepth = iterator.depth;
            if (!iterator.NextVisible(true))
            {
                return null;
            }
            if (iterator.depth <= baseDepth)
            {
                return null;
            }
            while (iterator.depth > baseDepth)
            {
                if (iterator.depth == baseDepth + 1 && string.Equals(iterator.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return iterator.Copy();
                }
                if (!iterator.NextVisible(false))
                {
                    break;
                }
            }
            return null;
        }

        private static string SetSerializedProperty(SerializedProperty property, JToken value, int depth)
        {
            if (value == null || value.Type == JTokenType.Null)
            {
                if (property.propertyType == SerializedPropertyType.ObjectReference)
                {
                    property.objectReferenceValue = null;
                    return null;
                }
                if (property.propertyType == SerializedPropertyType.String)
                {
                    property.stringValue = string.Empty;
                    return null;
                }
            }
            if (property.isArray && property.propertyType != SerializedPropertyType.String)
            {
                JArray array = value as JArray;
                if (array == null)
                {
                    return "Property '" + property.propertyPath + "' expects an array";
                }
                property.arraySize = array.Count;
                for (int i = 0; i < array.Count; i++)
                {
                    SerializedProperty element = property.GetArrayElementAtIndex(i);
                    if (element.propertyType == SerializedPropertyType.Generic && !element.isArray)
                    {
                        JObject elementObject = array[i] as JObject;
                        if (elementObject == null)
                        {
                            return "Array element " + i + " of '" + property.propertyPath + "' expects an object";
                        }
                        foreach (JProperty child in elementObject.Properties())
                        {
                            SerializedProperty childProp = FindChildProperty(element, child.Name);
                            if (childProp == null)
                            {
                                return "Field not found in array element: " + child.Name;
                            }
                            string childError = SetSerializedProperty(childProp, child.Value, depth + 1);
                            if (childError != null)
                            {
                                return childError;
                            }
                        }
                    }
                    else
                    {
                        string elementError = SetSerializedProperty(element, array[i], depth + 1);
                        if (elementError != null)
                        {
                            return elementError;
                        }
                    }
                }
                return null;
            }
            try
            {
                switch (property.propertyType)
                {
                    case SerializedPropertyType.Integer:
                    case SerializedPropertyType.LayerMask:
                    case SerializedPropertyType.ArraySize:
                        property.intValue = value.Value<int>();
                        return null;
                    case SerializedPropertyType.Boolean:
                        property.boolValue = value.Type == JTokenType.Boolean ? value.Value<bool>() : bool.Parse(value.ToString());
                        return null;
                    case SerializedPropertyType.Float:
                        property.floatValue = value.Value<float>();
                        return null;
                    case SerializedPropertyType.String:
                        property.stringValue = value.Type == JTokenType.String ? value.Value<string>() : value.ToString();
                        return null;
                    case SerializedPropertyType.Enum:
                        if (value.Type == JTokenType.Integer)
                        {
                            property.enumValueIndex = value.Value<int>();
                            return null;
                        }
                        string enumText = value.Value<string>();
                        string[] names = property.enumNames;
                        for (int i = 0; names != null && i < names.Length; i++)
                        {
                            if (string.Equals(names[i], enumText, StringComparison.OrdinalIgnoreCase))
                            {
                                property.enumValueIndex = i;
                                return null;
                            }
                        }
                        return "Invalid enum value '" + enumText + "' for " + property.propertyPath + (names != null ? " (options: " + string.Join(", ", names) + ")" : string.Empty);
                    case SerializedPropertyType.Color:
                        Color color;
                        if (!ToolHelpers.TryColor(value, out color))
                        {
                            return "Invalid color value for " + property.propertyPath;
                        }
                        property.colorValue = color;
                        return null;
                    case SerializedPropertyType.Vector2:
                        {
                            float x, y;
                            if (TryNumbers(value, 2, out x, out y))
                            {
                                property.vector2Value = new Vector2(x, y);
                                return null;
                            }
                            return "Invalid Vector2 value for " + property.propertyPath;
                        }
                    case SerializedPropertyType.Vector3:
                        {
                            Vector3 v;
                            if (!ToolHelpers.TryVector3(value, out v))
                            {
                                return "Invalid Vector3 value for " + property.propertyPath;
                            }
                            property.vector3Value = v;
                            return null;
                        }
                    case SerializedPropertyType.Vector4:
                        {
                            float x, y, z, w;
                            if (TryNumbers4(value, out x, out y, out z, out w))
                            {
                                property.vector4Value = new Vector4(x, y, z, w);
                                return null;
                            }
                            return "Invalid Vector4 value for " + property.propertyPath;
                        }
                    case SerializedPropertyType.Quaternion:
                        {
                            float x, y, z, w;
                            if (TryNumbers4(value, out x, out y, out z, out w))
                            {
                                property.quaternionValue = new Quaternion(x, y, z, w);
                                return null;
                            }
                            return "Invalid Quaternion value for " + property.propertyPath;
                        }
                    case SerializedPropertyType.ObjectReference:
                        {
                            if (value.Type == JTokenType.Integer)
                            {
                                int id = value.Value<int>();
                                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(UnityEngine.Object));
                                for (int i = 0; i < all.Length; i++)
                                {
                                    if (all[i] != null && (McpCompat.GetObjectId(all[i]) == id || McpCompat.GetLegacyInstanceId(all[i]) == id))
                                    {
                                        property.objectReferenceValue = all[i];
                                        return null;
                                    }
                                }
                                return "Object not found for instance id " + id;
                            }
                            string assetPath = value.Value<string>();
                            UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                            if (asset == null)
                            {
                                return "Asset not found: " + assetPath;
                            }
                            property.objectReferenceValue = asset;
                            return null;
                        }
                    case SerializedPropertyType.Generic:
                        {
                            JObject obj = value as JObject;
                            if (obj == null)
                            {
                                return "Property '" + property.propertyPath + "' expects an object";
                            }
                            foreach (JProperty child in obj.Properties())
                            {
                                SerializedProperty childProp = FindChildProperty(property, child.Name);
                                if (childProp == null)
                                {
                                    return "Field not found: " + child.Name + " in " + property.propertyPath;
                                }
                                string childError = SetSerializedProperty(childProp, child.Value, depth + 1);
                                if (childError != null)
                                {
                                    return childError;
                                }
                            }
                            return null;
                        }
                    default:
                        return "Unsupported property type " + property.propertyType + " for " + property.propertyPath;
                }
            }
            catch (Exception ex)
            {
                return "Failed to set " + property.propertyPath + ": " + ex.Message;
            }
        }

        private static bool TryNumbers(JToken token, int count, out float a, out float b)
        {
            a = b = 0f;
            JArray array = token as JArray;
            if (array == null || array.Count < count)
            {
                return false;
            }
            a = array[0].Value<float>();
            b = array[1].Value<float>();
            return true;
        }

        private static bool TryNumbers4(JToken token, out float a, out float b, out float c, out float d)
        {
            a = b = c = d = 0f;
            JArray array = token as JArray;
            if (array == null || array.Count < 4)
            {
                return false;
            }
            a = array[0].Value<float>();
            b = array[1].Value<float>();
            c = array[2].Value<float>();
            d = array[3].Value<float>();
            return true;
        }

        private static string SetViaReflection(UnityEngine.Object target, string name, JToken value)
        {
            Type type = target.GetType();
            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
            MemberInfo member = type.GetField(name, flags);
            if (member == null)
            {
                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && property.CanWrite && property.GetIndexParameters().Length == 0)
                {
                    member = property;
                }
            }
            if (member == null)
            {
                return "Property not found: " + name;
            }
            Type memberType = member is FieldInfo ? ((FieldInfo)member).FieldType : ((PropertyInfo)member).PropertyType;
            object converted;
            string conversionError;
            if (memberType.IsEnum && value.Type == JTokenType.String)
            {
                try
                {
                    converted = Enum.Parse(memberType, value.Value<string>(), true);
                    conversionError = null;
                }
                catch (Exception ex)
                {
                    return "Invalid enum value for " + name + ": " + ex.Message;
                }
            }
            else if (!GameObjectTools.TryConvertToken(value, memberType, out converted, out conversionError))
            {
                return conversionError;
            }
            try
            {
                if (member is FieldInfo)
                {
                    ((FieldInfo)member).SetValue(target, converted);
                }
                else
                {
                    ((PropertyInfo)member).SetValue(target, converted, null);
                }
            }
            catch (Exception ex)
            {
                return "Failed to set " + name + ": " + ex.Message;
            }
            return null;
        }
    }
}
