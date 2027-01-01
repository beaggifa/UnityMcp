using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace UnityMcp.Editor.Tests
{
    public class SceneContentToolsTests
    {
        private static readonly string[] SceneNames =
        {
            "McpAnimGO", "McpUiCanvas", "McpVfxGo", "McpCameraGo", "McpRayCube"
        };

        [SetUp]
        public void SetUp()
        {
            TestHost.DestroySceneObjects(SceneNames);
            TestHost.ResetTempFolders();
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.DestroySceneObjects(SceneNames);
            TestHost.ResetTempFolders();
        }

        [Test]
        public void AnimationTools_CreateClipControllerParametersStatesTransitions()
        {
            string clipPath = TestHost.TempFolder + "/McpClip.anim";
            JObject createClip = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "create_clip",
                ["path"] = clipPath,
                ["loop"] = true,
                ["frameRate"] = 30
            });
            Assert.IsTrue(TestHost.IsOk(createClip), createClip.ToString());
            Assert.AreEqual(clipPath, TestHost.Data(createClip).Value<string>("path"));
            Assert.IsTrue(TestHost.Data(createClip).Value<bool>("loop"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(clipPath)));

            JObject clipDup = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "create_clip",
                ["path"] = clipPath
            });
            Assert.IsFalse(TestHost.IsOk(clipDup));
            Assert.AreEqual("already_exists", TestHost.Code(clipDup));

            JObject addCurve = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_curve",
                ["path"] = clipPath,
                ["property"] = "localPosition.x",
                ["times"] = new JArray(0, 1),
                ["values"] = new JArray(0, 5)
            });
            Assert.IsTrue(TestHost.IsOk(addCurve), addCurve.ToString());
            Assert.AreEqual(2, TestHost.Data(addCurve).Value<int>("keyCount"));
            Assert.AreEqual("m_LocalPosition.x", TestHost.Data(addCurve).Value<string>("property"));

            JObject badProperty = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_curve",
                ["path"] = clipPath,
                ["property"] = "doesNotExist",
                ["times"] = new JArray(0),
                ["values"] = new JArray(1)
            });
            Assert.IsFalse(TestHost.IsOk(badProperty));
            Assert.AreEqual("invalid_params", TestHost.Code(badProperty));

            JObject clipInfo = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "get_clip_info",
                ["path"] = clipPath
            });
            Assert.IsTrue(TestHost.IsOk(clipInfo), clipInfo.ToString());
            Assert.AreEqual(clipPath, TestHost.Data(clipInfo).Value<string>("path"));

            JObject listClips = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "list_clips",
                ["folder"] = TestHost.TempFolder
            });
            Assert.IsTrue(TestHost.IsOk(listClips), listClips.ToString());
            StringAssert.Contains(clipPath, TestHost.Data(listClips).ToString());

            string controllerPath = TestHost.TempFolder + "/McpCtrl.controller";
            JObject createController = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "create_controller",
                ["path"] = controllerPath,
                ["parameters"] = new JArray(
                    new JObject { ["name"] = "Speed", ["type"] = "float" },
                    new JObject { ["name"] = "Jump", ["type"] = "trigger" })
            });
            Assert.IsTrue(TestHost.IsOk(createController), createController.ToString());
            Assert.AreEqual(2, TestHost.Data(createController).Value<int>("parameterCount"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(controllerPath)));

            JObject addParameter = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_parameter",
                ["controller"] = controllerPath,
                ["name"] = "IsRun",
                ["parameterType"] = "bool",
                ["defaultValue"] = true
            });
            Assert.IsTrue(TestHost.IsOk(addParameter), addParameter.ToString());
            Assert.AreEqual(3, TestHost.Data(addParameter).Value<int>("parameterCount"));

            JObject duplicateParameter = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_parameter",
                ["controller"] = controllerPath,
                ["name"] = "IsRun",
                ["parameterType"] = "bool"
            });
            Assert.IsFalse(TestHost.IsOk(duplicateParameter));
            Assert.AreEqual("already_exists", TestHost.Code(duplicateParameter));

            JObject badParameterType = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_parameter",
                ["controller"] = controllerPath,
                ["name"] = "Bad",
                ["parameterType"] = "vector"
            });
            Assert.IsFalse(TestHost.IsOk(badParameterType));
            Assert.AreEqual("invalid_params", TestHost.Code(badParameterType));

            JObject listParameters = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "list_parameters",
                ["controller"] = controllerPath
            });
            Assert.IsTrue(TestHost.IsOk(listParameters), listParameters.ToString());
            Assert.AreEqual(3, TestHost.Data(listParameters).Value<int>("count"));

            JObject addIdle = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_state",
                ["controller"] = controllerPath,
                ["state"] = "Idle",
                ["makeDefault"] = true
            });
            Assert.IsTrue(TestHost.IsOk(addIdle), addIdle.ToString());
            Assert.IsTrue(TestHost.Data(addIdle).Value<bool>("isDefault"));

            JObject addWalk = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_state",
                ["controller"] = controllerPath,
                ["state"] = "Walk",
                ["clip"] = clipPath
            });
            Assert.IsTrue(TestHost.IsOk(addWalk), addWalk.ToString());
            Assert.AreEqual(clipPath, TestHost.Data(addWalk).Value<string>("clip"));

            JObject duplicateState = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_state",
                ["controller"] = controllerPath,
                ["state"] = "Idle"
            });
            Assert.IsFalse(TestHost.IsOk(duplicateState));
            Assert.AreEqual("already_exists", TestHost.Code(duplicateState));

            JObject listStates = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "list_states",
                ["controller"] = controllerPath
            });
            Assert.IsTrue(TestHost.IsOk(listStates), listStates.ToString());
            Assert.AreEqual(2, TestHost.Data(listStates).Value<int>("count"));
            Assert.AreEqual("Idle", TestHost.Data(listStates).Value<string>("defaultState"));

            JObject controllerInfo = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "get_controller_info",
                ["controller"] = controllerPath
            });
            Assert.IsTrue(TestHost.IsOk(controllerInfo), controllerInfo.ToString());
            Assert.AreEqual(3, TestHost.Data(controllerInfo).Value<int>("parameterCount"));
            Assert.AreEqual("Idle", TestHost.Data(controllerInfo)["layers"][0].Value<string>("defaultState"));

            JObject addTransition = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_transition",
                ["controller"] = controllerPath,
                ["fromState"] = "Idle",
                ["toState"] = "Walk",
                ["duration"] = 0.25
            });
            Assert.IsTrue(TestHost.IsOk(addTransition), addTransition.ToString());
            Assert.AreEqual("Idle", TestHost.Data(addTransition).Value<string>("from"));
            Assert.AreEqual("Walk", TestHost.Data(addTransition).Value<string>("to"));

            JObject missingTarget = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_transition",
                ["controller"] = controllerPath,
                ["fromState"] = "Idle"
            });
            Assert.IsFalse(TestHost.IsOk(missingTarget));
            Assert.AreEqual("invalid_params", TestHost.Code(missingTarget));

            JObject missingState = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "add_transition",
                ["controller"] = controllerPath,
                ["fromState"] = "Idle",
                ["toState"] = "NoSuchState"
            });
            Assert.IsFalse(TestHost.IsOk(missingState));
            Assert.AreEqual("not_found", TestHost.Code(missingState));

            JObject createGo = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpAnimGO"
            });
            Assert.IsTrue(TestHost.IsOk(createGo), createGo.ToString());
            JObject assign = TestHost.Invoke("manage_animation", new JObject
            {
                ["action"] = "assign_animator",
                ["target"] = "McpAnimGO",
                ["controller"] = controllerPath
            });
            Assert.IsTrue(TestHost.IsOk(assign), assign.ToString());
            Assert.IsTrue(TestHost.Data(assign).Value<bool>("addedAnimator"));

            JObject unknown = TestHost.Invoke("manage_animation", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void UiTools_CreateCanvasElementsSetRectAndText()
        {
            JObject summary = TestHost.Invoke("manage_ui", new JObject { ["action"] = "get_info" });
            Assert.IsTrue(TestHost.IsOk(summary), summary.ToString());
            bool uguiAvailable = TestHost.Data(summary).Value<bool>("uguiAvailable");

            JObject canvas = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "create_canvas",
                ["name"] = "McpUiCanvas",
                ["sortingOrder"] = 5
            });
            Assert.IsTrue(TestHost.IsOk(canvas), canvas.ToString());
            JObject canvasData = TestHost.Data(canvas);
            Assert.AreEqual("McpUiCanvas", canvasData["gameObject"].Value<string>("name"));
            Assert.AreEqual("ScreenSpaceOverlay", canvasData.Value<string>("renderMode"));
            Assert.AreEqual(5, canvasData.Value<int>("sortingOrder"));

            JObject badMode = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "create_canvas",
                ["name"] = "McpUiCanvas",
                ["renderMode"] = "Bogus"
            });
            Assert.IsFalse(TestHost.IsOk(badMode));
            Assert.AreEqual("invalid_params", TestHost.Code(badMode));

            JObject element = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "create_element",
                ["parent"] = "McpUiCanvas",
                ["name"] = "McpUiElem",
                ["elementType"] = "empty",
                ["anchoredPosition"] = new JArray(10, 20),
                ["sizeDelta"] = new JArray(100, 50)
            });
            Assert.IsTrue(TestHost.IsOk(element), element.ToString());
            Assert.AreEqual("McpUiElem", TestHost.Data(element)["gameObject"].Value<string>("name"));

            JObject setRect = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "set_rect",
                ["target"] = "McpUiCanvas/McpUiElem",
                ["anchoredPosition"] = new JArray(30, 40),
                ["sizeDelta"] = new JArray(200, 100)
            });
            Assert.IsTrue(TestHost.IsOk(setRect), setRect.ToString());
            JArray sizeDelta = (JArray)TestHost.Data(setRect)["rect"]["sizeDelta"];
            Assert.AreEqual(200f, sizeDelta[0].Value<float>(), 0.001f);
            Assert.AreEqual(100f, sizeDelta[1].Value<float>(), 0.001f);

            JObject info = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "get_info",
                ["target"] = "McpUiCanvas/McpUiElem"
            });
            Assert.IsTrue(TestHost.IsOk(info), info.ToString());

            JObject badElement = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "create_element",
                ["parent"] = "McpUiCanvas",
                ["elementType"] = "spaceship"
            });
            Assert.IsFalse(TestHost.IsOk(badElement));
            Assert.AreEqual("invalid_params", TestHost.Code(badElement));

            if (uguiAvailable)
            {
                JObject text = TestHost.Invoke("manage_ui", new JObject
                {
                    ["action"] = "create_element",
                    ["parent"] = "McpUiCanvas",
                    ["name"] = "McpUiText",
                    ["elementType"] = "text",
                    ["text"] = "Hello",
                    ["fontSize"] = 20
                });
                Assert.IsTrue(TestHost.IsOk(text), text.ToString());
                Assert.AreEqual("Hello", TestHost.Data(text).Value<string>("text"));

                JObject setText = TestHost.Invoke("manage_ui", new JObject
                {
                    ["action"] = "set_text",
                    ["target"] = "McpUiCanvas/McpUiText",
                    ["text"] = "World"
                });
                Assert.IsTrue(TestHost.IsOk(setText), setText.ToString());
                Assert.AreEqual("World", TestHost.Data(setText).Value<string>("text"));

                JObject button = TestHost.Invoke("manage_ui", new JObject
                {
                    ["action"] = "create_element",
                    ["parent"] = "McpUiCanvas",
                    ["name"] = "McpUiButton",
                    ["elementType"] = "button",
                    ["label"] = "Click"
                });
                Assert.IsTrue(TestHost.IsOk(button), button.ToString());
                Assert.IsTrue(TestHost.Data(button).Value<bool>("isButton"));
            }
            else
            {
                JObject text = TestHost.Invoke("manage_ui", new JObject
                {
                    ["action"] = "create_element",
                    ["parent"] = "McpUiCanvas",
                    ["elementType"] = "text"
                });
                Assert.IsFalse(TestHost.IsOk(text));
                Assert.AreEqual("ugui_unavailable", TestHost.Code(text));
            }

            JObject fontGroup = TestHost.Invoke("manage_ui", new JObject
            {
                ["action"] = "set_canvas_group",
                ["target"] = "McpUiCanvas",
                ["alpha"] = 0.5,
                ["interactable"] = false
            });
            Assert.IsTrue(TestHost.IsOk(fontGroup), fontGroup.ToString());
            Assert.AreEqual(0.5f, TestHost.Data(fontGroup).Value<float>("alpha"), 0.001f);
        }

        [Test]
        public void VfxTools_CreateGetSetControlAndTrailLine()
        {
            JObject capabilities = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "capabilities" });
            Assert.IsTrue(TestHost.IsOk(capabilities), capabilities.ToString());
            Assert.IsTrue(TestHost.Data(capabilities).Value<bool>("particleSystem"));
            Assert.IsTrue(TestHost.Data(capabilities).Value<bool>("trailRenderer"));
            Assert.IsTrue(TestHost.Data(capabilities).Value<bool>("lineRenderer"));

            JObject createGo = TestHost.Invoke("manage_gameobject", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpVfxGo",
                ["primitive"] = "sphere"
            });
            Assert.IsTrue(TestHost.IsOk(createGo), createGo.ToString());

            JObject create = TestHost.Invoke("manage_vfx", new JObject
            {
                ["action"] = "create",
                ["target"] = "McpVfxGo",
                ["properties"] = new JObject
                {
                    ["duration"] = 2.0,
                    ["loop"] = false,
                    ["startSpeed"] = 3.0,
                    ["maxParticles"] = 50
                }
            });
            Assert.IsTrue(TestHost.IsOk(create), create.ToString());

            JObject get = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "get", ["target"] = "McpVfxGo" });
            Assert.IsTrue(TestHost.IsOk(get), get.ToString());
            Assert.IsNotNull(TestHost.Data(get)["particleSystem"]);

            JObject set = TestHost.Invoke("manage_vfx", new JObject
            {
                ["action"] = "set",
                ["target"] = "McpVfxGo",
                ["properties"] = new JObject { ["startSize"] = 0.5 }
            });
            Assert.IsTrue(TestHost.IsOk(set), set.ToString());

            Assert.IsTrue(TestHost.IsOk(TestHost.Invoke("manage_vfx", new JObject { ["action"] = "play", ["target"] = "McpVfxGo" })));
            Assert.IsTrue(TestHost.IsOk(TestHost.Invoke("manage_vfx", new JObject { ["action"] = "pause", ["target"] = "McpVfxGo" })));
            Assert.IsTrue(TestHost.IsOk(TestHost.Invoke("manage_vfx", new JObject { ["action"] = "stop", ["target"] = "McpVfxGo" })));

            JObject trail = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "create_trail", ["target"] = "McpVfxGo" });
            Assert.IsTrue(TestHost.IsOk(trail), trail.ToString());
            JObject line = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "create_line", ["target"] = "McpVfxGo" });
            Assert.IsTrue(TestHost.IsOk(line), line.ToString());

            JObject getAll = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "get", ["target"] = "McpVfxGo" });
            Assert.IsTrue(TestHost.IsOk(getAll), getAll.ToString());
            Assert.IsNotNull(TestHost.Data(getAll)["particleSystem"]);
            Assert.IsNotNull(TestHost.Data(getAll)["trailRenderer"]);
            Assert.IsNotNull(TestHost.Data(getAll)["lineRenderer"]);

            JObject missingTarget = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "get", ["target"] = "NoSuchVfxObject" });
            Assert.IsFalse(TestHost.IsOk(missingTarget));
            Assert.AreEqual("not_found", TestHost.Code(missingTarget));

            JObject unknown = TestHost.Invoke("manage_vfx", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void SceneProfilerGraphicsPhysicsCameraBuildAndPackages()
        {
            JObject sceneInfo = TestHost.Invoke("manage_scene", new JObject { ["action"] = "get_info" });
            Assert.IsTrue(TestHost.IsOk(sceneInfo), sceneInfo.ToString());
            Assert.IsNotNull(TestHost.Data(sceneInfo)["activeScene"]);
            JObject active = TestHost.Invoke("manage_scene", new JObject { ["action"] = "get_active" });
            Assert.IsTrue(TestHost.IsOk(active), active.ToString());
            JObject hierarchy = TestHost.Invoke("manage_scene", new JObject { ["action"] = "get_hierarchy", ["depth"] = 2 });
            Assert.IsTrue(TestHost.IsOk(hierarchy), hierarchy.ToString());
            JObject sceneList = TestHost.Invoke("manage_scene", new JObject { ["action"] = "list", ["folder"] = "Assets", ["limit"] = 10 });
            Assert.IsTrue(TestHost.IsOk(sceneList), sceneList.ToString());
            JObject sceneBuild = TestHost.Invoke("manage_scene", new JObject { ["action"] = "get_build_settings" });
            Assert.IsTrue(TestHost.IsOk(sceneBuild), sceneBuild.ToString());
            JObject sceneUnknown = TestHost.Invoke("manage_scene", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(sceneUnknown));

            JObject stats = TestHost.Invoke("manage_profiler", new JObject { ["action"] = "get_stats" });
            Assert.IsTrue(TestHost.IsOk(stats), stats.ToString());
            JObject memory = TestHost.Invoke("manage_profiler", new JObject { ["action"] = "get_memory" });
            Assert.IsTrue(TestHost.IsOk(memory), memory.ToString());
            JObject markers = TestHost.Invoke("manage_profiler", new JObject { ["action"] = "list_markers", ["query"] = "GC", ["limit"] = 5 });
            Assert.IsTrue(TestHost.IsOk(markers), markers.ToString());
            JObject profilerUnknown = TestHost.Invoke("manage_profiler", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(profilerUnknown));

            JObject graphics = TestHost.Invoke("manage_graphics", new JObject { ["action"] = "get_settings" });
            Assert.IsTrue(TestHost.IsOk(graphics), graphics.ToString());
            JObject quality = TestHost.Invoke("manage_graphics", new JObject { ["action"] = "get_quality" });
            Assert.IsTrue(TestHost.IsOk(quality), quality.ToString());
            JObject lighting = TestHost.Invoke("manage_graphics", new JObject { ["action"] = "get_lighting" });
            Assert.IsTrue(TestHost.IsOk(lighting), lighting.ToString());
            JObject graphicsUnknown = TestHost.Invoke("manage_graphics", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(graphicsUnknown));

            JObject physicsSettings = TestHost.Invoke("manage_physics", new JObject { ["action"] = "get_settings" });
            Assert.IsTrue(TestHost.IsOk(physicsSettings), physicsSettings.ToString());
            JObject physicsLayers = TestHost.Invoke("manage_physics", new JObject { ["action"] = "get_layers" });
            Assert.IsTrue(TestHost.IsOk(physicsLayers), physicsLayers.ToString());

            JObject raycast = TestHost.Invoke("manage_physics", new JObject
            {
                ["action"] = "raycast",
                ["origin"] = new JArray(0, 10, 0),
                ["direction"] = new JArray(0, -1, 0),
                ["distance"] = 5
            });
            Assert.IsTrue(TestHost.IsOk(raycast), raycast.ToString());
            Assert.IsNotNull(TestHost.Data(raycast)["hit"]);

            string physMatPath = TestHost.TempFolder + "/McpPhys.physicMaterial";
            JObject createMaterial = TestHost.Invoke("manage_physics", new JObject
            {
                ["action"] = "create_material",
                ["path"] = physMatPath,
                ["dynamicFriction"] = 0.4,
                ["staticFriction"] = 0.5,
                ["bounciness"] = 0.2
            });
            Assert.IsTrue(TestHost.IsOk(createMaterial), createMaterial.ToString());
            Assert.AreEqual(physMatPath, TestHost.Data(createMaterial).Value<string>("path"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(physMatPath)));

            JObject materialDup = TestHost.Invoke("manage_physics", new JObject
            {
                ["action"] = "create_material",
                ["path"] = physMatPath
            });
            Assert.IsFalse(TestHost.IsOk(materialDup));
            Assert.AreEqual("already_exists", TestHost.Code(materialDup));

            JObject getMaterial = TestHost.Invoke("manage_physics", new JObject
            {
                ["action"] = "get_material",
                ["path"] = physMatPath
            });
            Assert.IsTrue(TestHost.IsOk(getMaterial), getMaterial.ToString());

            JObject cameraCreate = TestHost.Invoke("manage_camera", new JObject
            {
                ["action"] = "create",
                ["name"] = "McpCameraGo",
                ["position"] = new JArray(0, 0, -10),
                ["fieldOfView"] = 50
            });
            Assert.IsTrue(TestHost.IsOk(cameraCreate), cameraCreate.ToString());
            JObject cameraList = TestHost.Invoke("manage_camera", new JObject { ["action"] = "list" });
            Assert.IsTrue(TestHost.IsOk(cameraList), cameraList.ToString());
            JObject cameraInfo = TestHost.Invoke("manage_camera", new JObject
            {
                ["action"] = "get_info",
                ["target"] = "McpCameraGo"
            });
            Assert.IsTrue(TestHost.IsOk(cameraInfo), cameraInfo.ToString());
            JObject cameraSet = TestHost.Invoke("manage_camera", new JObject
            {
                ["action"] = "set_properties",
                ["target"] = "McpCameraGo",
                ["fieldOfView"] = 60,
                ["orthographic"] = true
            });
            Assert.IsTrue(TestHost.IsOk(cameraSet), cameraSet.ToString());
            JObject cameraUnknown = TestHost.Invoke("manage_camera", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(cameraUnknown));

            JObject buildSettings = TestHost.Invoke("manage_build", new JObject { ["action"] = "get_build_settings" });
            Assert.IsTrue(TestHost.IsOk(buildSettings), buildSettings.ToString());
            JObject targets = TestHost.Invoke("manage_build", new JObject { ["action"] = "list_build_targets" });
            Assert.IsTrue(TestHost.IsOk(targets), targets.ToString());
            JObject buildJobMissing = TestHost.Invoke("manage_build", new JObject { ["action"] = "get_job" });
            Assert.IsFalse(TestHost.IsOk(buildJobMissing));
            Assert.AreEqual("invalid_params", TestHost.Code(buildJobMissing));
            JObject buildJobUnknown = TestHost.Invoke("manage_build", new JObject { ["action"] = "get_job", ["job_id"] = "no-such-job" });
            Assert.IsFalse(TestHost.IsOk(buildJobUnknown));
            Assert.AreEqual("not_found", TestHost.Code(buildJobUnknown));

            JObject packages = TestHost.Invoke("manage_packages", new JObject { ["action"] = "list" });
            Assert.IsTrue(TestHost.IsOk(packages), packages.ToString());
            Assert.IsTrue(((JArray)TestHost.Data(packages)["packages"]).Count > 0);
            JObject testFramework = TestHost.Invoke("manage_packages", new JObject
            {
                ["action"] = "get",
                ["name"] = "com.unity.test-framework"
            });
            Assert.IsTrue(TestHost.IsOk(testFramework), testFramework.ToString());
            JObject missingPackage = TestHost.Invoke("manage_packages", new JObject
            {
                ["action"] = "get",
                ["name"] = "com.beaggifa.definitely-not-installed-package"
            });
            Assert.IsFalse(TestHost.IsOk(missingPackage));
            Assert.AreEqual("not_found", TestHost.Code(missingPackage));
            JObject packageJobMissing = TestHost.Invoke("manage_packages", new JObject { ["action"] = "get_job" });
            Assert.IsFalse(TestHost.IsOk(packageJobMissing));
            Assert.AreEqual("invalid_params", TestHost.Code(packageJobMissing));
        }

        [UnityTest]
        public IEnumerator BuildTools_QueuesTempPlatformBuildAndPollJob()
        {
            string scenePath = TestHost.TempFolder + "/McpBuildScene.unity";
            Scene activeScene = SceneManager.GetActiveScene();
            Assert.IsTrue(EditorSceneManager.SaveScene(activeScene, scenePath, true), "Failed to save build scene copy");
            AssetDatabase.Refresh();

            string outputDir = Path.Combine(TestHost.ProjectRoot, "Temp", "UnityMcpBuildTest");
            try
            {
                if (Directory.Exists(outputDir))
                {
                    Directory.Delete(outputDir, true);
                }
            }
            catch
            {
            }
            string outputPath = Path.Combine(outputDir, "McpTestBuild.exe");

            JObject build = TestHost.Invoke("manage_build", new JObject
            {
                ["action"] = "build",
                ["target"] = "StandaloneWindows64",
                ["outputPath"] = outputPath,
                ["scenes"] = new JArray(scenePath)
            });
            Assert.IsTrue(TestHost.IsOk(build), build.ToString());
            string jobId = TestHost.Data(build).Value<string>("job_id");
            Assert.IsFalse(string.IsNullOrEmpty(jobId));

            JObject final = null;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 240000)
            {
                JObject job = TestHost.Invoke("manage_build", new JObject
                {
                    ["action"] = "get_job",
                    ["job_id"] = jobId
                });
                Assert.IsTrue(TestHost.IsOk(job), job.ToString());
                if (TestHost.Data(job).Value<bool>("finished"))
                {
                    final = job;
                    break;
                }
                yield return null;
            }
            Assert.IsNotNull(final, "Build job did not finish within timeout");
            JObject data = TestHost.Data(final);
            string status = data.Value<string>("status");
            Assert.IsTrue(status == "succeeded" || status == "failed", data.ToString());
            Assert.IsNotNull(data["result"], data.ToString());
            if (status == "succeeded")
            {
                Assert.AreEqual("Succeeded", data["result"].Value<string>("result"), data.ToString());
                Assert.IsTrue(File.Exists(outputPath), "Build output not found: " + outputPath);
            }
            try
            {
                if (Directory.Exists(outputDir))
                {
                    Directory.Delete(outputDir, true);
                }
            }
            catch
            {
            }
        }
    }
}
