using Bonsai;
using Bonsai.Harp;
using System;
using System.ComponentModel;
using System.Reactive.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace OpenRigs.Core
{
    [Combinator]
    [Description("Groups a time-series into chunks of fixed duration, aligned to a grid on the data timestamp. " +
                 "Each chunk is keyed by an integer index starting at 0. If ChunkSize is 0, all data goes " +
                 "into a single group with a null key.")]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    public class GroupByTime
    {
        [Description("The size of each chunk, in hours. Fractional values give sub-hour chunks, e.g. 0.5 for " +
                     "chunks on the half hour. A value of 0 disables chunking.")]
        public double ChunkSize { get; set; } = 1;

        [XmlIgnore]
        [Description("How long after the end of a chunk the group closes, measured on the heartbeat clock.")]
        public TimeSpan? ClosingDuration { get; set; }

        [Browsable(false)]
        [XmlElement(nameof(ClosingDuration))]
        public string ClosingDurationXml
        {
            get => ClosingDuration.HasValue ? XmlConvert.ToString(ClosingDuration.Value) : null;
            set => ClosingDuration = string.IsNullOrEmpty(value) ? null : XmlConvert.ToTimeSpan(value);
        }

        IObservable<IGroupedObservable<int?, TElement>> GroupByChunk<TSource, TElement>(
            IObservable<TSource> source,
            Func<TSource, double> secondsSelector,
            Func<TSource, TElement> elementSelector,
            IObservable<HarpMessage> heartbeats = null)
        {
            return Observable.Defer(() =>
            {
                var chunkSize = ChunkSize;
                if (chunkSize < 0 || double.IsNaN(chunkSize))
                {
                    throw new InvalidOperationException("The chunk size must be zero or a positive number of hours.");
                }

                // No-chunk mode: a single group for the whole stream, opened lazily on the first element.
                if (chunkSize == 0)
                {
                    return source.GroupBy(_ => (int?)null, elementSelector);
                }

                var chunkSeconds = TimeSpan.FromHours(chunkSize).TotalSeconds;
                var closingSeconds = (ClosingDuration ?? TimeSpan.Zero).TotalSeconds;

                // Absolute position on the grid of the first chunk seen by this subscription.
                // Chunk indices are relative to it, so the first chunk is always 0.
                long? origin = null;

                int? GetKey(TSource value)
                {
                    var gridIndex = (long)Math.Floor(secondsSelector(value) / chunkSeconds);
                    origin ??= gridIndex;
                    return checked((int)(gridIndex - origin.Value));
                }

                if (heartbeats is null)
                {
                    return source.GroupBy(GetKey, elementSelector);
                }

                return source.GroupByUntil(
                    GetKey,
                    elementSelector,
                    chunk => heartbeats.FirstOrDefaultAsync(beat =>
                    {
                        var chunkEnd = (origin.Value + chunk.Key.Value + 1) * chunkSeconds;
                        return beat.GetTimestamp() - chunkEnd > closingSeconds;
                    }));
            });
        }

        public IObservable<IGroupedObservable<int?, Timestamped<TSource>>> Process<TSource>(
            IObservable<Timestamped<TSource>> source)
        {
            return GroupByChunk(source, value => value.Seconds, value => value);
        }

        public IObservable<IGroupedObservable<int?, HarpMessage>> Process(IObservable<HarpMessage> source)
        {
            return GroupByChunk(source, value => value.GetTimestamp(), value => value);
        }

        public IObservable<IGroupedObservable<int?, Timestamped<TSource>>> Process<TSource>(
            IObservable<Tuple<TSource, double>> source)
        {
            return GroupByChunk(source, value => value.Item2, value => Timestamped.Create(value.Item1, value.Item2));
        }

        public IObservable<IGroupedObservable<int?, Timestamped<TSource>>> Process<TSource>(
            IObservable<Timestamped<TSource>> source,
            IObservable<HarpMessage> heartbeats)
        {
            return GroupByChunk(source, value => value.Seconds, value => value, heartbeats);
        }

        public IObservable<IGroupedObservable<int?, HarpMessage>> Process(
            IObservable<HarpMessage> source,
            IObservable<HarpMessage> heartbeats)
        {
            return GroupByChunk(source, value => value.GetTimestamp(), value => value, heartbeats);
        }

        public IObservable<IGroupedObservable<int?, Timestamped<TSource>>> Process<TSource>(
            IObservable<Tuple<TSource, double>> source,
            IObservable<HarpMessage> heartbeats)
        {
            return GroupByChunk(
                source, value => value.Item2, value => Timestamped.Create(value.Item1, value.Item2), heartbeats);
        }
    }
}
