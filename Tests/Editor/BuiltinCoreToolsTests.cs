using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UnityMcp.Editor.Tests
{
    public class BuiltinCoreToolsTests
    {
        private static readonly string[] SceneNames =
        {
            "McpTestCube", "McpTestParent", "McpTestChild", "McpPrefabInst", "McpObjectIdProbe"
        };

        [SetUp]
        public void SetUp()
        {
            TestHost.DestroySceneObjects(SceneNames);
            TestHost.ResetTempFolders();
            McpConsoleBuffer.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.DestroySceneObjects(SceneNames);
            TestHost.ResetTempFolders();
            McpConsoleBuffer.Clear();
        }

        [Test]
        public void EditorTools_ReportStateVersionSelectionAndCompilation()
        {
            JObject state = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_state" });
            Assert.IsTrue(TestHost.IsOk(state), state.ToString());
            Assert.IsFalse(TestHost.Data(state).Value<bool>("isPlaying"));

            JObject version = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_version" });
            Assert.IsTrue(TestHost.IsOk(version), version.ToString());
            StringAssert.Contains(Application.unityVersion, TestHost.Data(version).ToString());

            JObject playMode = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_play_mode" });
            Assert.IsTrue(TestHost.IsOk(playMode), playMode.ToString());

            JObject tagsLayers = TestHost.Invoke("manage_editor", new JObject { ["action"] = "list_tags_layers" });
            Assert.IsTrue(TestHost.IsOk(tagsLayers), tagsLayers.ToString());
            Assert.IsTrue(((JArray)TestHost.Data(tagsLayers)["tags"]).Any(t => t.Value<string>() == "Untagged"));
            Assert.IsTrue(((JArray)TestHost.Data(tagsLayers)["layers"]).Count > 0);

            JObject selection = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_selection" });
            Assert.IsTrue(TestHost.IsOk(selection), selection.ToString());

            JObject report = TestHost.Invoke("manage_editor", new JObject { ["action"] = "get_compilation_report" });
            Assert.IsTrue(TestHost.IsOk(report), report.ToString());

            JObject unknown = TestHost.Invoke("manage_editor", new JObject { ["action"] = "does_not_exist" });
            Assert.IsFalse(TestHost.IsOk(unknown));
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void GameObjectTools_CreateInspectTransformComponentsFindAndDelete()
        {
            JObject create = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestCube",
                ["primitive"] = "cube",
                ["position"] = new JArray(1, 2, 3),
                ["tag"] = "Player",
                ["layer"] = 9
            });
            Assert.IsTrue(TestHost.IsOk(create), create.ToString());
            JObject created = TestHost.Data(create);
            Assert.AreEqual("McpTestCube", created.Value<string>("name"));
            Assert.AreEqual("Player", created.Value<string>("tag"));
            Assert.AreEqual(9, created.Value<int>("layer"));
            Assert.AreEqual(1f, created["transform"]["position"][0].Value<float>(), 0.001f);
            Assert.AreEqual(2f, created["transform"]["position"][1].Value<float>(), 0.001f);
            Assert.AreEqual(3f, created["transform"]["position"][2].Value<float>(), 0.001f);
            string[] componentTypes = ((JArray)created["components"]).Select(c => c.Value<string>("type")).ToArray();
            CollectionAssert.Contains(componentTypes, "MeshFilter");
            CollectionAssert.Contains(componentTypes, "BoxCollider");
            CollectionAssert.Contains(componentTypes, "MeshRenderer");
            CollectionAssert.Contains(componentTypes, "Transform");

            JObject get = TestHost.Invoke("manage_gameobject", new JObject { ["action"] = "get", ["target"] = "McpTestCube" });
            Assert.IsTrue(TestHost.IsOk(get), get.ToString());
            Assert.AreEqual("McpTestCube", TestHost.Data(get).Value<string>("name"));
            Assert.IsTrue(TestHost.Data(get).Value<bool>("activeSelf"));

            JObject transform = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "set_transform",
                ["target"] = "McpTestCube",
                ["position"] = new JArray(4, 5, 6),
                ["localScale"] = new JArray(2, 2, 2)
            });
            Assert.IsTrue(TestHost.IsOk(transform), transform.ToString());
            Assert.AreEqual(4f, TestHost.Data(transform)["transform"]["position"][0].Value<float>(), 0.001f);
            Assert.AreEqual(2f, TestHost.Data(transform)["transform"]["localScale"][1].Value<float>(), 0.001f);

            JObject setActive = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "set_active",
                ["target"] = "McpTestCube",
                ["active"] = false
            });
            Assert.IsTrue(TestHost.IsOk(setActive), setActive.ToString());
            Assert.IsFalse(TestHost.Data(setActive).Value<bool>("activeSelf"));
            TestHost.Invoke("manage_gameobject", new JObject { ["action"] = "set_active", ["target"] = "McpTestCube", ["active"] = true });

            JObject addComponent = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "add_component",
                ["target"] = "McpTestCube",
                ["component"] = "Rigidbody"
            });
            Assert.IsTrue(TestHost.IsOk(addComponent), addComponent.ToString());

            JObject setProperty = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "set_component_property",
                ["target"] = "McpTestCube",
                ["component"] = "Rigidbody",
                ["property"] = "useGravity",
                ["value"] = false
            });
            Assert.IsTrue(TestHost.IsOk(setProperty), setProperty.ToString());

            JObject getComponent = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "get_component",
                ["target"] = "McpTestCube",
                ["component"] = "Rigidbody"
            });
            Assert.IsTrue(TestHost.IsOk(getComponent), getComponent.ToString());

            JObject getComponents = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "get_components",
                ["target"] = "McpTestCube"
            });
            Assert.IsTrue(TestHost.IsOk(getComponents), getComponents.ToString());
            Assert.IsTrue(((JArray)TestHost.Data(getComponents)["components"]).Count >= 5);

            JObject removeTransform = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "remove_component",
                ["target"] = "McpTestCube",
                ["component"] = "Transform"
            });
            Assert.IsFalse(TestHost.IsOk(removeTransform));
            Assert.AreEqual("invalid_operation", TestHost.Code(removeTransform));

            JObject removeComponent = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "remove_component",
                ["target"] = "McpTestCube",
                ["component"] = "Rigidbody"
            });
            Assert.IsTrue(TestHost.IsOk(removeComponent), removeComponent.ToString());

            JObject parent = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestParent"
            });
            Assert.IsTrue(TestHost.IsOk(parent), parent.ToString());
            JObject child = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestChild",
                ["parent"] = "McpTestParent"
            });
            Assert.IsTrue(TestHost.IsOk(child), child.ToString());
            Assert.AreEqual("McpTestParent/McpTestChild", TestHost.Data(child).Value<string>("path"));

            JObject find = TestHost.Invoke("find_gameobjects", new JObject
            {
                ["name"] = "McpTestCube",
                ["search_method"] = "by_name"
            });
            Assert.IsTrue(TestHost.IsOk(find), find.ToString());
            StringAssert.Contains("McpTestCube", TestHost.Data(find).ToString());

            JObject invalidPrimitive = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestCube",
                ["primitive"] = "dodecahedron"
            });
            Assert.IsFalse(TestHost.IsOk(invalidPrimitive));
            Assert.AreEqual("invalid_params", TestHost.Code(invalidPrimitive));

            JObject invalidTag = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestCube",
                ["tag"] = "NoSuchTagMcp"
            });
            Assert.IsFalse(TestHost.IsOk(invalidTag));
            Assert.AreEqual("invalid_params", TestHost.Code(invalidTag));

            JObject invalidSearch = TestHost.Invoke("find_gameobjects", new JObject
            {
                ["name"] = "x",
                ["search_method"] = "by_magic"
            });
            Assert.IsFalse(TestHost.IsOk(invalidSearch));
            Assert.AreEqual("invalid_params", TestHost.Code(invalidSearch));

            JObject missingComponent = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "get_component",
                ["target"] = "McpTestCube"
            });
            Assert.IsFalse(TestHost.IsOk(missingComponent));
            Assert.AreEqual("invalid_params", TestHost.Code(missingComponent));

            JObject delete = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "delete",
                ["target"] = "McpTestCube"
            });
            Assert.IsTrue(TestHost.IsOk(delete), delete.ToString());
            JObject getAfterDelete = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "get",
                ["target"] = "McpTestCube"
            });
            Assert.IsFalse(TestHost.IsOk(getAfterDelete));
            Assert.AreEqual("not_found", TestHost.Code(getAfterDelete));
        }

        [Test]
        public void PrefabTools_CreateInspectInstantiateUnpackAndDelete()
        {
            JObject createGo = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpTestCube",
                ["primitive"] = "cube"
            });
            Assert.IsTrue(TestHost.IsOk(createGo), createGo.ToString());

            string prefabPath = TestHost.TempFolder + "/McpCube.prefab";
            JObject create = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "create",
                ["target"] = "McpTestCube",
                ["path"] = prefabPath
            });
            Assert.IsTrue(TestHost.IsOk(create), create.ToString());
            JObject createData = TestHost.Data(create);
            Assert.AreEqual(prefabPath, createData.Value<string>("path"));
            Assert.AreEqual(32, createData.Value<string>("guid").Length);
            Assert.IsTrue(File.Exists(TestHost.FullPath(prefabPath)));

            JObject duplicate = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "create",
                ["target"] = "McpTestCube",
                ["path"] = prefabPath
            });
            Assert.IsFalse(TestHost.IsOk(duplicate));
            Assert.AreEqual("already_exists", TestHost.Code(duplicate));

            JObject invalidPath = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "create",
                ["target"] = "McpTestCube",
                ["path"] = TestHost.TempFolder + "/not-a-prefab.txt"
            });
            Assert.IsFalse(TestHost.IsOk(invalidPath));
            Assert.AreEqual("invalid_path", TestHost.Code(invalidPath));

            JObject info = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "get_info",
                ["path"] = prefabPath
            });
            Assert.IsTrue(TestHost.IsOk(info), info.ToString());
            Assert.IsNotNull(TestHost.Data(info)["gameObject"]);
            Assert.AreEqual(prefabPath, TestHost.Data(info).Value<string>("prefabAssetPath"));

            JObject instantiate = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "instantiate",
                ["prefab"] = prefabPath,
                ["name"] = "McpPrefabInst",
                ["position"] = new JArray(0, 1, 0),
                ["unpack"] = false
            });
            Assert.IsTrue(TestHost.IsOk(instantiate), instantiate.ToString());
            JObject instData = TestHost.Data(instantiate);
            Assert.AreEqual("McpPrefabInst", instData["gameObject"].Value<string>("name"));
            Assert.AreEqual(prefabPath, instData.Value<string>("prefabAssetPath"));
            Assert.IsFalse(instData.Value<bool>("unpacked"));

            JObject unpack = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "unpack",
                ["target"] = "McpPrefabInst"
            });
            Assert.IsTrue(TestHost.IsOk(unpack), unpack.ToString());

            JObject missing = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "instantiate",
                ["prefab"] = TestHost.TempFolder + "/Missing.prefab"
            });
            Assert.IsFalse(TestHost.IsOk(missing));
            Assert.AreEqual("not_found", TestHost.Code(missing));

            JObject delete = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "delete",
                ["path"] = prefabPath
            });
            Assert.IsTrue(TestHost.IsOk(delete), delete.ToString());
            Assert.IsFalse(File.Exists(TestHost.FullPath(prefabPath)));

            JObject deleteAgain = TestHost.Invoke("manage_prefab", new JObject
            {
                ["action"] = "delete",
                ["path"] = prefabPath
            });
            Assert.IsFalse(TestHost.IsOk(deleteAgain));
            Assert.AreEqual("not_found", TestHost.Code(deleteAgain));
        }

        [Test]
        public void AssetTools_ManageFoldersTextFindMoveCopyDelete()
        {
            string folder = TestHost.TempFolder + "/FoldA";
            JObject createFolder = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "create_folder",
                ["folder"] = folder
            });
            Assert.IsTrue(TestHost.IsOk(createFolder), createFolder.ToString());
            Assert.IsTrue(TestHost.Data(createFolder).Value<bool>("created"));

            JObject createFolderAgain = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "create_folder",
                ["folder"] = folder
            });
            Assert.IsTrue(TestHost.IsOk(createFolderAgain), createFolderAgain.ToString());
            Assert.IsFalse(TestHost.Data(createFolderAgain).Value<bool>("created"));

            string notePath = folder + "/note.txt";
            JObject write = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "write_text",
                ["path"] = notePath,
                ["content"] = "line one\nline two"
            });
            Assert.IsTrue(TestHost.IsOk(write), write.ToString());
            JObject writeData = TestHost.Data(write);
            Assert.AreEqual(notePath, writeData.Value<string>("path"));
            Assert.IsTrue(writeData.Value<bool>("created"));
            Assert.AreEqual(2, writeData.Value<int>("lineCount"));
            Assert.Greater(writeData.Value<int>("bytes"), 0);
            Assert.AreEqual(64, writeData.Value<string>("sha256").Length);

            JObject overwrite = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "write_text",
                ["path"] = notePath,
                ["content"] = "updated content"
            });
            Assert.IsTrue(TestHost.IsOk(overwrite), overwrite.ToString());
            Assert.IsFalse(TestHost.Data(overwrite).Value<bool>("created"));

            JObject read = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "read_text",
                ["path"] = notePath
            });
            Assert.IsTrue(TestHost.IsOk(read), read.ToString());
            Assert.AreEqual("updated content", TestHost.Data(read).Value<string>("content"));
            Assert.AreEqual(1, TestHost.Data(read).Value<int>("lineCount"));

            JObject getInfo = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "get_info",
                ["path"] = notePath
            });
            Assert.IsTrue(TestHost.IsOk(getInfo), getInfo.ToString());
            Assert.AreEqual(notePath, TestHost.Data(getInfo).Value<string>("path"));

            JObject find = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "find",
                ["query"] = "note",
                ["folder"] = TestHost.TempFolder
            });
            Assert.IsTrue(TestHost.IsOk(find), find.ToString());
            StringAssert.Contains("note.txt", TestHost.Data(find).ToString());

            string copyPath = folder + "/note_copy.txt";
            JObject copy = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "copy",
                ["source"] = notePath,
                ["destination"] = copyPath
            });
            Assert.IsTrue(TestHost.IsOk(copy), copy.ToString());
            Assert.IsTrue(File.Exists(TestHost.FullPath(copyPath)));

            string movedPath = folder + "/note_moved.txt";
            JObject move = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "move",
                ["source"] = copyPath,
                ["destination"] = movedPath
            });
            Assert.IsTrue(TestHost.IsOk(move), move.ToString());
            Assert.IsTrue(File.Exists(TestHost.FullPath(movedPath)));
            Assert.IsFalse(File.Exists(TestHost.FullPath(copyPath)));

            JObject delete = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "delete",
                ["path"] = movedPath
            });
            Assert.IsTrue(TestHost.IsOk(delete), delete.ToString());
            Assert.IsFalse(File.Exists(TestHost.FullPath(movedPath)));

            JObject deleteMissing = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "delete",
                ["path"] = movedPath
            });
            Assert.IsFalse(TestHost.IsOk(deleteMissing));
            Assert.AreEqual("not_found", TestHost.Code(deleteMissing));

            JObject refresh = TestHost.Invoke("manage_asset", new JObject { ["action"] = "refresh" });
            Assert.IsTrue(TestHost.IsOk(refresh), refresh.ToString());

            JObject missingContent = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "write_text",
                ["path"] = notePath
            });
            Assert.IsFalse(TestHost.IsOk(missingContent));
            Assert.AreEqual("invalid_params", TestHost.Code(missingContent));

            JObject escape = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "write_text",
                ["path"] = "Assets/../escape.txt",
                ["content"] = "x"
            });
            Assert.IsFalse(TestHost.IsOk(escape));
            Assert.AreEqual("invalid_path", TestHost.Code(escape));

            JObject readMissing = TestHost.Invoke("manage_asset", new JObject
            {
                ["action"] = "read_text",
                ["path"] = folder + "/missing.txt"
            });
            Assert.IsFalse(TestHost.IsOk(readMissing));
            Assert.AreEqual("not_found", TestHost.Code(readMissing));
        }

        [Test]
        public void ConsoleTools_ReadAndClearFilteredEntries()
        {
            McpConsoleBuffer.Clear();
            JObject clear = TestHost.Invoke("read_console", new JObject { ["action"] = "clear" });
            Assert.IsTrue(TestHost.IsOk(clear), clear.ToString());
            Assert.IsTrue(TestHost.Data(clear).Value<bool>("cleared"));

            Debug.Log("mcp-console-unique-alpha");
            Debug.LogWarning("mcp-console-unique-warn");
            LogAssert.Expect(LogType.Error, "mcp-console-unique-error");
            Debug.LogError("mcp-console-unique-error");

            JObject get = TestHost.Invoke("read_console", new JObject
            {
                ["action"] = "get",
                ["count"] = 200,
                ["includeStackTrace"] = true
            });
            Assert.IsTrue(TestHost.IsOk(get), get.ToString());
            JArray entries = (JArray)TestHost.Data(get)["entries"];
            Assert.IsNotNull(entries);
            Assert.IsTrue(entries.Any(e => e.Value<string>("message") == "mcp-console-unique-alpha" && e.Value<string>("type") == "Log"));
            Assert.IsTrue(entries.Any(e => e.Value<string>("message") == "mcp-console-unique-warn" && e.Value<string>("type") == "Warning"));
            JObject errorEntry = entries.FirstOrDefault(e => e.Value<string>("message") == "mcp-console-unique-error") as JObject;
            Assert.IsNotNull(errorEntry);
            Assert.AreEqual("Error", errorEntry.Value<string>("type"));
            Assert.IsFalse(string.IsNullOrEmpty(errorEntry.Value<string>("stackTrace")));

            JObject filtered = TestHost.Invoke("read_console", new JObject
            {
                ["action"] = "get",
                ["count"] = 100,
                ["filter"] = "unique-alpha",
                ["includeStackTrace"] = false
            });
            Assert.IsTrue(TestHost.IsOk(filtered), filtered.ToString());
            JArray filteredEntries = (JArray)TestHost.Data(filtered)["entries"];
            Assert.AreEqual(1, filteredEntries.Count);
            StringAssert.Contains("unique-alpha", filteredEntries[0].Value<string>("message"));

            JObject typed = TestHost.Invoke("read_console", new JObject
            {
                ["action"] = "get",
                ["count"] = 100,
                ["types"] = new JArray("Warning", "Error")
            });
            Assert.IsTrue(TestHost.IsOk(typed), typed.ToString());
            JArray typedEntries = (JArray)TestHost.Data(typed)["entries"];
            Assert.IsTrue(typedEntries.Any(e => e.Value<string>("message") == "mcp-console-unique-warn"));
            Assert.IsTrue(typedEntries.Any(e => e.Value<string>("message") == "mcp-console-unique-error"));
            Assert.IsFalse(typedEntries.Any(e => e.Value<string>("message") == "mcp-console-unique-alpha"));

            JObject clearAgain = TestHost.Invoke("read_console", new JObject { ["action"] = "clear" });
            Assert.IsTrue(TestHost.IsOk(clearAgain), clearAgain.ToString());
            Assert.AreEqual(0, McpConsoleBuffer.Query(0, null, false).Count);
        }

        [Test]
        public void ShaderMaterialTexture_CreateInspectModifyAndList()
        {
            string shaderPath = TestHost.TempFolder + "/McpUnlit.shader";
            JObject shaderCreate = TestHost.Invoke("manage_shader", new JObject
            {
                ["action"] = "create",
                ["path"] = shaderPath,
                ["shaderName"] = "McpTest/Unlit"
            });
            Assert.IsTrue(TestHost.IsOk(shaderCreate), shaderCreate.ToString());
            Assert.AreEqual(shaderPath, TestHost.Data(shaderCreate).Value<string>("path"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(shaderPath)));
            StringAssert.Contains("McpTest/Unlit", File.ReadAllText(TestHost.FullPath(shaderPath)));

            JObject shaderDup = TestHost.Invoke("manage_shader", new JObject
            {
                ["action"] = "create",
                ["path"] = shaderPath
            });
            Assert.IsFalse(TestHost.IsOk(shaderDup));
            Assert.AreEqual("already_exists", TestHost.Code(shaderDup));

            JObject shaderInvalid = TestHost.Invoke("manage_shader", new JObject
            {
                ["action"] = "create",
                ["path"] = TestHost.TempFolder + "/bad.txt"
            });
            Assert.IsFalse(TestHost.IsOk(shaderInvalid));
            Assert.AreEqual("invalid_path", TestHost.Code(shaderInvalid));

            JObject shaderInfo = TestHost.Invoke("manage_shader", new JObject
            {
                ["action"] = "get_info",
                ["path"] = shaderPath
            });
            Assert.IsTrue(TestHost.IsOk(shaderInfo), shaderInfo.ToString());
            Assert.AreEqual(shaderPath, TestHost.Data(shaderInfo).Value<string>("path"));

            JObject shaderList = TestHost.Invoke("manage_shader", new JObject
            {
                ["action"] = "list",
                ["folder"] = TestHost.TempFolder
            });
            Assert.IsTrue(TestHost.IsOk(shaderList), shaderList.ToString());
            StringAssert.Contains(shaderPath, TestHost.Data(shaderList).ToString());

            string materialPath = TestHost.TempFolder + "/McpMat.mat";
            JObject materialCreate = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "create",
                ["path"] = materialPath,
                ["shader"] = shaderPath,
                ["properties"] = new JObject { ["_Color"] = new JArray(1, 0, 0, 1) }
            });
            Assert.IsTrue(TestHost.IsOk(materialCreate), materialCreate.ToString());
            JObject materialData = TestHost.Data(materialCreate);
            Assert.AreEqual(materialPath, materialData.Value<string>("path"));
            Assert.AreEqual("McpTest/Unlit", materialData.Value<string>("shader"));
            Assert.AreEqual(1f, materialData["properties"]["_Color"]["value"].Value<float>("r"), 0.001f);
            Assert.IsTrue(File.Exists(TestHost.FullPath(materialPath)));

            JObject materialDup = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "create",
                ["path"] = materialPath,
                ["shader"] = shaderPath
            });
            Assert.IsFalse(TestHost.IsOk(materialDup));
            Assert.AreEqual("already_exists", TestHost.Code(materialDup));

            JObject missingShader = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "create",
                ["path"] = TestHost.TempFolder + "/Broken.mat",
                ["shader"] = "McpTest/NoSuchShader"
            });
            Assert.IsFalse(TestHost.IsOk(missingShader));
            Assert.AreEqual("shader_not_found", TestHost.Code(missingShader));

            JObject materialInfo = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "get_info",
                ["path"] = materialPath
            });
            Assert.IsTrue(TestHost.IsOk(materialInfo), materialInfo.ToString());
            Assert.AreEqual(materialPath, TestHost.Data(materialInfo).Value<string>("path"));

            JObject setProperty = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "set_property",
                ["path"] = materialPath,
                ["property"] = "_Color",
                ["value"] = new JArray(0, 1, 0, 1)
            });
            Assert.IsTrue(TestHost.IsOk(setProperty), setProperty.ToString());
            Assert.AreEqual(1f, TestHost.Data(setProperty)["properties"]["_Color"]["value"].Value<float>("g"), 0.001f);

            JObject setMissing = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "set_property",
                ["path"] = materialPath,
                ["value"] = 1
            });
            Assert.IsFalse(TestHost.IsOk(setMissing));
            Assert.AreEqual("invalid_params", TestHost.Code(setMissing));

            JObject materialList = TestHost.Invoke("manage_material", new JObject
            {
                ["action"] = "list",
                ["folder"] = TestHost.TempFolder
            });
            Assert.IsTrue(TestHost.IsOk(materialList), materialList.ToString());
            StringAssert.Contains(materialPath, TestHost.Data(materialList).ToString());

            string texturePath = TestHost.TempFolder + "/McpTex.png";
            JObject textureCreate = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = texturePath,
                ["width"] = 4,
                ["height"] = 4,
                ["color"] = "#ff0000"
            });
            Assert.IsTrue(TestHost.IsOk(textureCreate), textureCreate.ToString());
            Assert.AreEqual(4, TestHost.Data(textureCreate).Value<int>("width"));
            Assert.AreEqual(4, TestHost.Data(textureCreate).Value<int>("height"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(texturePath)));

            JObject textureDup = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = texturePath
            });
            Assert.IsFalse(TestHost.IsOk(textureDup));
            Assert.AreEqual("already_exists", TestHost.Code(textureDup));

            JObject badDims = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = TestHost.TempFolder + "/BadDims.png",
                ["width"] = 0,
                ["height"] = 4
            });
            Assert.IsFalse(TestHost.IsOk(badDims));
            Assert.AreEqual("invalid_params", TestHost.Code(badDims));

            JObject badTexturePath = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = TestHost.TempFolder + "/Bad.jpg"
            });
            Assert.IsFalse(TestHost.IsOk(badTexturePath));
            Assert.AreEqual("invalid_path", TestHost.Code(badTexturePath));

            JObject textureInfo = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "get_info",
                ["path"] = texturePath
            });
            Assert.IsTrue(TestHost.IsOk(textureInfo), textureInfo.ToString());
            Assert.AreEqual(4, TestHost.Data(textureInfo).Value<int>("width"));

            JObject importSettings = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "set_import_settings",
                ["path"] = texturePath,
                ["settings"] = new JObject
                {
                    ["isReadable"] = true,
                    ["mipmapEnabled"] = false
                }
            });
            Assert.IsTrue(TestHost.IsOk(importSettings), importSettings.ToString());

            JObject textureList = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "list",
                ["folder"] = TestHost.TempFolder
            });
            Assert.IsTrue(TestHost.IsOk(textureList), textureList.ToString());
            StringAssert.Contains(texturePath, TestHost.Data(textureList).ToString());
        }
    }
}
