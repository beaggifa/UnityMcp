using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Editor.Tests
{
    public class VisionToolsTests
    {
        [SetUp]
        public void SetUp()
        {
            TestHost.ResetTempFolders();
            TestHost.DestroySceneObjects("McpVisionCam", "McpVisionTarget");
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.DestroySceneObjects("McpVisionCam", "McpVisionTarget");
        }

        private static Camera CreateCamera()
        {
            var go = new GameObject("McpVisionCam");
            go.transform.position = new Vector3(0f, 0f, -5f);
            Camera camera = go.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(1f, 0f, 0f, 1f);
            camera.fieldOfView = 60f;
            return camera;
        }

        private static GameObject CreateCube()
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "McpVisionTarget";
            cube.transform.position = Vector3.zero;
            cube.transform.localScale = Vector3.one;
            return cube;
        }

        [Test]
        public void Vision_ScreenshotCameraSavesPngAndReturnsImageContent()
        {
            CreateCamera();
            string assetPath = TestHost.TempFolder + "/cam.png";
            JObject result = TestHost.Invoke("screenshot_camera", new JObject
            {
                ["camera"] = "McpVisionCam",
                ["width"] = 64,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "cam.png",
                ["include_image"] = true,
                ["max_resolution"] = 32
            });
            Assert.IsTrue(TestHost.IsOk(result), result.ToString());
            JObject data = TestHost.Data(result);
            Assert.AreEqual(assetPath, data.Value<string>("path"));
            Assert.AreEqual(64, data.Value<int>("width"));
            Assert.AreEqual(32, data.Value<int>("height"));
            Assert.AreEqual("camera", data.Value<string>("captureMode"));
            Assert.AreEqual("McpVisionCam", data.Value<string>("camera"));
            JArray images = data["images"] as JArray;
            Assert.IsNotNull(images);
            Assert.AreEqual(1, images.Count);
            Assert.AreEqual("image/png", images[0].Value<string>("mimeType"));
            Assert.IsFalse(string.IsNullOrEmpty(images[0].Value<string>("data")));
            Assert.AreEqual(32, images[0].Value<int>("width"));
            Assert.AreEqual(16, images[0].Value<int>("height"));
            Assert.AreEqual(32, data.Value<int>("imageWidth"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(assetPath)));
            byte[] bytes = File.ReadAllBytes(TestHost.FullPath(assetPath));
            Assert.Greater(bytes.Length, 8);
            Assert.AreEqual(137, bytes[0]);
            Assert.AreEqual(80, bytes[1]);
            Assert.AreEqual(78, bytes[2]);
            Assert.AreEqual(71, bytes[3]);
            Texture2D imported = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            Assert.IsNotNull(imported);
            Assert.AreEqual(64, imported.width);
            Assert.AreEqual(32, imported.height);
        }

        [Test]
        public void Vision_GameViewEmptyActionDefaultsToCapture()
        {
            CreateCamera();
            JObject result = TestHost.Invoke("manage_screenshot", new JObject
            {
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "default.png"
            });
            Assert.IsTrue(TestHost.IsOk(result), result.ToString());
            Assert.AreEqual("game_view", TestHost.Data(result).Value<string>("captureSource"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/default.png")));

            JObject unknown = TestHost.Invoke("manage_screenshot", new JObject { ["action"] = "nope" });
            Assert.IsFalse(TestHost.IsOk(unknown));
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void Vision_SavePathNeverOverwritesAndRejectsUnsafePaths()
        {
            CreateCamera();
            string explicitPath = TestHost.TempFolder + "/Once.png";
            JObject first = TestHost.Invoke("screenshot_camera", new JObject
            {
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["save_path"] = explicitPath,
                ["include_image"] = false
            });
            Assert.IsTrue(TestHost.IsOk(first), first.ToString());
            Assert.AreEqual(explicitPath, TestHost.Data(first).Value<string>("path"));
            Assert.IsNull(TestHost.Data(first)["images"]);

            JObject second = TestHost.Invoke("screenshot_camera", new JObject
            {
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["save_path"] = explicitPath
            });
            Assert.IsFalse(TestHost.IsOk(second));
            Assert.AreEqual("already_exists", TestHost.Code(second));

            string[] invalidPaths = { "../escape.png", "Library/escape.png", "Assets/not-a-png.jpg", TestHost.TempFolder + "/" };
            for (int i = 0; i < invalidPaths.Length; i++)
            {
                JObject bad = TestHost.Invoke("screenshot_camera", new JObject
                {
                    ["camera"] = "McpVisionCam",
                    ["width"] = 32,
                    ["height"] = 32,
                    ["save_path"] = invalidPaths[i]
                });
                Assert.IsFalse(TestHost.IsOk(bad), "save_path=" + invalidPaths[i]);
                Assert.AreEqual("invalid_path", TestHost.Code(bad), "save_path=" + invalidPaths[i]);
            }

            JObject badFolder = TestHost.Invoke("screenshot_camera", new JObject
            {
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = ".."
            });
            Assert.IsFalse(TestHost.IsOk(badFolder));
            Assert.AreEqual("invalid_path", TestHost.Code(badFolder));
        }

        [Test]
        public void Vision_IsolatedSurroundAndOrbitProduceContactSheets()
        {
            CreateCube();
            JObject composite = TestHost.Invoke("manage_screenshot", new JObject
            {
                ["action"] = "isolated",
                ["target"] = "McpVisionTarget",
                ["width"] = 32,
                ["height"] = 32,
                ["composite"] = true,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "iso.png",
                ["include_image"] = true,
                ["max_resolution"] = 128
            });
            Assert.IsTrue(TestHost.IsOk(composite), composite.ToString());
            JObject compositeData = TestHost.Data(composite);
            Assert.AreEqual("isolated", compositeData.Value<string>("captureMode"));
            Assert.AreEqual(32, compositeData.Value<int>("width"));
            Assert.AreEqual(32, compositeData.Value<int>("height"));
            Assert.AreEqual("McpVisionTarget", compositeData.Value<string>("target"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/iso.png")));
            Assert.IsNotNull(compositeData["images"]);

            JObject orbit = TestHost.Invoke("manage_screenshot", new JObject
            {
                ["action"] = "orbit",
                ["target"] = "McpVisionTarget",
                ["width"] = 32,
                ["height"] = 32,
                ["orbit_angles"] = 2,
                ["orbit_elevations"] = new JArray(0),
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "orbit.png",
                ["include_image"] = false
            });
            Assert.IsTrue(TestHost.IsOk(orbit), orbit.ToString());
            JObject orbitData = TestHost.Data(orbit);
            Assert.AreEqual(64, orbitData.Value<int>("width"));
            Assert.AreEqual(32, orbitData.Value<int>("height"));
            Assert.AreEqual(2, ((JArray)orbitData["shots"]).Count);
            Assert.AreEqual(2, orbitData["grid"].Value<int>("columns"));
            Assert.AreEqual(1, orbitData["grid"].Value<int>("rows"));

            JObject surround = TestHost.Invoke("manage_screenshot", new JObject
            {
                ["action"] = "surround",
                ["target"] = "McpVisionTarget",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "surround.png"
            });
            Assert.IsTrue(TestHost.IsOk(surround), surround.ToString());
            JObject surroundData = TestHost.Data(surround);
            Assert.AreEqual(6, ((JArray)surroundData["shots"]).Count);
            Assert.AreEqual(128, surroundData.Value<int>("width"));
            Assert.AreEqual(64, surroundData.Value<int>("height"));
            Assert.AreEqual(4, surroundData["grid"].Value<int>("columns"));
            Assert.AreEqual(2, surroundData["grid"].Value<int>("rows"));

            JObject missingTarget = TestHost.Invoke("manage_screenshot", new JObject
            {
                ["action"] = "isolated",
                ["target"] = "McpVisionMissingTarget"
            });
            Assert.IsFalse(TestHost.IsOk(missingTarget));
            Assert.AreEqual("not_found", TestHost.Code(missingTarget));
        }

        [Test]
        public void Vision_CameraAndSceneCompatActionsDelegateToCapture()
        {
            CreateCamera();
            CreateCube();
            JObject cameraShot = TestHost.Invoke("manage_camera", new JObject
            {
                ["action"] = "screenshot",
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "compat_cam.png"
            });
            Assert.IsTrue(TestHost.IsOk(cameraShot), cameraShot.ToString());
            Assert.IsNotNull(TestHost.Data(cameraShot)["images"]);
            Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/compat_cam.png")));

            JObject cameraMulti = TestHost.Invoke("manage_camera", new JObject
            {
                ["action"] = "screenshot_multiview",
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "compat_multi.png",
                ["include_image"] = false
            });
            Assert.IsTrue(TestHost.IsOk(cameraMulti), cameraMulti.ToString());
            Assert.AreEqual(6, ((JArray)TestHost.Data(cameraMulti)["shots"]).Count);

            JObject sceneShot = TestHost.Invoke("manage_scene", new JObject
            {
                ["action"] = "screenshot",
                ["camera"] = "McpVisionCam",
                ["width"] = 32,
                ["height"] = 32,
                ["output_folder"] = TestHost.TempFolder,
                ["screenshot_file_name"] = "compat_scene.png"
            });
            Assert.IsTrue(TestHost.IsOk(sceneShot), sceneShot.ToString());
            Assert.IsNull(TestHost.Data(sceneShot)["images"]);
            Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/compat_scene.png")));

            if (Application.isBatchMode)
            {
                JObject sceneView = TestHost.Invoke("manage_screenshot", new JObject { ["action"] = "scene_view" });
                Assert.IsFalse(TestHost.IsOk(sceneView));
                Assert.AreEqual("not_supported", TestHost.Code(sceneView));

                JObject sceneViewTool = TestHost.Invoke("screenshot_scene_view", new JObject());
                Assert.IsFalse(TestHost.IsOk(sceneViewTool));
                Assert.AreEqual("not_supported", TestHost.Code(sceneViewTool));

                JObject frame = TestHost.Invoke("manage_scene", new JObject { ["action"] = "scene_view_frame" });
                Assert.IsFalse(TestHost.IsOk(frame));
                Assert.AreEqual("not_supported", TestHost.Code(frame));
            }
        }

        [Test]
        public void Vision_SceneCompatibilityActionsInspectAndSwitchScenes()
        {
            Scene original = SceneManager.GetActiveScene();
            string baseSceneAsset = TestHost.TempFolder + "/McpBaseScene.unity";
            bool savedBase = false;
            if (string.IsNullOrEmpty(original.path))
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(original, baseSceneAsset), "Failed to save base scene");
                savedBase = true;
                original = SceneManager.GetActiveScene();
            }
            GameObject go = new GameObject("McpSceneMoveProbe");
            string sceneAsset = TestHost.TempFolder + "/McpActiveScene.unity";
            Scene extra = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(EditorSceneManager.SaveScene(extra, sceneAsset));
            try
            {
                JObject loaded = TestHost.Invoke("manage_scene", new JObject { ["action"] = "get_loaded_scenes" });
                Assert.IsTrue(TestHost.IsOk(loaded), loaded.ToString());
                StringAssert.Contains("McpActiveScene", TestHost.Data(loaded).ToString());

                JObject setActive = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "set_active_scene",
                    ["scene"] = "McpActiveScene"
                });
                Assert.IsTrue(TestHost.IsOk(setActive), setActive.ToString());
                Assert.AreEqual("McpActiveScene", TestHost.Data(setActive).Value<string>("activeScene"));

                JObject setByPath = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "set_active_scene",
                    ["scene"] = sceneAsset
                });
                Assert.IsTrue(TestHost.IsOk(setByPath), setByPath.ToString());

                JObject missing = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "set_active_scene",
                    ["scene"] = "McpMissingScene"
                });
                Assert.IsFalse(TestHost.IsOk(missing));
                Assert.AreEqual("not_found", TestHost.Code(missing));

                JObject move = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "move_to_scene",
                    ["scene"] = sceneAsset,
                    ["target"] = "McpSceneMoveProbe"
                });
                Assert.IsTrue(TestHost.IsOk(move), move.ToString());
                Assert.AreEqual("McpActiveScene", TestHost.Data(move).Value<string>("scene"));
                Assert.AreEqual(extra, go.scene);

                JObject moveSame = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "move_to_scene",
                    ["scene"] = "McpActiveScene",
                    ["target"] = "McpSceneMoveProbe"
                });
                Assert.IsTrue(TestHost.IsOk(moveSame), moveSame.ToString());
                Assert.IsNull(TestHost.Data(moveSame)["moved"]);

                JObject moveMissing = TestHost.Invoke("manage_scene", new JObject
                {
                    ["action"] = "move_to_scene",
                    ["scene"] = "McpMissingScene",
                    ["target"] = "McpSceneMoveProbe"
                });
                Assert.IsFalse(TestHost.IsOk(moveMissing));
                Assert.AreEqual("not_found", TestHost.Code(moveMissing));
            }
            finally
            {
                if (original.IsValid())
                {
                    EditorSceneManager.SetActiveScene(original);
                }
                if (extra.IsValid() && extra.isLoaded)
                {
                    EditorSceneManager.CloseScene(extra, true);
                }
                if (go != null)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
                AssetDatabase.DeleteAsset(sceneAsset);
                if (savedBase)
                {
                    AssetDatabase.DeleteAsset(baseSceneAsset);
                }
            }
        }
    }

    public class CompatToolsTests
    {
        private const string SketchfabSecret = "sketchfab-secret-token-value-123";

        [SetUp]
        public void SetUp()
        {
            TestHost.ResetTempFolders();
            TestHost.DestroySceneObjects("McpCompTarget", "McpPrefabSource", "McpSpriteHero", "McpPrefabInst2");
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.DestroySceneObjects("McpCompTarget", "McpPrefabSource", "McpSpriteHero", "McpPrefabInst2");
        }

        [Test]
        public void Protocol_ToolsCallExtractsImageBlocksFromEnvelope()
        {
            McpServerHost host = TestHost.Host;
            host.Sessions.RequireApproval = false;
            host.Sessions.Clear();
            var dispatcher = new JsonRpcDispatcher(host);
            const string toolName = "test_image_payload_tool";
            host.Registry.UnregisterCustom(toolName);
            host.Registry.RegisterCustom(toolName, "image payload test", null, null, delegate(JObject args, McpToolContext ctx)
            {
                return ToolResult.Success("with image", new JObject
                {
                    ["note"] = "kept",
                    ["images"] = new JArray
                    {
                        new JObject
                        {
                            ["mimeType"] = "image/png",
                            ["data"] = "QUJD",
                            ["width"] = 4,
                            ["height"] = 2,
                            ["label"] = "tiny"
                        }
                    }
                });
            });
            try
            {
                McpSession modern = host.Sessions.Create(McpProtocol.LatestVersion, "unit-test", "UnitTestClient", "1.0", false);
                JObject response = dispatcher.ProcessMessage(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "img-1",
                    ["method"] = "tools/call",
                    ["params"] = new JObject
                    {
                        ["name"] = toolName,
                        ["arguments"] = new JObject()
                    }
                }, modern, null);
                Assert.IsNull(response["error"], response.ToString());
                JObject result = (JObject)response["result"];
                Assert.IsFalse(result.Value<bool>("isError"));
                JArray content = (JArray)result["content"];
                Assert.AreEqual(2, content.Count);
                Assert.AreEqual("text", content[0].Value<string>("type"));
                Assert.AreEqual("image", content[1].Value<string>("type"));
                Assert.AreEqual("image/png", content[1].Value<string>("mimeType"));
                Assert.AreEqual("QUJD", content[1].Value<string>("data"));
                Assert.IsTrue(content[1]["annotations"] == null || content[1]["annotations"].Type == JTokenType.Object);
                JObject textEnvelope = JObject.Parse(content[0].Value<string>("text"));
                Assert.AreEqual("kept", textEnvelope["data"].Value<string>("note"));
                Assert.IsNull(textEnvelope["data"]["images"][0]["data"]);
                Assert.AreEqual(4, textEnvelope["data"]["images"][0].Value<int>("width"));
                Assert.IsNotNull(result["structuredContent"]);
                Assert.IsNull(result["structuredContent"]["data"]["images"][0]["data"]);

                McpSession legacyProtocol = host.Sessions.Create("2025-03-26", "unit-test", "UnitTestClient", "1.0", false);
                JObject oldResponse = dispatcher.ProcessMessage(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "img-2",
                    ["method"] = "tools/call",
                    ["params"] = new JObject
                    {
                        ["name"] = toolName,
                        ["arguments"] = new JObject()
                    }
                }, legacyProtocol, null);
                JArray oldContent = oldResponse["result"]["content"] as JArray;
                Assert.AreEqual(2, oldContent.Count);
                Assert.AreEqual("image", oldContent[1].Value<string>("type"));
                Assert.IsNull(oldResponse["result"]["structuredContent"]);
            }
            finally
            {
                host.Registry.UnregisterCustom(toolName);
                host.Sessions.Clear();
            }
        }

        [Test]
        public void Components_AddSetPropertyRemoveAndErrors()
        {
            var go = new GameObject("McpCompTarget");
            try
            {
                JObject add = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "add",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "BoxCollider"
                });
                Assert.IsTrue(TestHost.IsOk(add), add.ToString());
                Assert.AreEqual("UnityEngine.BoxCollider", TestHost.Data(add).Value<string>("componentType"));

                JObject addSecond = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "add",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "BoxCollider",
                    ["properties"] = "{\"isTrigger\":true}"
                });
                Assert.IsTrue(TestHost.IsOk(addSecond), addSecond.ToString());
                BoxCollider[] colliders = go.GetComponents<BoxCollider>();
                Assert.AreEqual(2, colliders.Length);
                Assert.IsTrue(colliders[1].isTrigger);

                JObject setProp = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "set_property",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "BoxCollider",
                    ["component_index"] = 0,
                    ["properties"] = new JObject
                    {
                        ["size"] = new JArray(2, 3, 4),
                        ["enabled"] = false
                    }
                });
                Assert.IsTrue(TestHost.IsOk(setProp), setProp.ToString());
                Assert.AreEqual(new Vector3(2, 3, 4), colliders[0].size);
                Assert.IsFalse(colliders[0].enabled);

                JObject badProp = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "set_property",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "BoxCollider",
                    ["property"] = "noSuchProperty",
                    ["value"] = 1
                });
                Assert.IsFalse(TestHost.IsOk(badProp));
                Assert.AreEqual("property_failed", TestHost.Code(badProp));
                Assert.IsNotNull(TestHost.Data(badProp)["errors"]);

                JObject remove = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "remove",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "BoxCollider",
                    ["component_index"] = 1
                });
                Assert.IsTrue(TestHost.IsOk(remove), remove.ToString());
                Assert.AreEqual(1, go.GetComponents<BoxCollider>().Length);

                JObject removeTransform = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "remove",
                    ["target"] = "McpCompTarget",
                    ["component_type"] = "Transform"
                });
                Assert.IsFalse(TestHost.IsOk(removeTransform));
                Assert.AreEqual("invalid_params", TestHost.Code(removeTransform));

                JObject missingTarget = TestHost.Invoke("manage_components", new JObject
                {
                    ["action"] = "add",
                    ["target"] = "McpCompMissingObject",
                    ["component_type"] = "BoxCollider"
                });
                Assert.IsFalse(TestHost.IsOk(missingTarget));
                Assert.AreEqual("not_found", TestHost.Code(missingTarget));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void Prefabs_CompatAliasesCreateInspectAndRejectUnknown()
        {
            var go = new GameObject("McpPrefabSource");
            go.AddComponent<BoxCollider>();
            try
            {
                string prefabPath = TestHost.TempFolder + "/CompatPrefab.prefab";
                JObject create = TestHost.Invoke("manage_prefabs", new JObject
                {
                    ["action"] = "create_from_gameobject",
                    ["game_object_path"] = "McpPrefabSource",
                    ["prefab_path"] = prefabPath
                });
                Assert.IsTrue(TestHost.IsOk(create), create.ToString());
                Assert.IsTrue(File.Exists(TestHost.FullPath(prefabPath)));

                JObject info = TestHost.Invoke("manage_prefabs", new JObject
                {
                    ["action"] = "get_info",
                    ["prefab_path"] = prefabPath
                });
                Assert.IsTrue(TestHost.IsOk(info), info.ToString());
                Assert.IsNotNull(TestHost.Data(info)["gameObject"]);

                JObject hierarchy = TestHost.Invoke("manage_prefabs", new JObject
                {
                    ["action"] = "get_hierarchy",
                    ["prefab_path"] = prefabPath,
                    ["includeComponents"] = true
                });
                Assert.IsTrue(TestHost.IsOk(hierarchy), hierarchy.ToString());
                JObject root = TestHost.Data(hierarchy)["root"] as JObject;
                Assert.IsNotNull(root);
                Assert.AreEqual("CompatPrefab", root.Value<string>("name"));
                Assert.AreEqual(0, root.Value<int>("childCount"));
                Assert.IsNotNull(root["components"]);

                JObject unknown = TestHost.Invoke("manage_prefabs", new JObject { ["action"] = "bogus" });
                Assert.IsFalse(TestHost.IsOk(unknown));
                Assert.AreEqual("invalid_action", TestHost.Code(unknown));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void Sprites_GetInfoSliceClipsControllerAndFullSetup()
        {
            string sheetPath = TestHost.TempFolder + "/McpSheet.png";
            JObject create = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = sheetPath,
                ["width"] = 64,
                ["height"] = 64,
                ["color"] = "#ff8800"
            });
            Assert.IsTrue(TestHost.IsOk(create), create.ToString());

            JObject info = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "get_info",
                ["path"] = sheetPath
            });
            Assert.IsTrue(TestHost.IsOk(info), info.ToString());
            JObject infoData = TestHost.Data(info);
            Assert.AreEqual(64, infoData.Value<int>("width"));
            Assert.AreEqual(64, infoData.Value<int>("height"));
            Assert.AreEqual(0, infoData.Value<int>("slice_count"));
            Assert.IsNotNull(infoData["images"]);
            Assert.AreEqual("image/png", infoData["images"][0].Value<string>("mimeType"));

            JObject outOfBounds = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "slice_sheet",
                ["path"] = sheetPath,
                ["cols"] = 3,
                ["rows"] = 3,
                ["frame_width"] = 32,
                ["frame_height"] = 32
            });
            Assert.IsFalse(TestHost.IsOk(outOfBounds));
            Assert.AreEqual("slice_out_of_bounds", TestHost.Code(outOfBounds));
            Assert.AreEqual(0, AssetDatabase.LoadAllAssetsAtPath(sheetPath).OfType<Sprite>().Count());

            JObject slice = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "slice_sheet",
                ["path"] = sheetPath,
                ["cols"] = 2,
                ["rows"] = 2,
                ["filter_mode"] = "point"
            });
            Assert.IsTrue(TestHost.IsOk(slice), slice.ToString());
            Assert.AreEqual(4, TestHost.Data(slice).Value<int>("total_frames"));
            Sprite[] sprites = AssetDatabase.LoadAllAssetsAtPath(sheetPath).OfType<Sprite>().ToArray();
            Assert.AreEqual(4, sprites.Length);
            TextureImporter importer = AssetImporter.GetAtPath(sheetPath) as TextureImporter;
            Assert.IsNotNull(importer);
            Assert.AreEqual(SpriteImportMode.Multiple, importer.spriteImportMode);
            Assert.AreEqual(FilterMode.Point, importer.filterMode);
#pragma warning disable CS0618
            Assert.AreEqual(4, importer.spritesheet.Length);
            var rects = new HashSet<string>();
            for (int i = 0; i < importer.spritesheet.Length; i++)
            {
                SpriteMetaData meta = importer.spritesheet[i];
                Assert.AreEqual(32f, meta.rect.width);
                Assert.AreEqual(32f, meta.rect.height);
                Assert.GreaterOrEqual(meta.rect.x, 0f);
                Assert.GreaterOrEqual(meta.rect.y, 0f);
                Assert.LessOrEqual(meta.rect.xMax, 64f);
                Assert.LessOrEqual(meta.rect.yMax, 64f);
                rects.Add(meta.rect.x + ":" + meta.rect.y);
            }
#pragma warning restore CS0618
            Assert.AreEqual(4, rects.Count);

            string clipsDir = TestHost.TempFolder + "/SpritesClips";
            JObject clipsResult = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "setup_clips",
                ["path"] = sheetPath,
                ["output_dir"] = clipsDir,
                ["clips"] = new JArray
                {
                    new JObject { ["name"] = "idle", ["start_frame"] = 0, ["end_frame"] = 1, ["fps"] = 8, ["loop"] = true },
                    new JObject { ["name"] = "walk", ["start_frame"] = 2, ["end_frame"] = 3, ["fps"] = 10, ["loop"] = false }
                }
            });
            Assert.IsTrue(TestHost.IsOk(clipsResult), clipsResult.ToString());
            string idlePath = clipsDir + "/idle.anim";
            string walkPath = clipsDir + "/walk.anim";
            Assert.IsTrue(File.Exists(TestHost.FullPath(idlePath)));
            Assert.IsTrue(File.Exists(TestHost.FullPath(walkPath)));
            AnimationClip idleClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(idlePath);
            AnimationClip walkClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(walkPath);
            Assert.IsNotNull(idleClip);
            Assert.IsNotNull(walkClip);
            Assert.IsTrue(AnimationUtility.GetAnimationClipSettings(idleClip).loopTime);
            Assert.IsFalse(AnimationUtility.GetAnimationClipSettings(walkClip).loopTime);
            EditorCurveBinding[] clipBindings = AnimationUtility.GetObjectReferenceCurveBindings(idleClip);
            Assert.GreaterOrEqual(clipBindings.Length, 1);
            Assert.AreEqual("m_Sprite", clipBindings[0].propertyName);
            Assert.AreEqual(2, AnimationUtility.GetObjectReferenceCurve(idleClip, clipBindings[0]).Length);

            JObject clipsAgain = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "setup_clips",
                ["path"] = sheetPath,
                ["output_dir"] = clipsDir,
                ["clips"] = new JArray
                {
                    new JObject { ["name"] = "idle", ["start_frame"] = 0, ["end_frame"] = 1 }
                }
            });
            Assert.IsTrue(TestHost.IsOk(clipsAgain), clipsAgain.ToString());
            StringAssert.Contains("CLIP_EXISTS", clipsAgain.ToString());

            string controllerPath = TestHost.TempFolder + "/McpHero";
            JObject controllerResult = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "setup_controller",
                ["path"] = sheetPath,
                ["controller_path"] = controllerPath,
                ["clips"] = new JArray
                {
                    new JObject { ["name"] = "idle", ["path"] = idlePath },
                    new JObject { ["name"] = "walk", ["path"] = walkPath },
                    new JObject { ["name"] = "jump", ["path"] = walkPath }
                }
            });
            Assert.IsTrue(TestHost.IsOk(controllerResult), controllerResult.ToString());
            string finalControllerPath = controllerPath + ".controller";
            Assert.IsTrue(File.Exists(TestHost.FullPath(finalControllerPath)));
            UnityEditor.Animations.AnimatorController controller = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(finalControllerPath);
            Assert.IsNotNull(controller);
            Assert.IsTrue(controller.parameters.Any(p => p.name == "Speed"));
            Assert.AreEqual(1, controller.layers[0].stateMachine.anyStateTransitions.Length);

            JObject controllerAgain = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "setup_controller",
                ["path"] = sheetPath,
                ["controller_path"] = controllerPath,
                ["clips"] = new JArray
                {
                    new JObject { ["name"] = "idle", ["path"] = idlePath }
                }
            });
            Assert.IsFalse(TestHost.IsOk(controllerAgain));
            Assert.AreEqual("controller_exists", TestHost.Code(controllerAgain));

            string fullPath = TestHost.TempFolder + "/McpFullSprite.png";
            JObject createFull = TestHost.Invoke("manage_texture", new JObject
            {
                ["action"] = "create",
                ["path"] = fullPath,
                ["width"] = 32,
                ["height"] = 32,
                ["color"] = "#00ff00"
            });
            Assert.IsTrue(TestHost.IsOk(createFull), createFull.ToString());

            JObject noTarget = TestHost.Invoke("manage_sprite", new JObject
            {
                ["action"] = "full_setup",
                ["path"] = fullPath,
                ["cols"] = 2,
                ["rows"] = 2,
                ["animation_name"] = "hero",
                ["output_dir"] = TestHost.TempFolder + "/FullOut",
                ["add_to_scene"] = true
            });
            Assert.IsFalse(TestHost.IsOk(noTarget));
            Assert.AreEqual("scene_target_required", TestHost.Code(noTarget));

            var hero = new GameObject("McpSpriteHero");
            try
            {
                JObject full = TestHost.Invoke("manage_sprite", new JObject
                {
                    ["action"] = "full_setup",
                    ["path"] = fullPath,
                    ["cols"] = 2,
                    ["rows"] = 2,
                    ["animation_name"] = "hero",
                    ["output_dir"] = TestHost.TempFolder + "/FullOut",
                    ["controller_path"] = TestHost.TempFolder + "/FullOut/Hero.controller",
                    ["add_to_scene"] = true,
                    ["scene_target"] = "McpSpriteHero"
                });
                Assert.IsTrue(TestHost.IsOk(full), full.ToString());
                JObject fullData = TestHost.Data(full);
                Assert.AreEqual("McpSpriteHero", fullData.Value<string>("scene_target"));
                Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/FullOut/Hero.controller")));
                Assert.IsTrue(File.Exists(TestHost.FullPath(TestHost.TempFolder + "/FullOut/hero.anim")));
                StringAssert.Contains("SCENE_SPRITE_RENDERER_ADDED", full.ToString());
                Assert.IsNotNull(hero.GetComponent<SpriteRenderer>());
                Assert.IsNotNull(hero.GetComponent<Animator>());
                Assert.IsNotNull(hero.GetComponent<Animator>().runtimeAnimatorController);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(hero);
            }
        }

        [Test]
        public void Resources_ListAndReadToolsReturnData()
        {
            JObject list = TestHost.Invoke("unity_list_resources", new JObject { ["includeTemplates"] = true });
            Assert.IsTrue(TestHost.IsOk(list), list.ToString());
            JArray resources = TestHost.Data(list)["resources"] as JArray;
            Assert.IsNotNull(resources);
            Assert.Greater(resources.Count, 0);
            string uri = null;
            foreach (JToken resource in resources)
            {
                uri = resource.Value<string>("uri");
                if (!string.IsNullOrEmpty(uri))
                {
                    break;
                }
            }
            Assert.IsFalse(string.IsNullOrEmpty(uri));
            Assert.IsNotNull(TestHost.Data(list)["resourceTemplates"]);

            JObject read = TestHost.Invoke("unity_read_resource", new JObject { ["uri"] = uri });
            Assert.IsTrue(TestHost.IsOk(read), read.ToString());
            Assert.AreEqual(uri, TestHost.Data(read).Value<string>("uri"));
            Assert.IsNotNull(TestHost.Data(read)["text"]);

            JObject missingUri = TestHost.Invoke("unity_read_resource", new JObject());
            Assert.IsFalse(TestHost.IsOk(missingUri));
            Assert.AreEqual("invalid_params", TestHost.Code(missingUri));

            JObject notFound = TestHost.Invoke("unity_read_resource", new JObject { ["uri"] = "unity://does/not/exist" });
            Assert.IsFalse(TestHost.IsOk(notFound));
            Assert.AreEqual("not_found", TestHost.Code(notFound));
        }

        [Test]
        public void AssetGenCompat_ProvidersJobsAndConfigDoNotLeakSecrets()
        {
            try
            {
                JObject clear = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["clearSketchfabToken"] = true
                });
                Assert.IsTrue(TestHost.IsOk(clear), clear.ToString());

                JObject providers = TestHost.Invoke("generate_image", new JObject { ["action"] = "list_providers" });
                Assert.IsTrue(TestHost.IsOk(providers), providers.ToString());
                Assert.AreEqual("custom", TestHost.Data(providers).Value<string>("provider"));
                Assert.IsFalse(TestHost.Data(providers).ToString().Contains("apiKey"));

                JObject models = TestHost.Invoke("generate_audio", new JObject { ["action"] = "list_models", ["limit"] = 1, ["offset"] = 0 });
                Assert.IsTrue(TestHost.IsOk(models), models.ToString());
                Assert.AreEqual(1, TestHost.Data(models).Value<int>("limit"));

                JObject unsupported = TestHost.Invoke("generate_model", new JObject
                {
                    ["action"] = "generate",
                    ["provider"] = "fal",
                    ["prompt"] = "a chair"
                });
                Assert.IsFalse(TestHost.IsOk(unsupported));
                Assert.AreEqual("unsupported_provider", TestHost.Code(unsupported));

                JObject noPrompt = TestHost.Invoke("generate_image", new JObject
                {
                    ["action"] = "generate",
                    ["provider"] = "custom"
                });
                Assert.IsFalse(TestHost.IsOk(noPrompt));
                Assert.AreEqual("invalid_params", TestHost.Code(noPrompt));

                JObject removeBg = TestHost.Invoke("generate_image", new JObject { ["action"] = "remove_background" });
                Assert.IsFalse(TestHost.IsOk(removeBg));
                Assert.AreEqual("not_supported", TestHost.Code(removeBg));

                JObject unconfigured = TestHost.Invoke("generate_image", new JObject
                {
                    ["action"] = "generate",
                    ["provider"] = "custom",
                    ["prompt"] = "a red cube"
                });
                Assert.IsFalse(TestHost.IsOk(unconfigured));
                Assert.AreEqual("asset_gen_not_configured", TestHost.Code(unconfigured));

                JObject badFormat = TestHost.Invoke("generate_model", new JObject
                {
                    ["action"] = "generate",
                    ["provider"] = "custom",
                    ["prompt"] = "a chair",
                    ["format"] = "step"
                });
                Assert.IsFalse(TestHost.IsOk(badFormat));
                Assert.AreEqual("invalid_params", TestHost.Code(badFormat));

                JObject missingJob = TestHost.Invoke("generate_image", new JObject
                {
                    ["action"] = "status",
                    ["job_id"] = "does-not-exist"
                });
                Assert.IsFalse(TestHost.IsOk(missingJob));
                Assert.AreEqual("job_not_found", TestHost.Code(missingJob));

                JObject badFolder = TestHost.Invoke("generate_audio", new JObject
                {
                    ["action"] = "generate",
                    ["provider"] = "custom",
                    ["prompt"] = "hello",
                    ["output_folder"] = "../escape"
                });
                Assert.IsFalse(TestHost.IsOk(badFolder));
                Assert.AreEqual("invalid_path", TestHost.Code(badFolder));

                JObject setSecret = TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["sketchfabToken"] = SketchfabSecret
                });
                Assert.IsTrue(TestHost.IsOk(setSecret), setSecret.ToString());
                Assert.IsFalse(setSecret.ToString().Contains(SketchfabSecret));
                Assert.IsTrue(TestHost.Data(setSecret).Value<bool>("hasSketchfabToken"));

                JObject getSecret = TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "get_config" });
                Assert.IsTrue(TestHost.IsOk(getSecret), getSecret.ToString());
                Assert.IsFalse(getSecret.ToString().Contains(SketchfabSecret));
                Assert.IsTrue(TestHost.Data(getSecret).Value<bool>("hasSketchfabToken"));

                JObject providersWithSecret = TestHost.Invoke("import_model", new JObject { ["action"] = "list_providers" });
                Assert.IsTrue(TestHost.IsOk(providersWithSecret), providersWithSecret.ToString());
                Assert.IsTrue(TestHost.Data(providersWithSecret).Value<bool>("configured"));
                Assert.IsFalse(providersWithSecret.ToString().Contains(SketchfabSecret));
            }
            finally
            {
                TestHost.Invoke("manage_asset_gen", new JObject
                {
                    ["action"] = "set_config",
                    ["clearSketchfabToken"] = true
                });
            }
            JObject cleared = TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "get_config" });
            Assert.IsFalse(TestHost.Data(cleared).Value<bool>("hasSketchfabToken"));
        }

        [Test]
        public void ImportModelFile_ImportsObjScalesAndValidates()
        {
            string tempObj = Path.Combine(Path.GetTempPath(), "UnityMcpQuad_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".obj");
            string tempZip = Path.Combine(Path.GetTempPath(), "UnityMcpModel_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
            string tempGlb = Path.Combine(Path.GetTempPath(), "UnityMcpModel_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".glb");
            File.WriteAllText(tempObj, "o Quad\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvn 0 0 1\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nf 1/1/1 2/2/1 3/3/1\nf 1/1/1 3/3/1 4/4/1\n");
            File.WriteAllBytes(tempZip, new byte[] { 80, 75, 5, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            File.WriteAllBytes(tempGlb, Encoding.ASCII.GetBytes("glTF"));
            try
            {
                string outputFolder = TestHost.TempFolder + "/Models";
                JObject import = TestHost.Invoke("import_model_file", new JObject
                {
                    ["source_path"] = tempObj,
                    ["name"] = "McpImportedQuad",
                    ["output_folder"] = outputFolder,
                    ["target_size"] = 2.0,
                    ["animation_type"] = "none"
                });
                Assert.IsTrue(TestHost.IsOk(import), import.ToString());
                JObject data = TestHost.Data(import);
                string assetPath = data.Value<string>("asset_path");
                Assert.AreEqual(outputFolder + "/McpImportedQuad.obj", assetPath);
                Assert.IsTrue(File.Exists(TestHost.FullPath(assetPath)));
                Assert.AreEqual(32, data.Value<string>("asset_guid").Length);
                Assert.AreEqual("obj", data.Value<string>("format"));
                Assert.AreEqual("None", data.Value<string>("animation_type"));
                Assert.IsTrue(data.Value<bool>("has_game_object"));
                Assert.AreEqual(2.0, data.Value<double>("target_size"), 0.001);
                Assert.Greater(data.Value<float>("bounds_max_dimension"), 1.0f);
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(assetPath));

                JObject duplicate = TestHost.Invoke("import_model_file", new JObject
                {
                    ["source_path"] = tempObj,
                    ["name"] = "McpImportedQuad",
                    ["output_folder"] = outputFolder
                });
                Assert.IsFalse(TestHost.IsOk(duplicate));
                Assert.AreEqual("already_exists", TestHost.Code(duplicate));

                JObject zip = TestHost.Invoke("import_model_file", new JObject { ["source_path"] = tempZip });
                Assert.IsFalse(TestHost.IsOk(zip));
                Assert.AreEqual("unsupported_format", TestHost.Code(zip));

                JObject badAnim = TestHost.Invoke("import_model_file", new JObject
                {
                    ["source_path"] = tempObj,
                    ["name"] = "McpBadAnim",
                    ["output_folder"] = outputFolder,
                    ["animation_type"] = "bogus"
                });
                Assert.IsFalse(TestHost.IsOk(badAnim));
                Assert.AreEqual("invalid_params", TestHost.Code(badAnim));
                Assert.IsFalse(File.Exists(TestHost.FullPath(outputFolder + "/McpBadAnim.obj")));

                JObject missing = TestHost.Invoke("import_model_file", new JObject { ["source_path"] = tempObj + ".missing" });
                Assert.IsFalse(TestHost.IsOk(missing));
                Assert.AreEqual("not_found", TestHost.Code(missing));

                JObject badFolder = TestHost.Invoke("import_model_file", new JObject
                {
                    ["source_path"] = tempObj,
                    ["output_folder"] = "../escape"
                });
                Assert.IsFalse(TestHost.IsOk(badFolder));
                Assert.AreEqual("invalid_path", TestHost.Code(badFolder));

                JObject glb = TestHost.Invoke("import_model_file", new JObject { ["source_path"] = tempGlb });
                Assert.IsFalse(TestHost.IsOk(glb));
                Assert.AreEqual("gltf_importer_missing", TestHost.Code(glb));
            }
            finally
            {
                try { if (File.Exists(tempObj)) File.Delete(tempObj); } catch { }
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (File.Exists(tempGlb)) File.Delete(tempGlb); } catch { }
            }
        }

        [Test]
        public void SketchfabImportWithoutTokenIsRejectedAndInvalidUidRejected()
        {
            try
            {
                TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "set_config", ["clearSketchfabToken"] = true });
                JObject noToken = TestHost.Invoke("import_model", new JObject
                {
                    ["action"] = "import",
                    ["uid"] = "abc123def"
                });
                Assert.IsFalse(TestHost.IsOk(noToken));
                Assert.AreEqual("asset_gen_not_configured", TestHost.Code(noToken));
                Assert.IsNotNull(TestHost.Data(noToken)["missing"]);

                JObject badUid = TestHost.Invoke("import_model", new JObject
                {
                    ["action"] = "preview",
                    ["uid"] = "../evil"
                });
                Assert.IsFalse(TestHost.IsOk(badUid));
                Assert.AreEqual("invalid_params", TestHost.Code(badUid));

                JObject missingUid = TestHost.Invoke("import_model", new JObject { ["action"] = "import" });
                Assert.IsFalse(TestHost.IsOk(missingUid));
                Assert.AreEqual("invalid_params", TestHost.Code(missingUid));
            }
            finally
            {
                TestHost.Invoke("manage_asset_gen", new JObject { ["action"] = "set_config", ["clearSketchfabToken"] = true });
            }
        }

        [Test]
        public void BlenderBridge_StatusAndNotSupportedActions()
        {
            int closedPort = GetClosedPort();
            JObject status = TestHost.Invoke("blender_bridge", new JObject
            {
                ["action"] = "status",
                ["port"] = closedPort,
                ["timeout_seconds"] = 5
            });
            Assert.IsTrue(TestHost.IsOk(status), status.ToString());
            Assert.IsFalse(TestHost.Data(status).Value<bool>("blender_reachable"));
            Assert.AreEqual("127.0.0.1:" + closedPort, TestHost.Data(status).Value<string>("endpoint"));
            Assert.IsNotNull(TestHost.Data(status)["error"]);

            JObject notSupported = TestHost.Invoke("blender_bridge", new JObject { ["action"] = "compare_screenshot" });
            Assert.IsFalse(TestHost.IsOk(notSupported));
            Assert.AreEqual("not_supported", TestHost.Code(notSupported));

            JObject missingCode = TestHost.Invoke("blender_bridge", new JObject { ["action"] = "run_python", ["port"] = closedPort });
            Assert.IsFalse(TestHost.IsOk(missingCode));
            Assert.AreEqual("invalid_params", TestHost.Code(missingCode));

            JObject unknown = TestHost.Invoke("blender_bridge", new JObject { ["action"] = "unknown" });
            Assert.IsFalse(TestHost.IsOk(unknown));
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void BlenderBridge_SceneInfoAndRunPythonUseSocketProtocol()
        {
            using (var server = new MiniBlenderServer())
            {
                JObject status = TestHost.Invoke("blender_bridge", new JObject
                {
                    ["action"] = "status",
                    ["port"] = server.Port,
                    ["timeout_seconds"] = 10
                });
                Assert.IsTrue(TestHost.IsOk(status), status.ToString());
                Assert.IsTrue(TestHost.Data(status).Value<bool>("blender_reachable"));
                Assert.AreEqual("MockScene", TestHost.Data(status).Value<string>("scene_name"));
                Assert.AreEqual(3, TestHost.Data(status).Value<int>("object_count"));

                JObject scene = TestHost.Invoke("blender_bridge", new JObject
                {
                    ["action"] = "scene_info",
                    ["port"] = server.Port,
                    ["timeout_seconds"] = 10
                });
                Assert.IsTrue(TestHost.IsOk(scene), scene.ToString());
                Assert.AreEqual("MockScene", TestHost.Data(scene).Value<string>("name"));
                Assert.AreEqual("get_scene_info", server.LastRequestType);

                JObject python = TestHost.Invoke("blender_bridge", new JObject
                {
                    ["action"] = "run_python",
                    ["port"] = server.Port,
                    ["code"] = "print('hi')",
                    ["timeout_seconds"] = 10
                });
                Assert.IsTrue(TestHost.IsOk(python), python.ToString());
                Assert.AreEqual("ran:print('hi')", TestHost.Data(python).Value<string>("stdout"));
                Assert.AreEqual("execute_code", server.LastRequestType);
            }
        }

        private static int GetClosedPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private sealed class MiniBlenderServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private volatile bool _stopped;
            public int Port;
            public volatile string LastRequestType;

            public MiniBlenderServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(Loop) { IsBackground = true };
                _thread.Start();
            }

            private void Loop()
            {
                while (!_stopped)
                {
                    TcpClient client;
                    try
                    {
                        client = _listener.AcceptTcpClient();
                    }
                    catch
                    {
                        break;
                    }
                    try
                    {
                        using (client)
                        using (NetworkStream stream = client.GetStream())
                        {
                            using (var buffer = new MemoryStream())
                            {
                                var chunk = new byte[4096];
                                JObject request = null;
                                while (request == null)
                                {
                                    int read = stream.Read(chunk, 0, chunk.Length);
                                    if (read <= 0)
                                    {
                                        break;
                                    }
                                    buffer.Write(chunk, 0, read);
                                    try
                                    {
                                        request = JObject.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
                                    }
                                    catch
                                    {
                                    }
                                }
                                if (request == null)
                                {
                                    continue;
                                }
                                string type = request.Value<string>("type");
                                LastRequestType = type;
                                JObject response;
                                if (type == "get_scene_info")
                                {
                                    response = new JObject
                                    {
                                        ["status"] = "success",
                                        ["result"] = new JObject
                                        {
                                            ["name"] = "MockScene",
                                            ["object_count"] = 3
                                        }
                                    };
                                }
                                else if (type == "execute_code")
                                {
                                    string code = request["params"] != null ? request["params"].Value<string>("code") : string.Empty;
                                    response = new JObject
                                    {
                                        ["status"] = "success",
                                        ["result"] = "ran:" + code
                                    };
                                }
                                else
                                {
                                    response = new JObject
                                    {
                                        ["status"] = "error",
                                        ["message"] = "Unknown command type: " + type
                                    };
                                }
                                byte[] bytes = Encoding.UTF8.GetBytes(response.ToString(Newtonsoft.Json.Formatting.None));
                                stream.Write(bytes, 0, bytes.Length);
                                stream.Flush();
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            public void Dispose()
            {
                _stopped = true;
                try { _listener.Stop(); } catch { }
                try { _thread.Join(1000); } catch { }
            }
        }
    }
}
