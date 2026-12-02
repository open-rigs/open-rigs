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
    public class LogDataTests : LoggingTestBase
    {
        static readonly string[] ExpectedHeader = { "Seconds", "Value.X", "Value.Y", "Value.Z" };

        // The test workflow emits one sample every 10 ms with timestamps 0.01 s apart. A 28 ms chunk
        // spreads a few samples over each chunk, and keeps every chunk boundary at least 2 ms away
        // from a sample timestamp, so floating-point noise cannot move a sample across a boundary.
        // The size is a whole number of milliseconds because TimeSpan.FromHours rounds to them.
        const double ShortChunkSeconds = 0.028;

        protected override string WorkflowFileName => "LogDataTest.bonsai";

        [DataTestMethod]
        [DataRow("Point3Data", 3)]
        [DataRow("TestData", 5)]
        public void LogData_TimestampedPoint3d_WritesRequestedSamplesToNamedLog(string logName, int count)
        {
            var result = RunWorkflow(logName, count);
            var logFile = GetSingleLogFile("*.csv", result);

            var logFileName = Path.GetFileName(logFile);
            Assert.IsTrue(
                logFileName.StartsWith(logName, StringComparison.Ordinal),
                $"Expected the log file name '{logFileName}' to be prefixed with the requested " +
                $"LogName '{logName}'.{result.Describe()}");

            var rows = ReadCsvLog(logFile, ExpectedHeader, count, result);
            for (var sample = 0; sample < count; sample++)
            {
                var columns = rows[sample];
                ParseDoubleColumn(columns, 0, ExpectedHeader, sample, result);

                // The workflow maps the element index onto all three axes of the logged point.
                for (var axis = 1; axis < ExpectedHeader.Length; axis++)
                {
                    Assert.AreEqual(
                        sample,
                        ParseIntegerColumn(columns, axis, ExpectedHeader, sample, result),
                        $"Unexpected '{ExpectedHeader[axis]}' in sample {sample}.{result.Describe()}");
                }
            }
        }

        [DataTestMethod]
        [DataRow(true, DisplayName = "Session date time appended to session folder")]
        [DataRow(false, DisplayName = "Session folder named by session ID only")]
        public void LogData_TimestampedPoint3d_WritesExpectedDirectoryStructure(bool addSessionDateTime)
        {
            const string LogName = "Point3Data";
            var result = RunWorkflow(LogName, count: 3, addSessionDateTime: addSessionDateTime);
            var logFile = GetSingleLogFile("*.csv", result);

            var segments = AssertSessionFolders(logFile, result, addSessionDateTime, out var folderSessionDateTime);
            Assert.AreEqual(
                2,
                segments.Length,
                $"Expected the log to sit one folder below the session folder, but found " +
                $"'{string.Join(Path.DirectorySeparatorChar.ToString(), segments)}'.{result.Describe()}");

            Assert.AreEqual(
                LogName,
                segments[0],
                $"Expected the log subfolder to be named after LogName.{result.Describe()}");

            // The default chunk size spans the whole run, so everything lands in the first chunk.
            var fileName = AssertLogFileName(logFile, LogName, "csv", chunked: true, result);
            Assert.AreEqual(
                0,
                fileName.ChunkId,
                $"Expected a single chunk with index 0.{result.Describe()}");

            if (addSessionDateTime)
            {
                Assert.AreEqual(
                    folderSessionDateTime,
                    fileName.SessionDateTimeText,
                    $"Expected the session folder and the file name to carry the same session date time." +
                    result.Describe());
            }
        }

        [TestMethod]
        public void LogData_ChunkSizeZero_WritesSingleFileWithoutChunkId()
        {
            const string LogName = "Point3Data";
            const int Count = 10;
            var result = RunWorkflow(LogName, Count, chunkSize: "0");
            var logFile = GetSingleLogFile("*.csv", result);

            var segments = AssertSessionFolders(logFile, result);
            Assert.AreEqual(
                LogName,
                segments[0],
                $"Expected the log subfolder to be named after LogName.{result.Describe()}");

            AssertLogFileName(logFile, LogName, "csv", chunked: false, result);
            ReadCsvLog(logFile, ExpectedHeader, Count, result);
        }

        [TestMethod]
        public void LogData_ShortChunkSize_SplitsSamplesIntoChunksOnTimestampGrid()
        {
            const string LogName = "Point3Data";
            const int Count = 10;
            var chunkHours = ShortChunkSeconds / 3600;
            var result = RunWorkflow(LogName, Count, chunkSize: chunkHours.ToString("R", CultureInfo.InvariantCulture));
            var logFiles = FindLogFiles("*.csv", result);

            var chunks = logFiles
                .Select(file => new
                {
                    File = file,
                    Name = AssertLogFileName(file, LogName, "csv", chunked: true, result),
                    Seconds = ReadCsvLog(file, ExpectedHeader, result)
                        .Select((columns, row) => ParseDoubleColumn(columns, 0, ExpectedHeader, row, result))
                        .ToArray()
                })
                .OrderBy(chunk => chunk.Name.ChunkId)
                .ToArray();

            Assert.IsTrue(
                chunks.Length > 1,
                $"Expected the samples to be split over more than one chunk, but found " +
                $"{chunks.Length}.{result.Describe()}");

            Assert.AreEqual(
                1,
                chunks.Select(chunk => chunk.Name.SessionDateTimeText).Distinct().Count(),
                $"Expected every chunk to carry the same session date time.{result.Describe()}");

            // Samples arrive every 10 ms and chunks last longer than that, so no chunk is skipped.
            CollectionAssert.AreEqual(
                Enumerable.Range(0, chunks.Length).ToArray(),
                chunks.Select(chunk => chunk.Name.ChunkId.Value).ToArray(),
                $"Expected chunk indices to start at 0 and increase by one per chunk.{result.Describe()}");

            Assert.AreEqual(
                Count,
                chunks.Sum(chunk => chunk.Seconds.Length),
                $"Expected every sample to be logged exactly once across all chunks.{result.Describe()}");

            // Chunk boundaries sit on a fixed grid of the data timestamp, and indices count from the
            // grid cell holding the first sample.
            long GridIndex(double seconds) => (long)Math.Floor(seconds / ShortChunkSeconds);
            var origin = GridIndex(chunks.SelectMany(chunk => chunk.Seconds).Min());
            foreach (var chunk in chunks)
            {
                Assert.AreNotEqual(
                    0,
                    chunk.Seconds.Length,
                    $"Expected chunk file '{Path.GetFileName(chunk.File)}' to hold at least one sample." +
                    result.Describe());

                foreach (var seconds in chunk.Seconds)
                {
                    Assert.AreEqual(
                        chunk.Name.ChunkId.Value,
                        GridIndex(seconds) - origin,
                        $"Expected the sample at {seconds.ToString("R", CultureInfo.InvariantCulture)} s to be " +
                        $"logged in chunk {GridIndex(seconds) - origin}, but found it in " +
                        $"'{Path.GetFileName(chunk.File)}'.{result.Describe()}");
                }
            }
        }

        BonsaiWorkflowResult RunWorkflow(
            string logName,
            int count,
            string chunkSize = null,
            bool? addSessionDateTime = null)
        {
            var properties = new Dictionary<string, string>
            {
                { "LogName", logName },
                { "Count", count.ToString(CultureInfo.InvariantCulture) }
            };

            if (chunkSize != null)
            {
                properties.Add("ChunkSize", chunkSize);
            }

            if (addSessionDateTime.HasValue)
            {
                properties.Add("AddSessionDateTime", addSessionDateTime.Value ? "true" : "false");
            }

            return RunWorkflow(properties);
        }
    }
}
