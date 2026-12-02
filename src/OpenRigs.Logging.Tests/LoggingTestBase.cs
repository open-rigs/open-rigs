using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Tests;

namespace OpenRigs.Logging.Tests
{
    /// <summary>
    /// Shared scaffolding for tests which run a logging workflow headlessly and inspect what it wrote.
    /// </summary>
    public abstract class LoggingTestBase
    {
        protected const string SubjectId = "TestSubject";
        protected const string SessionId = "001";

        /// <summary>
        /// Matches a session date time as written by FormatDate: local time with a 4-digit UTC offset,
        /// for example 2026-09-10T130000+0100.
        /// </summary>
        protected const string SessionDateTimePattern =
            @"(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})T(?<hour>\d{2})(?<minute>\d{2})(?<second>\d{2})" +
            @"(?<sign>[+-])(?<offsetHours>\d{2})(?<offsetMinutes>\d{2})";

        /// <summary>
        /// Matches a chunk index: a non-negative integer without leading zeros.
        /// </summary>
        const string ChunkIdPattern = @"(?<chunk>0|[1-9]\d*)";

        /// <summary>
        /// File name of the workflow under test, relative to the test output directory.
        /// </summary>
        protected abstract string WorkflowFileName { get; }

        /// <summary>
        /// A directory unique to the current test, holding the log root and any input fixtures.
        /// </summary>
        protected string TestDirectory { get; private set; }

        /// <summary>
        /// The root folder the workflow logs into. Nothing but logs is ever written here, so any
        /// file found below it can be attributed to the workflow.
        /// </summary>
        protected string LogRoot { get; private set; }

        [TestInitialize]
        public void InitializeTestDirectory()
        {
            // Log outside the repository so that a failed run never leaves files in the working tree.
            TestDirectory = Path.Combine(Path.GetTempPath(), "OpenRigs.Logging.Tests", Guid.NewGuid().ToString("N"));
            LogRoot = Path.Combine(TestDirectory, "logs");
            Directory.CreateDirectory(LogRoot);
        }

        [TestCleanup]
        public void CleanupTestDirectory()
        {
            if (TestDirectory == null || !Directory.Exists(TestDirectory))
            {
                return;
            }

            try
            {
                Directory.Delete(TestDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Leaving a stray temp directory behind should not fail the run.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// Runs the workflow under test against the log root, with the subject and session every
        /// logging workflow takes, plus any properties specific to the test.
        /// </summary>
        protected BonsaiWorkflowResult RunWorkflow(IEnumerable<KeyValuePair<string, string>> properties)
        {
            var allProperties = new Dictionary<string, string>
            {
                { "SubjectId", SubjectId },
                { "SessionId", SessionId },
                { "Path", LogRoot }
            };

            foreach (var property in properties)
            {
                allProperties.Add(property.Key, property.Value);
            }

            return BonsaiWorkflowRunner.Run(WorkflowFileName, allProperties);
        }

        /// <summary>
        /// Finds every log matching the pattern below the log root, requiring at least one. Log file
        /// names embed a timestamp, so they are searched for rather than reconstructed.
        /// </summary>
        protected string[] FindLogFiles(string searchPattern, BonsaiWorkflowResult result)
        {
            var logFiles = Directory.GetFiles(LogRoot, searchPattern, SearchOption.AllDirectories);
            Assert.AreNotEqual(
                0,
                logFiles.Length,
                $"Expected the workflow to write at least one '{searchPattern}' log file under '{LogRoot}'." +
                result.Describe());
            return logFiles;
        }

        /// <summary>
        /// Finds the one log matching the pattern below the log root.
        /// </summary>
        protected string GetSingleLogFile(string searchPattern, BonsaiWorkflowResult result)
        {
            var logFiles = Directory.GetFiles(LogRoot, searchPattern, SearchOption.AllDirectories);
            Assert.AreEqual(
                1,
                logFiles.Length,
                $"Expected the workflow to write exactly one '{searchPattern}' log file under '{LogRoot}'." +
                result.Describe());
            return logFiles[0];
        }

        /// <summary>
        /// Checks that a path sits below the subject and session folders laid out by LogController,
        /// and returns the segments of the path below the session folder.
        /// </summary>
        /// <param name="sessionDateTimeInFolder">
        /// Whether LogController was asked to append the session date time to the session folder
        /// (AddSessionDateTime), which it does by default.
        /// </param>
        protected string[] AssertSessionFolders(
            string path,
            BonsaiWorkflowResult result,
            bool sessionDateTimeInFolder = true)
        {
            return AssertSessionFolders(path, result, sessionDateTimeInFolder, out _);
        }

        /// <summary>
        /// Checks that a path sits below the subject and session folders laid out by LogController,
        /// and returns the segments of the path below the session folder, along with the session
        /// date time text appended to the session folder, or null if there is none.
        /// </summary>
        protected string[] AssertSessionFolders(
            string path,
            BonsaiWorkflowResult result,
            bool sessionDateTimeInFolder,
            out string folderSessionDateTime)
        {
            var relativePath = path.Substring(LogRoot.Length).TrimStart(Path.DirectorySeparatorChar);
            var segments = relativePath.Split(Path.DirectorySeparatorChar);
            Assert.IsTrue(
                segments.Length > 2,
                $"Expected '{relativePath}' to sit below the subject and session folders.{result.Describe()}");

            Assert.AreEqual(
                $"sub-{SubjectId}",
                segments[0],
                $"Expected the subject folder to be named sub-<subject>.{result.Describe()}");

            // LogController lays out the session folder as ses-<session>, optionally followed by
            // _<SessionDateTime> when AddSessionDateTime is set.
            var sessionFolder = segments[1];
            if (sessionDateTimeInFolder)
            {
                var sessionMatch = Regex.Match(
                    sessionFolder,
                    $@"^ses-{Regex.Escape(SessionId)}_(?<datetime>{SessionDateTimePattern})$");
                Assert.IsTrue(
                    sessionMatch.Success,
                    $"Expected the session folder to match ses-{SessionId}_<SessionDateTime> but found " +
                    $"'{sessionFolder}'.{result.Describe()}");

                AssertSessionDateTime(sessionMatch, sessionFolder, result);
                folderSessionDateTime = sessionMatch.Groups["datetime"].Value;
            }
            else
            {
                Assert.AreEqual(
                    $"ses-{SessionId}",
                    sessionFolder,
                    $"Expected the session folder to be named ses-<session> with no session date time." +
                    result.Describe());
                folderSessionDateTime = null;
            }

            return segments.Skip(2).ToArray();
        }

        /// <summary>
        /// Checks that a log file name follows
        /// <c>&lt;Device&gt;_[&lt;Channel&gt;]_&lt;SessionDateTime&gt;_[&lt;ChunkID&gt;].&lt;extension&gt;</c>
        /// and returns its parts.
        /// </summary>
        /// <param name="chunked">
        /// Whether the logger was chunking (ChunkSize greater than 0), in which case the name must end
        /// with a chunk index; otherwise the chunk index must be absent.
        /// </param>
        /// <param name="hasChannel">
        /// Whether the log belongs to a multi-channel device, in which case an integer channel must
        /// follow the device name; otherwise the channel must be absent.
        /// </param>
        protected static LogFileName AssertLogFileName(
            string path,
            string device,
            string extension,
            bool chunked,
            BonsaiWorkflowResult result,
            bool hasChannel = false)
        {
            var fileName = Path.GetFileName(path);
            var channelPart = hasChannel ? @"_(?<channel>\d+)" : string.Empty;
            var chunkPart = chunked ? $"_{ChunkIdPattern}" : string.Empty;
            var match = Regex.Match(
                fileName,
                $@"^{Regex.Escape(device)}{channelPart}_(?<datetime>{SessionDateTimePattern}){chunkPart}" +
                $@"\.{Regex.Escape(extension)}$");
            var expectedForm =
                device +
                (hasChannel ? "_<Channel>" : string.Empty) +
                "_<SessionDateTime>" +
                (chunked ? "_<ChunkID>" : string.Empty) +
                "." + extension;
            Assert.IsTrue(
                match.Success,
                $"Expected the log file name to match {expectedForm} but found '{fileName}'.{result.Describe()}");

            return new LogFileName(
                hasChannel ? int.Parse(match.Groups["channel"].Value, CultureInfo.InvariantCulture) : (int?)null,
                match.Groups["datetime"].Value,
                AssertSessionDateTime(match, fileName, result),
                chunked ? int.Parse(match.Groups["chunk"].Value, CultureInfo.InvariantCulture) : (int?)null);
        }

        /// <summary>
        /// Converts a match of <see cref="SessionDateTimePattern"/> into a date time, checking that it is
        /// a valid local time close to the time of the run.
        /// </summary>
        static DateTimeOffset AssertSessionDateTime(Match match, string source, BonsaiWorkflowResult result)
        {
            int Group(string name) => int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture);

            DateTimeOffset sessionDateTime;
            try
            {
                var offset = new TimeSpan(Group("offsetHours"), Group("offsetMinutes"), 0);
                if (match.Groups["sign"].Value == "-")
                {
                    offset = offset.Negate();
                }

                sessionDateTime = new DateTimeOffset(
                    Group("year"), Group("month"), Group("day"),
                    Group("hour"), Group("minute"), Group("second"),
                    offset);
            }
            catch (ArgumentException ex)
            {
                Assert.Fail($"Could not parse the session date time in '{source}': {ex.Message}{result.Describe()}");
                throw;
            }

            // The session date time is local time, so its offset must be the local offset at that time.
            var localOffset = TimeZoneInfo.Local.GetUtcOffset(sessionDateTime.UtcDateTime);
            Assert.AreEqual(
                localOffset,
                sessionDateTime.Offset,
                $"Expected the session date time in '{source}' to carry the local UTC offset.{result.Describe()}");

            // Guards against picking up a fixed epoch rather than the run time.
            var age = DateTimeOffset.Now - sessionDateTime;
            Assert.IsTrue(
                age > TimeSpan.FromMinutes(-10) && age < TimeSpan.FromMinutes(10),
                $"Expected the session date time '{sessionDateTime:O}' in '{source}' to be close to the time " +
                $"of the run ({DateTimeOffset.Now:O}).{result.Describe()}");

            return sessionDateTime;
        }

        /// <summary>
        /// Reads a CSV log, checking its header and that it holds the expected number of rows of the
        /// same width, and returns the columns of each row below the header.
        /// </summary>
        protected static string[][] ReadCsvLog(
            string fileName,
            string[] expectedHeader,
            int expectedRows,
            BonsaiWorkflowResult result)
        {
            var rows = ReadCsvLog(fileName, expectedHeader, result);
            Assert.AreEqual(
                expectedRows,
                rows.Length,
                $"Expected a single header row followed by {expectedRows} rows in '{fileName}'." +
                result.Describe());
            return rows;
        }

        /// <summary>
        /// Reads a CSV log with any number of rows, checking its header and that every row has the
        /// same width, and returns the columns of each row below the header.
        /// </summary>
        protected static string[][] ReadCsvLog(
            string fileName,
            string[] expectedHeader,
            BonsaiWorkflowResult result)
        {
            var lines = File.ReadAllLines(fileName);
            Assert.IsTrue(lines.Length > 0, $"Expected a header row in '{fileName}'.{result.Describe()}");

            CollectionAssert.AreEqual(
                expectedHeader,
                lines[0].Split(','),
                $"Unexpected header row in '{fileName}'.{result.Describe()}");

            var rows = new string[lines.Length - 1][];
            for (var row = 0; row < rows.Length; row++)
            {
                var line = lines[row + 1];
                rows[row] = line.Split(',');
                Assert.AreEqual(
                    expectedHeader.Length,
                    rows[row].Length,
                    $"Unexpected column count in row {row} ('{line}') of '{fileName}'.{result.Describe()}");
            }

            return rows;
        }

        protected static double ParseDoubleColumn(
            string[] columns,
            int column,
            string[] header,
            int row,
            BonsaiWorkflowResult result)
        {
            Assert.IsTrue(
                double.TryParse(columns[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var value),
                $"Expected '{header[column]}' in row {row} to be a number but found " +
                $"'{columns[column]}'.{result.Describe()}");
            return value;
        }

        protected static int ParseIntegerColumn(
            string[] columns,
            int column,
            string[] header,
            int row,
            BonsaiWorkflowResult result)
        {
            Assert.IsTrue(
                int.TryParse(columns[column], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value),
                $"Expected '{header[column]}' in row {row} to be an integer but found " +
                $"'{columns[column]}'.{result.Describe()}");
            return value;
        }

        /// <summary>
        /// The parts of a log file name.
        /// </summary>
        protected sealed class LogFileName
        {
            public LogFileName(int? channel, string sessionDateTimeText, DateTimeOffset sessionDateTime, int? chunkId)
            {
                Channel = channel;
                SessionDateTimeText = sessionDateTimeText;
                SessionDateTime = sessionDateTime;
                ChunkId = chunkId;
            }

            /// <summary>The channel of a multi-channel device, or null for a single-stream device.</summary>
            public int? Channel { get; }

            /// <summary>The session date time exactly as written in the file name.</summary>
            public string SessionDateTimeText { get; }

            /// <summary>The parsed session date time.</summary>
            public DateTimeOffset SessionDateTime { get; }

            /// <summary>The chunk index, or null if the file is not chunked.</summary>
            public int? ChunkId { get; }
        }
    }
}
