using Bonsai;
using Bonsai.Harp;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;

namespace OpenRigs.Devices
{
    /// <summary>
    /// Represents an operator that compares the device clock with the host UTC clock at the
    /// first heartbeat after the reply to the clock write, and raises an error if they differ
    /// by more than the tolerance.
    /// </summary>
    /// <remarks>
    /// Host time is computed the way <see cref="SynchronizeTimestamp"/> computes the value it
    /// writes: seconds of <see cref="DateTime.UtcNow"/> since the Harp epoch of 1904-01-01.
    /// The device applies a write before it replies, so the first heartbeat after the reply
    /// carries the written time. The check runs once and completes, so an ignored clock write
    /// stops the workflow instead of leaving a whole session on power-on timestamps. If the
    /// checked heartbeat does not arrive within the heartbeat timeout of the first message from
    /// the device, the check also stops the workflow, because the clock cannot be verified.
    /// This covers a lost clock write, which gets no reply, and a device that sends no
    /// heartbeats. The time taken to open the port does not count against the timeout.
    /// </remarks>
    [Combinator]
    [Description("Compares the device clock with the host UTC clock at the first heartbeat after the reply to the clock write, and raises an error if they differ by more than the tolerance.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class VerifyClockSynchronization
    {
        /// <summary>
        /// The default maximum difference between the device and host clocks, in seconds.
        /// </summary>
        public const double DefaultTolerance = 2;

        /// <summary>
        /// The default time to wait for the checked heartbeat, in seconds.
        /// </summary>
        public const double DefaultHeartbeatTimeout = 5;

        static readonly DateTime ReferenceTime = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// Gets or sets the name of the device, used in the error message.
        /// </summary>
        [Description("The name of the device, used in the error message.")]
        public string? DeviceName { get; set; }

        /// <summary>
        /// Gets or sets the serial port of the device, used in the error message.
        /// </summary>
        [Description("The serial port of the device, used in the error message.")]
        public string? PortName { get; set; }

        /// <summary>
        /// Gets or sets the maximum difference between the device and host clocks, in seconds.
        /// </summary>
        [Description("The maximum difference between the device and host clocks, in seconds.")]
        public double Tolerance { get; set; } = DefaultTolerance;

        /// <summary>
        /// Gets or sets the time to wait for the checked heartbeat, in seconds, counted from the
        /// first message from the device.
        /// </summary>
        /// <remarks>
        /// If the heartbeat has not arrived by then, the check raises an error. The count starts
        /// once the device is communicating, so the time taken to open the port is not included.
        /// Heartbeats come once per second, so the default leaves several seconds to spare.
        /// </remarks>
        [Description("The time to wait for the checked heartbeat, in seconds, counted from the first message from the device, before raising an error.")]
        public double HeartbeatTimeout { get; set; } = DefaultHeartbeatTimeout;

        /// <summary>
        /// Waits for the reply to the clock write in the sequence of device messages, then checks
        /// the time of the next heartbeat against the host UTC clock.
        /// </summary>
        /// <param name="source">
        /// The sequence of messages from the Harp device, including the reply to the clock write.
        /// Subscribe to it before the device starts communicating.
        /// </param>
        /// <returns>
        /// A sequence containing the checked heartbeat if the clocks agree, or an error if they
        /// do not or the heartbeat does not arrive within the heartbeat timeout.
        /// </returns>
        public IObservable<HarpMessage> Process(IObservable<HarpMessage> source)
        {
            var timeout = TimeSpan.FromSeconds(HeartbeatTimeout);
            var noHeartbeat = Observable.Defer(() => Observable.Throw<HarpMessage>(
                CreateNoHeartbeatException(DescribeDevice(DeviceName, PortName), timeout.TotalSeconds)));
            return source.Publish(messages =>
            {
                // The timer starts at the first message. Timeout treats a completed timer
                // sequence as a timeout, so the sequence never completes. This keeps an empty
                // source, as when clock synchronisation is off, from raising an error.
                var firstTimeout = messages
                    .Take(1)
                    .SelectMany(_ => Observable.Timer(timeout))
                    .Concat(Observable.Never<long>());
                return messages
                    .SkipUntil(messages.Where(IsClockWriteReply))
                    .Where(IsHeartbeat)
                    .Take(1)
                    .Timeout(firstTimeout, _ => Observable.Never<long>(), noHeartbeat);
            }).Do(message =>
            {
                var deviceSeconds = TimestampSeconds.GetPayload(message);
                Verify(deviceSeconds, DateTime.UtcNow, DescribeDevice(DeviceName, PortName), Tolerance);
            });
        }

        static bool IsClockWriteReply(HarpMessage message)
        {
            return message.MessageType == MessageType.Write && message.Address == TimestampSeconds.Address;
        }

        static bool IsHeartbeat(HarpMessage message)
        {
            return message.MessageType == MessageType.Event && message.Address == TimestampSeconds.Address;
        }

        internal static string DescribeDevice(string? deviceName, string? portName)
        {
            var hasName = !string.IsNullOrEmpty(deviceName);
            var hasPort = !string.IsNullOrEmpty(portName);
            if (hasName && hasPort) return deviceName + " on " + portName;
            if (hasName) return deviceName!;
            if (hasPort) return "the device on " + portName;
            return "the device";
        }

        internal static HarpException CreateNoHeartbeatException(string device, double timeout)
        {
            return new HarpException(string.Format(
                CultureInfo.InvariantCulture,
                "Clock synchronisation failed for {0}. No heartbeat following the reply to the clock write was received within {1} s of the device starting to communicate, so the device clock could not be verified. Either the clock write was lost or the device sends no heartbeats.",
                device, timeout));
        }

        internal static void Verify(uint deviceSeconds, DateTime hostUtc, string device, double tolerance)
        {
            var hostSeconds = hostUtc.ToUniversalTime().Subtract(ReferenceTime).TotalSeconds;
            var difference = hostSeconds - deviceSeconds;
            if (Math.Abs(difference) <= tolerance) return;

            var deviceTime = ReferenceTime.AddSeconds(deviceSeconds);
            throw new HarpException(string.Format(
                CultureInfo.InvariantCulture,
                "Clock synchronisation failed for {0}. When its heartbeat arrived the device time was {1:yyyy-MM-ddTHH:mm:ss}Z and the host UTC time was {2:yyyy-MM-ddTHH:mm:ss.fff}Z, so the device clock was {3:F1} s {4} the host against a tolerance of {5} s. The clock write was lost or not applied.",
                device, deviceTime, hostUtc.ToUniversalTime(), Math.Abs(difference), difference > 0 ? "behind" : "ahead of", tolerance));
        }
    }
}
