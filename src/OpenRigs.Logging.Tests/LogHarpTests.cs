using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Tests;

namespace OpenRigs.Logging.Tests
{
    [TestClass]
    public class LogHarpTests : LoggingTestBase
    {
        protected override string WorkflowFileName => "LogHarpTest.bonsai";

        [DataTestMethod]
        [DataRow(true, DisplayName = "Session date time appended to session folder")]
        [DataRow(false, DisplayName = "Session folder named by session ID only")]
        public void LogHarpDevice_SimulatedBehavior_WritesExpectedDirectoryStructure(bool addSessionDateTime)
        {
            const string LogName = "SimulatedBehavior";
            var result = RunWorkflow(LogName, count: 3, addSessionDateTime);
            var logFiles = FindLogFiles("*.bin", result);

            // Every register of the device shares a single folder named after the device.
            var deviceFolders = logFiles
                .Select(Path.GetDirectoryName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.AreEqual(
                1,
                deviceFolders.Length,
                $"Expected every register log to share one device folder, but found " +
                $"{deviceFolders.Length}: {string.Join(", ", deviceFolders)}.{result.Describe()}");

            var segments = AssertSessionFolders(
                deviceFolders[0], result, addSessionDateTime, out var folderSessionDateTime);
            Assert.AreEqual(
                1,
                segments.Length,
                $"Expected the device folder to sit directly below the session folder, but found " +
                $"'{string.Join(Path.DirectorySeparatorChar.ToString(), segments)}'.{result.Describe()}");

            Assert.AreEqual(
                LogName,
                segments[0],
                $"Expected the device folder to be named after LogName.{result.Describe()}");

            // Each register still gets its own file, distinguished by the register address.
            foreach (var logFile in logFiles)
            {
                var address = GetRegisterAddress(logFile, LogName, result);
                Assert.IsTrue(
                    BehaviorDeviceSimulator.Registers.Any(register => register.Address == address),
                    $"Address {address} in '{Path.GetFileName(logFile)}' is not a register of the " +
                    $"simulated device.{result.Describe()}");
            }

            var fileNames = logFiles.Select(logFile => AssertRegisterLogFileName(logFile, LogName, result)).ToArray();
            CollectionAssert.AllItemsAreUnique(
                fileNames.Select(fileName => fileName.Channel.Value).ToArray(),
                $"Expected one log file per register address.{result.Describe()}");

            Assert.AreEqual(
                1,
                fileNames.Select(fileName => fileName.SessionDateTimeText).Distinct().Count(),
                $"Expected every register log to carry the same session date time.{result.Describe()}");

            if (addSessionDateTime)
            {
                Assert.AreEqual(
                    folderSessionDateTime,
                    fileNames[0].SessionDateTimeText,
                    $"Expected the session folder and the file names to carry the same session date time." +
                    result.Describe());
            }
        }

        [TestMethod]
        public void LogHarpDevice_DeviceMetadata_WritesDeviceNamedYmlAlongsideRegisterLogs()
        {
            const string LogName = "SimulatedBehavior";

            // Multi-line YAML, so the check also covers line breaks surviving the round trip from the
            // DeviceMetadata property to the file.
            const string DeviceMetadata =
                "device: Behavior\n" +
                "whoAmI: 1216\n" +
                "registers:\n" +
                "  DigitalInputState: 32\n";

            var result = RunWorkflow(LogName, count: 3, deviceMetadata: DeviceMetadata);
            var logFiles = FindLogFiles("*.bin", result);
            var deviceFolder = Path.GetDirectoryName(logFiles[0]);

            // Multi-channel devices describe their channels in <Device>/<Device>.yml (spec section 5).
            var metadataFileName = LogName + ".yml";
            var metadataFile = Path.Combine(deviceFolder, metadataFileName);
            Assert.IsTrue(
                File.Exists(metadataFile),
                $"Expected LogHarpDevice to write '{metadataFileName}' in the device folder " +
                $"'{deviceFolder}', next to the register logs.{result.Describe()}");

            var metadataFiles = Directory.GetFiles(LogRoot, "*.yml", SearchOption.AllDirectories);
            Assert.AreEqual(
                1,
                metadataFiles.Length,
                $"Expected exactly one metadata file under '{LogRoot}', but found " +
                $"{string.Join(", ", metadataFiles)}.{result.Describe()}");

            Assert.AreEqual(
                DeviceMetadata,
                File.ReadAllText(metadataFile),
                $"Expected '{metadataFileName}' to contain exactly the text of the DeviceMetadata property." +
                result.Describe());
        }

        [DataTestMethod]
        [DataRow("TestData", 1)]
        [DataRow("SimulatedBehavior", 3)]
        [DataRow("SimulatedBehavior", 20)]
        [DataRow("TestData", 100)]
        public void LogHarpDevice_SimulatedBehavior_WritesRequestedSampleCountAcrossRegisters(
            string logName,
            int count)
        {
            var result = RunWorkflow(logName, count);
            var logFiles = FindLogFiles("*.bin", result);

            // Each register is logged to its own file, so the requested Count is spread across the
            // per-register logs rather than landing in any single one.
            var samplesPerRegister = logFiles.ToDictionary(
                logFile => GetRegisterAddress(logFile, logName, result),
                HarpBinaryLog.CountMessages);
            var totalSamples = samplesPerRegister.Values.Sum();

            var breakdown = string.Join(
                ", ",
                samplesPerRegister.OrderBy(entry => entry.Key).Select(entry => $"{entry.Key}={entry.Value}"));
            Assert.AreEqual(
                count,
                totalSamples,
                $"Expected the samples across all register logs to add up to the requested Count. " +
                $"Found {logFiles.Length} logs: {breakdown}.{result.Describe()}");
        }

        static LogFileName AssertRegisterLogFileName(string logFile, string logName, BonsaiWorkflowResult result)
        {
            // Harp devices are multi-channel: each register is logged to
            // <LogName>_<address>_<SessionDateTime>_<ChunkID>.bin, chunked at the default size.
            return AssertLogFileName(logFile, logName, "bin", chunked: true, result, hasChannel: true);
        }

        static int GetRegisterAddress(string logFile, string logName, BonsaiWorkflowResult result)
        {
            return AssertRegisterLogFileName(logFile, logName, result).Channel.Value;
        }

        BonsaiWorkflowResult RunWorkflow(
            string logName,
            int count,
            bool? addSessionDateTime = null,
            string deviceMetadata = null)
        {
            var properties = new Dictionary<string, string>
            {
                { "LogName", logName },
                { "Count", count.ToString(CultureInfo.InvariantCulture) }
            };

            // Passed explicitly when it matters, so the test does not depend on the default saved
            // in the test workflow.
            if (addSessionDateTime.HasValue)
            {
                properties.Add("AddSessionDateTime", addSessionDateTime.Value ? "true" : "false");
            }

            if (deviceMetadata != null)
            {
                properties.Add("DeviceMetadata", deviceMetadata);
            }

            return RunWorkflow(properties);
        }
    }
}
