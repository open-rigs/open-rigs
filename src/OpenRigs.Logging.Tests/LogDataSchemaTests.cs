using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenRigs.Tests;

namespace OpenRigs.Logging.Tests
{
    [TestClass]
    public class LogDataSchemaTests : LoggingTestBase
    {
        // Double quotes do not survive being passed to the workflow as a -p argument, so the JSON
        // avoids string literals (and with them object keys) while still covering each value kind.
        const string MinimalJson = "[1,2.5,true,null,[],[0]]";

        protected override string WorkflowFileName => "LogDataSchemaTest.bonsai";

        [DataTestMethod]
        [DataRow("Schema")]
        [DataRow("TestSchema")]
        public void LogDataSchema_MinimalJson_WritesJsonToNamedLog(string logName)
        {
            var result = RunWorkflow(logName, MinimalJson);
            var logFile = GetSingleLogFile("*.json", result);

            var logFileName = Path.GetFileName(logFile);
            Assert.IsTrue(
                logFileName.StartsWith(logName, StringComparison.Ordinal),
                $"Expected the log file name '{logFileName}' to be prefixed with the requested " +
                $"Name '{logName}'.{result.Describe()}");

            // The writer reformats its input, so the log is compared by structure rather than text.
            var contents = File.ReadAllText(logFile);
            JToken logged;
            try
            {
                logged = JToken.Parse(contents);
            }
            catch (JsonReaderException ex)
            {
                Assert.Fail($"Expected '{logFile}' to hold valid JSON but found '{contents}' ({ex.Message})." +
                    result.Describe());
                return;
            }

            var expected = JToken.Parse(MinimalJson);
            Assert.IsTrue(
                JToken.DeepEquals(expected, logged),
                $"Expected '{logFile}' to hold the JSON written in, '{expected.ToString(Formatting.None)}', " +
                $"but found '{logged.ToString(Formatting.None)}'.{result.Describe()}");
        }

        [DataTestMethod]
        [DataRow(true, DisplayName = "Session date time appended to session folder")]
        [DataRow(false, DisplayName = "Session folder named by session ID only")]
        public void LogDataSchema_MinimalJson_WritesExpectedDirectoryStructure(bool addSessionDateTime)
        {
            const string LogName = "Schema";
            var result = RunWorkflow(LogName, MinimalJson, addSessionDateTime);
            var logFile = GetSingleLogFile("*.json", result);

            var segments = AssertSessionFolders(logFile, result, addSessionDateTime, out var folderSessionDateTime);
            Assert.AreEqual(
                2,
                segments.Length,
                $"Expected the log to sit one folder below the session folder, but found " +
                $"'{string.Join(Path.DirectorySeparatorChar.ToString(), segments)}'.{result.Describe()}");

            Assert.AreEqual(
                LogName,
                segments[0],
                $"Expected the log subfolder to be named after Name.{result.Describe()}");

            // Settings are written once per session, so the file name never carries a chunk index.
            var fileName = AssertLogFileName(logFile, LogName, "json", chunked: false, result);
            if (addSessionDateTime)
            {
                Assert.AreEqual(
                    folderSessionDateTime,
                    fileName.SessionDateTimeText,
                    $"Expected the session folder and the file name to carry the same session date time." +
                    result.Describe());
            }
        }

        BonsaiWorkflowResult RunWorkflow(string logName, string json, bool? addSessionDateTime = null)
        {
            var properties = new Dictionary<string, string>
            {
                { "LogName", logName },
                { "Json", json }
            };

            // Passed explicitly when it matters, so the test does not depend on the default saved
            // in the test workflow.
            if (addSessionDateTime.HasValue)
            {
                properties.Add("AddSessionDateTime", addSessionDateTime.Value ? "true" : "false");
            }

            return RunWorkflow(properties);
        }
    }
}
