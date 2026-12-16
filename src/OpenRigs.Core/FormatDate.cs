using Bonsai;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;

namespace OpenRigs.Core
{
    [Combinator]
    [Description("Formats a date time as a path-safe session timestamp of the form yyyy-MM-ddTHHmmss+HHMM.")]
    [WorkflowElementCategory(ElementCategory.Transform)]
    public class FormatDate
    {
        const string DateTimeFormat = "yyyy-MM-dd'T'HHmmss";

        static string Format(DateTimeOffset value)
        {
            var offset = value.Offset;
            var sign = offset < TimeSpan.Zero ? '-' : '+';
            return value.ToString(DateTimeFormat, CultureInfo.InvariantCulture)
                + sign
                + offset.Duration().ToString("hhmm", CultureInfo.InvariantCulture);
        }

        public IObservable<string> Process(IObservable<DateTimeOffset> source)
        {
            return source.Select(Format);
        }

        public IObservable<string> Process(IObservable<DateTime> source)
        {
            return source.Select(value => Format(new DateTimeOffset(value)));
        }
    }
}
