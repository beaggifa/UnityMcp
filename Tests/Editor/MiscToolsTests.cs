using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace UnityMcp.Editor.Tests
{
    public class McpTestScriptable : ScriptableObject
    {
        public int number;
        public string label;
    }

    public class MiscToolsTests
    {
        [SetUp]
        public void SetUp()
        {
            TestHost.DestroySceneObjects("McpMenuTestObject");
            TestHost.ResetTempFolders();
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.DestroySceneObjects("McpMenuTestObject");
            TestHost.ResetTempFolders();
        }

        [Test]
        public void DocsAndReflectTools_SearchTypesMembersAndUrls()
        {
            JObject docsStatus = TestHost.Invoke("unity_docs", new JObject { ["action"] = "status" });
            Assert.IsTrue(TestHost.IsOk(docsStatus), docsStatus.ToString());

            JObject docsUrl = TestHost.Invoke("unity_docs", new JObject
            {
                ["action"] = "url",
                ["type"] = "UnityEngine.GameObject"
            });
            Assert.IsTrue(TestHost.IsOk(docsUrl), docsUrl.ToString());
            StringAssert.Contains("GameObject", TestHost.Data(docsUrl).Value<string>("url"));

            JObject docsMissingType = TestHost.Invoke("unity_docs", new JObject { ["action"] = "url" });
            Assert.IsFalse(TestHost.IsOk(docsMissingType));
            Assert.AreEqual("invalid_params", TestHost.Code(docsMissingType));

            JObject docsUnknown = TestHost.Invoke("unity_docs", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(docsUnknown));

            JObject findType = TestHost.Invoke("unity_reflect", new JObject
            {
                ["action"] = "find_type",
                ["query"] = "GameObject",
                ["limit"] = 5
            });
            Assert.IsTrue(TestHost.IsOk(findType), findType.ToString());

            JObject getType = TestHost.Invoke("unity_reflect", new JObject
            {
                ["action"] = "get_type",
                ["type"] = "UnityEngine.GameObject"
            });
            Assert.IsTrue(TestHost.IsOk(getType), getType.ToString());

            JObject getMember = TestHost.Invoke("unity_reflect", new JObject
            {
                ["action"] = "get_member",
                ["type"] = "UnityEngine.Transform",
                ["member"] = "position"
            });
            Assert.IsTrue(TestHost.IsOk(getMember), getMember.ToString());

            JObject assemblies = TestHost.Invoke("unity_reflect", new JObject { ["action"] = "list_assemblies" });
            Assert.IsTrue(TestHost.IsOk(assemblies), assemblies.ToString());

            JObject missingQuery = TestHost.Invoke("unity_reflect", new JObject { ["action"] = "find_type" });
            Assert.IsFalse(TestHost.IsOk(missingQuery));
            Assert.AreEqual("invalid_params", TestHost.Code(missingQuery));

            JObject unknownType = TestHost.Invoke("unity_reflect", new JObject
            {
                ["action"] = "get_type",
                ["type"] = "UnityMcp.Tests.NoSuchTypeAnywhere"
            });
            Assert.IsFalse(TestHost.IsOk(unknownType));
            Assert.AreEqual("not_found", TestHost.Code(unknownType));

            JObject reflectUnknown = TestHost.Invoke("unity_reflect", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(reflectUnknown));
        }

        [Test]
        public void ScriptableObjectTools_CreateGetSetListDelete()
        {
            string assetPath = TestHost.TempFolder + "/McpTestAsset.asset";
            JObject create = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "create",
                ["type"] = "McpTestScriptable",
                ["path"] = assetPath,
                ["properties"] = new JObject
                {
                    ["number"] = 7,
                    ["label"] = "hello"
                }
            });
            Assert.IsTrue(TestHost.IsOk(create), create.ToString());
            Assert.AreEqual(assetPath, TestHost.Data(create).Value<string>("path"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(assetPath)));

            JObject duplicate = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "create",
                ["type"] = "McpTestScriptable",
                ["path"] = assetPath
            });
            Assert.IsFalse(TestHost.IsOk(duplicate));
            Assert.AreEqual("already_exists", TestHost.Code(duplicate));

            JObject unknownType = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "create",
                ["type"] = "NoSuchScriptableTypeMcp",
                ["path"] = TestHost.TempFolder + "/Nope.asset"
            });
            Assert.IsFalse(TestHost.IsOk(unknownType));
            Assert.AreEqual("type_not_found", TestHost.Code(unknownType));

            JObject get = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "get",
                ["path"] = assetPath
            });
            Assert.IsTrue(TestHost.IsOk(get), get.ToString());
            Assert.AreEqual(7, TestHost.Data(get)["properties"].Value<int>("number"));
            Assert.AreEqual("hello", TestHost.Data(get)["properties"].Value<string>("label"));

            JObject set = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "set",
                ["path"] = assetPath,
                ["properties"] = new JObject { ["number"] = 42, ["label"] = "updated" }
            });
            Assert.IsTrue(TestHost.IsOk(set), set.ToString());
            Assert.AreEqual(42, TestHost.Data(set)["properties"].Value<int>("number"));

            JObject getAgain = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "get",
                ["path"] = assetPath
            });
            Assert.IsTrue(TestHost.IsOk(getAgain), getAgain.ToString());
            Assert.AreEqual("updated", TestHost.Data(getAgain)["properties"].Value<string>("label"));

            JObject setMissing = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "set",
                ["path"] = assetPath
            });
            Assert.IsFalse(TestHost.IsOk(setMissing));
            Assert.AreEqual("invalid_params", TestHost.Code(setMissing));

            JObject list = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "list",
                ["type"] = "McpTestScriptable",
                ["limit"] = 50
            });
            Assert.IsTrue(TestHost.IsOk(list), list.ToString());
            StringAssert.Contains("McpTestAsset.asset", TestHost.Data(list).ToString());

            JObject listUnknownType = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "list",
                ["type"] = "NoSuchScriptableTypeMcp"
            });
            Assert.IsFalse(TestHost.IsOk(listUnknownType));
            Assert.AreEqual("type_not_found", TestHost.Code(listUnknownType));

            JObject delete = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "delete",
                ["path"] = assetPath
            });
            Assert.IsTrue(TestHost.IsOk(delete), delete.ToString());
            Assert.IsFalse(File.Exists(TestHost.FullPath(assetPath)));

            JObject deleteAgain = TestHost.Invoke("manage_scriptable_object", new JObject
            {
                ["action"] = "delete",
                ["path"] = assetPath
            });
            Assert.IsFalse(TestHost.IsOk(deleteAgain));
            Assert.AreEqual("not_found", TestHost.Code(deleteAgain));

            JObject unknown = TestHost.Invoke("manage_scriptable_object", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(unknown));
        }

        [Test]
        public void ExecuteCode_ReportsRoslynAvailabilityOrExecutesSnippet()
        {
            JObject missing = TestHost.Invoke("execute_code", new JObject());
            Assert.IsFalse(TestHost.IsOk(missing));
            Assert.AreEqual("invalid_params", TestHost.Code(missing));

            JObject capabilities = TestHost.Invoke("manage_script_capabilities");
            Assert.IsTrue(TestHost.IsOk(capabilities), capabilities.ToString());
            bool roslynAvailable = TestHost.Data(capabilities).Value<bool>("roslynExecuteCode");

            JObject run = TestHost.Invoke("execute_code", new JObject { ["code"] = "return 40 + 2;" });
            if (roslynAvailable)
            {
                Assert.IsTrue(TestHost.IsOk(run), run.ToString());
                Assert.AreEqual(42, TestHost.Data(run).Value<int>("result"));
            }
            else
            {
                Assert.IsFalse(TestHost.IsOk(run));
                Assert.AreEqual("roslyn_unavailable", TestHost.Code(run));
                Assert.IsFalse(TestHost.Data(run).Value<bool>("roslynAvailable"));
            }
        }

        [Test]
        public void TestingTools_ValidateModeAndJobLookupErrors()
        {
            JObject badMode = TestHost.Invoke("run_tests", new JObject { ["mode"] = "bogus" });
            Assert.IsFalse(TestHost.IsOk(badMode));
            Assert.AreEqual("invalid_params", TestHost.Code(badMode));

            if (Application.isBatchMode)
            {
                JObject busy = TestHost.Invoke("run_tests", new JObject
                {
                    ["mode"] = "EditMode",
                    ["test_names"] = new JArray("UnityMcp.Editor.Tests.MiscToolsTests.TestingTools_ValidateModeAndJobLookupErrors")
                });
                Assert.IsFalse(TestHost.IsOk(busy), busy.ToString());
                Assert.AreEqual("test_in_progress", TestHost.Code(busy));
                Assert.AreEqual("unity_test_runner", TestHost.Data(busy).Value<string>("source"));
            }

            JObject missingJob = TestHost.Invoke("get_test_job", new JObject());
            Assert.IsFalse(TestHost.IsOk(missingJob));
            Assert.AreEqual("invalid_params", TestHost.Code(missingJob));

            JObject unknownJob = TestHost.Invoke("get_test_job", new JObject { ["job_id"] = "no-such-test-job" });
            Assert.IsFalse(TestHost.IsOk(unknownJob));
            Assert.AreEqual("not_found", TestHost.Code(unknownJob));
        }

        [Test]
        public void MenuInstanceRefreshAndAvailabilityTools_Work()
        {
            JObject refresh = TestHost.Invoke("refresh_unity");
            Assert.IsTrue(TestHost.IsOk(refresh), refresh.ToString());
            Assert.IsTrue(TestHost.Data(refresh).Value<bool>("refreshed"));

            JObject menuList = TestHost.Invoke("execute_menu_item", new JObject
            {
                ["action"] = "list",
                ["filter"] = "Unity MCP",
                ["limit"] = 20
            });
            Assert.IsTrue(TestHost.IsOk(menuList), menuList.ToString());
            StringAssert.Contains("Tools/Unity MCP", TestHost.Data(menuList).ToString());

            JObject menuExists = TestHost.Invoke("execute_menu_item", new JObject
            {
                ["action"] = "exists",
                ["menuPath"] = "Tools/Unity MCP"
            });
            Assert.IsTrue(TestHost.IsOk(menuExists), menuExists.ToString());
            Assert.IsTrue(TestHost.Data(menuExists).Value<bool>("exists"));

            JObject menuMissing = TestHost.Invoke("execute_menu_item", new JObject
            {
                ["action"] = "execute"
            });
            Assert.IsFalse(TestHost.IsOk(menuMissing));
            Assert.AreEqual("invalid_params", TestHost.Code(menuMissing));

            JObject menuUnknown = TestHost.Invoke("execute_menu_item", new JObject { ["action"] = "bogus" });
            Assert.AreEqual("invalid_action", TestHost.Code(menuUnknown));

            JObject instance = TestHost.Invoke("set_active_instance", new JObject
            {
                ["instance"] = Path.GetFileName(TestHost.ProjectRoot)
            });
            Assert.IsTrue(TestHost.IsOk(instance), instance.ToString());
            Assert.IsTrue(TestHost.Data(instance).Value<bool>("matched"));

            JObject instanceMiss = TestHost.Invoke("set_active_instance", new JObject
            {
                ["instance"] = "definitely-not-this-project"
            });
            Assert.IsTrue(TestHost.IsOk(instanceMiss), instanceMiss.ToString());
            Assert.IsFalse(TestHost.Data(instanceMiss).Value<bool>("matched"));

            JObject proBuilder = TestHost.Invoke("manage_probuilder", new JObject { ["action"] = "capabilities" });
            if (McpCompat.IsPackageInstalled("com.unity.probuilder"))
            {
                Assert.IsTrue(TestHost.IsOk(proBuilder), proBuilder.ToString());
            }
            else
            {
                Assert.IsFalse(TestHost.IsOk(proBuilder));
                Assert.AreEqual("tool_unavailable", TestHost.Code(proBuilder));
                Assert.IsNotNull(TestHost.Data(proBuilder));
                StringAssert.Contains("com.unity.probuilder", TestHost.Data(proBuilder).Value<string>("reason"));
            }
        }
    }
}
