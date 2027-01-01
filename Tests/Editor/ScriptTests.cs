using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace UnityMcp.Editor.Tests
{
    public class ScriptTests
    {
        private const string SampleText = TestHost.TempFolder + "/sample.txt";
        private static readonly string ProbeScript = TestHost.HiddenFolder + "/ProbeScript.cs";
        private static readonly string EditProbe = TestHost.HiddenFolder + "/EditProbe.cs";
        private static readonly string BrokenScript = TestHost.HiddenFolder + "/BrokenScript.cs";

        [SetUp]
        public void SetUp()
        {
            TestHost.ResetTempFolders();
            McpLog.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            TestHost.ResetTempFolders();
        }

        [Test]
        public void ApplyTextEdits_ReplacesInsertsDeletesAndValidatesRanges()
        {
            string full = TestHost.FullPath(SampleText);
            File.WriteAllText(full, "one\ntwo\nthree\nfour\n", new UTF8Encoding(false));

            JObject env = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "delete", ["startLine"] = 4, ["endLine"] = 4 },
                    new JObject { ["type"] = "replace", ["startLine"] = 2, ["endLine"] = 3, ["content"] = "TWO-THREE" },
                    new JObject { ["type"] = "insert", ["startLine"] = 1, ["content"] = "HEADER" }
                }
            });
            Assert.IsTrue(TestHost.IsOk(env), env.ToString());
            JObject data = TestHost.Data(env);
            Assert.AreEqual(3, data.Value<int>("applied"));
            Assert.AreEqual(3, data.Value<int>("lineCount"));
            Assert.AreEqual(64, data.Value<string>("sha256").Length);
            string content = File.ReadAllText(full).Replace("\r\n", "\n").TrimEnd('\n');
            Assert.AreEqual("HEADER\none\nTWO-THREE", content);

            JObject read = TestHost.Invoke("manage_script", new JObject { ["action"] = "read", ["path"] = SampleText });
            Assert.IsTrue(TestHost.IsOk(read));
            StringAssert.Contains("TWO-THREE", TestHost.Data(read).Value<string>("content"));

            JObject overlap = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "replace", ["startLine"] = 1, ["endLine"] = 2, ["content"] = "x" },
                    new JObject { ["type"] = "replace", ["startLine"] = 2, ["endLine"] = 3, ["content"] = "y" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(overlap));
            StringAssert.Contains("Overlapping", overlap.Value<string>("message"));

            JObject outOfRange = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "replace", ["startLine"] = 1, ["endLine"] = 99, ["content"] = "x" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(outOfRange));
            Assert.AreEqual("invalid_params", TestHost.Code(outOfRange));
            StringAssert.Contains("out of bounds", outOfRange.Value<string>("message").ToLowerInvariant());

            JObject zeroLine = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "insert", ["startLine"] = 0, ["content"] = "x" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(zeroLine));

            JObject badType = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "bogus", ["startLine"] = 1 }
                }
            });
            Assert.AreEqual("invalid_params", TestHost.Code(badType));

            JObject missingContent = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "replace", ["startLine"] = 1, ["endLine"] = 1 }
                }
            });
            Assert.IsFalse(TestHost.IsOk(missingContent));
            StringAssert.Contains("requires content", missingContent.Value<string>("message"));

            JObject missingPath = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray()
            });
            Assert.AreEqual("invalid_params", TestHost.Code(missingPath));

            JObject escape = TestHost.Invoke("apply_text_edits", new JObject
            {
                ["path"] = "Assets/../escape.txt",
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "insert", ["startLine"] = 1, ["content"] = "x" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(escape));
        }

        [Test]
        public void ManageScript_CreatesReadsInspectsFindsAndDeletes()
        {
            string content = "using UnityEngine;\n\npublic class ProbeScript : MonoBehaviour\n{\n    public int Value = 1;\n}\n";
            JObject created = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "create",
                ["path"] = ProbeScript,
                ["content"] = content,
                ["script_type"] = "MonoBehaviour"
            });
            Assert.IsTrue(TestHost.IsOk(created), created.ToString());
            JObject createdData = TestHost.Data(created);
            Assert.AreEqual("ProbeScript", createdData.Value<string>("className"));
            Assert.AreEqual("MonoBehaviour", createdData.Value<string>("scriptType"));
            Assert.AreEqual(64, createdData.Value<string>("sha256").Length);
            Assert.AreEqual(6, createdData.Value<int>("lineCount"));
            Assert.IsFalse(createdData.Value<bool>("overwritten"));
            Assert.IsTrue(File.Exists(TestHost.FullPath(ProbeScript)));
            Assert.IsFalse(File.ReadAllBytes(TestHost.FullPath(ProbeScript)).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "File should not have a UTF-8 BOM");

            JObject exists = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "create",
                ["path"] = ProbeScript,
                ["content"] = content
            });
            Assert.IsFalse(TestHost.IsOk(exists));
            Assert.AreEqual("already_exists", TestHost.Code(exists));

            JObject overwritten = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "create",
                ["path"] = ProbeScript,
                ["content"] = content,
                ["overwrite"] = true
            });
            Assert.IsTrue(TestHost.IsOk(overwritten), overwritten.ToString());
            Assert.IsTrue(TestHost.Data(overwritten).Value<bool>("overwritten"));

            JObject invalidClassName = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "create",
                ["path"] = TestHost.HiddenFolder + "/Bad.cs",
                ["content"] = "public class Bad-Name { }\n"
            });
            Assert.IsFalse(TestHost.IsOk(invalidClassName));

            JObject read = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "read",
                ["path"] = ProbeScript,
                ["startLine"] = 3,
                ["endLine"] = 5
            });
            Assert.IsTrue(TestHost.IsOk(read), read.ToString());
            JObject readData = TestHost.Data(read);
            Assert.AreEqual(6, readData.Value<int>("lineCount"));
            StringAssert.Contains("class ProbeScript", readData.Value<string>("content"));
            StringAssert.Contains("Value = 1", readData.Value<string>("content"));

            JObject info = TestHost.Invoke("manage_script", new JObject { ["action"] = "get_info", ["path"] = ProbeScript });
            Assert.IsTrue(TestHost.IsOk(info), info.ToString());
            JObject infoData = TestHost.Data(info);
            Assert.IsTrue(infoData.Value<bool>("exists"));
            Assert.AreEqual("ProbeScript", infoData.Value<string>("className"));
            Assert.AreEqual(6, infoData.Value<int>("lineCount"));
            Assert.IsTrue(infoData.Value<bool>("isMonoBehaviour"));
            Assert.IsFalse(infoData.Value<bool>("isScriptableObject"));
            Assert.IsFalse(infoData.Value<bool>("usesUnityEditor"));

            JObject list = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "list",
                ["folder"] = TestHost.HiddenFolder,
                ["recursive"] = false
            });
            Assert.IsTrue(TestHost.IsOk(list), list.ToString());
            JObject listData = TestHost.Data(list);
            Assert.IsTrue(((JArray)listData["scripts"]).Any(s => s.Value<string>("name") == "ProbeScript.cs"));
            Assert.IsTrue(listData.Value<int>("total") >= 1);

            JObject sha = TestHost.Invoke("manage_script", new JObject { ["action"] = "get_sha", ["path"] = ProbeScript });
            Assert.IsTrue(TestHost.IsOk(sha), sha.ToString());
            Assert.AreEqual(createdData.Value<string>("sha256"), TestHost.Data(sha).Value<string>("sha256"));
            Assert.Greater(TestHost.Data(sha).Value<int>("bytes"), 0);

            JObject find = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "find_in_file",
                ["path"] = ProbeScript,
                ["pattern"] = "Value = 1"
            });
            Assert.IsTrue(TestHost.IsOk(find), find.ToString());
            JObject findData = TestHost.Data(find);
            Assert.AreEqual(1, findData.Value<int>("count"));
            Assert.AreEqual(5, findData["matches"][0].Value<int>("line"));
            StringAssert.Contains("Value = 1", findData["matches"][0].Value<string>("text"));

            JObject regexFind = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "find_in_file",
                ["path"] = ProbeScript,
                ["pattern"] = "public\\s+int\\s+\\w+",
                ["regex"] = true
            });
            Assert.IsTrue(TestHost.IsOk(regexFind), regexFind.ToString());
            Assert.AreEqual(1, TestHost.Data(regexFind).Value<int>("count"));

            JObject badRegex = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "find_in_file",
                ["path"] = ProbeScript,
                ["pattern"] = "[unclosed",
                ["regex"] = true
            });
            Assert.IsFalse(TestHost.IsOk(badRegex));
            Assert.AreEqual("invalid_regex", TestHost.Code(badRegex));

            JObject capabilities = TestHost.Invoke("manage_script_capabilities", new JObject());
            Assert.IsTrue(TestHost.IsOk(capabilities), capabilities.ToString());
            JObject capData = TestHost.Data(capabilities);
            Assert.IsTrue(capData.Value<bool>("scriptWrite"));
            Assert.AreEqual(1048576, capData.Value<int>("maxReadBytes"));
            CollectionAssert.AreEquivalent(new[] { "replace", "insert", "delete" }, capData["textEdits"].Select(t => t.Value<string>()).ToArray());
            CollectionAssert.Contains(capData["structuredEdits"].Select(t => t.Value<string>()).ToArray(), "replace_text");
            Assert.IsTrue(capData["roslynExecuteCode"].Type == JTokenType.Boolean);

            JObject deleted = TestHost.Invoke("manage_script", new JObject { ["action"] = "delete", ["path"] = ProbeScript });
            Assert.IsTrue(TestHost.IsOk(deleted), deleted.ToString());
            Assert.IsFalse(File.Exists(TestHost.FullPath(ProbeScript)));
            JObject missingRead = TestHost.Invoke("manage_script", new JObject { ["action"] = "read", ["path"] = ProbeScript });
            Assert.AreEqual("not_found", TestHost.Code(missingRead));
        }

        [Test]
        public void ScriptApplyEdits_SupportsTextMethodOperationsAndValidation()
        {
            string content = "using UnityEngine;\n\npublic class EditProbe : MonoBehaviour\n{\n    public int Value = 1;\n\n    public void Hello()\n    {\n        Debug.Log(\"Hello\");\n    }\n\n    public void Other()\n    {\n        Debug.Log(\"Hello\");\n    }\n}\n";
            JObject written = TestHost.Invoke("manage_script", new JObject
            {
                ["action"] = "write",
                ["path"] = EditProbe,
                ["content"] = content
            });
            Assert.IsTrue(TestHost.IsOk(written), written.ToString());

            JObject ambiguous = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_text", ["oldText"] = "Hello", ["newText"] = "Bye" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(ambiguous));
            Assert.AreEqual("ambiguous_text", TestHost.Code(ambiguous));

            JObject notFoundText = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["type"] = "replace_text", ["search"] = "does not exist", ["replace"] = "x" }
                }
            });
            Assert.AreEqual("text_not_found", TestHost.Code(notFoundText));

            JObject missingSearch = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_text", ["newText"] = "x" }
                }
            });
            Assert.AreEqual("invalid_params", TestHost.Code(missingSearch));

            JObject replaceText = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_text", ["oldText"] = "public int Value = 1;", ["newText"] = "public int Value = 2;" }
                }
            });
            Assert.IsTrue(TestHost.IsOk(replaceText), replaceText.ToString());
            Assert.AreEqual(1, ((JArray)TestHost.Data(replaceText)["applied"]).Count);

            JObject replaceBody = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_method", ["methodName"] = "Hello", ["body"] = "        Debug.Log(\"Changed\");" }
                }
            });
            Assert.IsTrue(TestHost.IsOk(replaceBody), replaceBody.ToString());
            string afterBody = File.ReadAllText(TestHost.FullPath(EditProbe));
            StringAssert.Contains("Changed", afterBody);
            StringAssert.Contains("Value = 2", afterBody);

            JObject methodNotFound = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_method", ["methodName"] = "MissingMethod", ["body"] = "x" }
                }
            });
            Assert.AreEqual("method_not_found", TestHost.Code(methodNotFound));

            JObject missingReplacement = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_method", ["methodName"] = "Hello" }
                }
            });
            Assert.AreEqual("invalid_params", TestHost.Code(missingReplacement));

            JObject insert = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject
                    {
                        ["op"] = "insert_method",
                        ["className"] = "EditProbe",
                        ["methodName"] = "Added",
                        ["newText"] = "    public void Added()\n    {\n    }\n"
                    }
                }
            });
            Assert.IsTrue(TestHost.IsOk(insert), insert.ToString());
            StringAssert.Contains("public void Added()", File.ReadAllText(TestHost.FullPath(EditProbe)));

            JObject insertAgain = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject
                    {
                        ["op"] = "insert_method",
                        ["className"] = "EditProbe",
                        ["methodName"] = "Added",
                        ["newText"] = "    public void Added()\n    {\n    }\n"
                    }
                }
            });
            Assert.AreEqual("method_exists", TestHost.Code(insertAgain));

            JObject delete = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "delete_method", ["methodName"] = "Other" }
                }
            });
            Assert.IsTrue(TestHost.IsOk(delete), delete.ToString());
            Assert.IsFalse(File.ReadAllText(TestHost.FullPath(EditProbe)).Contains("void Other"));

            JObject deleteAgain = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "delete_method", ["methodName"] = "Other" }
                }
            });
            Assert.AreEqual("method_not_found", TestHost.Code(deleteAgain));

            JObject unknownOp = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = EditProbe,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "explode" }
                }
            });
            Assert.AreEqual("invalid_params", TestHost.Code(unknownOp));

            JObject nonCs = TestHost.Invoke("script_apply_edits", new JObject
            {
                ["path"] = SampleText,
                ["edits"] = new JArray
                {
                    new JObject { ["op"] = "replace_text", ["oldText"] = "a", ["newText"] = "b" }
                }
            });
            Assert.IsFalse(TestHost.IsOk(nonCs));

            JObject validate = TestHost.Invoke("validate_script", new JObject { ["path"] = EditProbe });
            Assert.IsTrue(TestHost.IsOk(validate), validate.ToString());
            Assert.IsTrue(TestHost.Data(validate).Value<bool>("valid"), validate.ToString());
            Assert.AreEqual("structural", TestHost.Data(validate).Value<string>("mode"));
            Assert.AreEqual(0, TestHost.Data(validate).Value<int>("errorCount"));

            File.WriteAllText(TestHost.FullPath(BrokenScript), "public class Broken\n{\n    void X()\n    {\n        if (true) {\n}\n", new UTF8Encoding(false));
            JObject broken = TestHost.Invoke("validate_script", new JObject { ["path"] = BrokenScript });
            Assert.IsTrue(TestHost.IsOk(broken), broken.ToString());
            Assert.IsFalse(TestHost.Data(broken).Value<bool>("valid"));
            Assert.Greater(TestHost.Data(broken).Value<int>("errorCount"), 0);
            Assert.IsTrue(((JArray)TestHost.Data(broken)["errors"]).Count > 0);

            File.WriteAllText(TestHost.FullPath(BrokenScript), "public class Quotes\n{\n    string s = \"unterminated;\n}\n", new UTF8Encoding(false));
            JObject brokenQuotes = TestHost.Invoke("validate_script", new JObject { ["path"] = BrokenScript });
            Assert.IsFalse(TestHost.Data(brokenQuotes).Value<bool>("valid"));
        }
    }
}
