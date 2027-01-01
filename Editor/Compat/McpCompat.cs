using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    /// <summary>Central place for all version-specific and runtime-specific API differences.</summary>
    public static class McpCompat
    {
        public static string UnityVersion
        {
            get { return Application.unityVersion; }
        }

        public static string RuntimeDescription
        {
            get
            {
                try
                {
                    return RuntimeInformation.FrameworkDescription;
                }
                catch
                {
                    return "Unknown";
                }
            }
        }

        public static bool IsCoreClr
        {
            get
            {
                string desc = RuntimeDescription;
                return desc.IndexOf("CoreCLR", StringComparison.OrdinalIgnoreCase) >= 0
                    || desc.IndexOf(".NET", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        public static string RuntimeKind
        {
            get { return IsCoreClr ? "CoreCLR" : "Mono"; }
        }

        public static bool IsBatchMode
        {
            get
            {
                try
                {
                    return Application.isBatchMode;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static int GetObjectId(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return 0;
            }
#if UNITY_6000_7_OR_NEWER || UNITY_7000_0_OR_NEWER
            try
            {
                ulong raw = EntityId.ToULong(obj.GetEntityId());
                return unchecked((int)(raw ^ (raw >> 32)));
            }
            catch
            {
                return 0;
            }
#else
            return obj.GetInstanceID();
#endif
        }

        public static int GetLegacyInstanceId(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return 0;
            }
            try
            {
                MethodInfo method = typeof(UnityEngine.Object).GetMethod("GetInstanceID", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method != null)
                {
                    object value = method.Invoke(obj, null);
                    if (value is int)
                    {
                        return (int)value;
                    }
                }
            }
            catch
            {
            }
            return GetObjectId(obj);
        }

        public static int GetMasterTextureLimit()
        {
            try
            {
                PropertyInfo prop = typeof(QualitySettings).GetProperty("globalTextureMipmapLimit", BindingFlags.Public | BindingFlags.Static)
                    ?? typeof(QualitySettings).GetProperty("masterTextureLimit", BindingFlags.Public | BindingFlags.Static);
                if (prop != null && prop.CanRead)
                {
                    return Convert.ToInt32(prop.GetValue(null, null));
                }
            }
            catch
            {
            }
            return 0;
        }

        public static bool SetMasterTextureLimit(int value)
        {
            try
            {
                PropertyInfo prop = typeof(QualitySettings).GetProperty("globalTextureMipmapLimit", BindingFlags.Public | BindingFlags.Static)
                    ?? typeof(QualitySettings).GetProperty("masterTextureLimit", BindingFlags.Public | BindingFlags.Static);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(null, value, null);
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        public static Assembly[] GetLoadedAssemblies()
        {
#if UNITY_6000_7_OR_NEWER || UNITY_7000_0_OR_NEWER
            try
            {
                var loaded = UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
                if (loaded != null)
                {
                    var result = new List<Assembly>();
                    foreach (Assembly assembly in loaded)
                    {
                        if (assembly != null)
                        {
                            result.Add(assembly);
                        }
                    }
                    return result.ToArray();
                }
            }
            catch
            {
            }
            return new Assembly[0];
#else
            try
            {
                return AppDomain.CurrentDomain.GetAssemblies();
            }
            catch
            {
                return new Assembly[0];
            }
#endif
        }

        public static string GetAssemblyLocation(Assembly assembly)
        {
            if (assembly == null)
            {
                return string.Empty;
            }
#if UNITY_6000_7_OR_NEWER || UNITY_7000_0_OR_NEWER
            try
            {
                return UnityEngine.AssemblyExtension.GetLoadedAssemblyPath(assembly) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
#else
            try
            {
                return assembly.Location ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
#endif
        }

        public static Assembly LoadAssemblyFromBytes(byte[] bytes)
        {
            if (bytes == null)
            {
                return null;
            }
#if UNITY_6000_7_OR_NEWER || UNITY_7000_0_OR_NEWER
            try
            {
                return UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(bytes);
            }
            catch
            {
                return null;
            }
#else
            return Assembly.Load(bytes);
#endif
        }

        public static string PackageVersion
        {
            get { return "0.2.0"; }
        }

        public static void MarkSceneDirty()
        {
            try
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (scene.IsValid())
                {
                    UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
                }
            }
            catch
            {
            }
        }

        /// <summary>Checks whether a package is present using PackageInfo first, then project folders.</summary>
        public static bool IsPackageInstalled(string packageName)
        {
            if (string.IsNullOrEmpty(packageName))
            {
                return true;
            }
            try
            {
                Type packageInfoType = Type.GetType("UnityEditor.PackageManager.PackageInfo, UnityEditor")
                    ?? Type.GetType("UnityEditor.PackageManager.PackageInfo, UnityEditor.CoreModule");
                if (packageInfoType != null)
                {
                    MethodInfo method = packageInfoType.GetMethod("GetAllRegisteredPackages", BindingFlags.Static | BindingFlags.Public);
                    if (method != null)
                    {
                        object result = method.Invoke(null, null);
                        System.Collections.IEnumerable enumerable = result as System.Collections.IEnumerable;
                        if (enumerable != null)
                        {
                            foreach (object item in enumerable)
                            {
                                PropertyInfo nameProperty = item.GetType().GetProperty("name");
                                if (nameProperty != null && string.Equals(nameProperty.GetValue(item, null) as string, packageName, StringComparison.Ordinal))
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            try
            {
                string projectRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, ".."));
                string embedded = System.IO.Path.Combine(projectRoot, "Packages", packageName);
                if (System.IO.Directory.Exists(embedded))
                {
                    return true;
                }
                string cacheDir = System.IO.Path.Combine(projectRoot, "Library", "PackageCache");
                if (System.IO.Directory.Exists(cacheDir))
                {
                    string[] dirs = System.IO.Directory.GetDirectories(cacheDir);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string dirName = System.IO.Path.GetFileName(dirs[i]);
                        if (dirName.StartsWith(packageName + "@", StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
                string builtIn = System.IO.Path.Combine(EditorApplication.applicationContentsPath, "Resources", "PackageManager", "BuiltInPackages", packageName);
                if (System.IO.Directory.Exists(builtIn))
                {
                    return true;
                }
                if (packageName == "com.unity.probuilder")
                {
                    return Type.GetType("UnityEngine.ProBuilder.ProBuilderMesh, Unity.ProBuilder") != null
                        || Type.GetType("UnityEngine.ProBuilder.ProBuilderMesh, Unity.ProBuilder.Core") != null;
                }
            }
            catch
            {
            }
            return false;
        }
    }
}
