using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Bobcat.Generators;

internal static partial class ReviewSteps
{
    /// <summary>
    /// bobcat#972/#979: dates, times, durations and parsed literals read as the values they make. A constructor or a
    /// <c>Parse</c> whose arguments are all constants is evaluated here, in the generator, and rendered as the run time
    /// renders the value. Anything not constant (<c>new DateOnly(year, 8, 1)</c> with a parameter) is left to the
    /// object rendering it always had, so nothing is guessed at.
    /// </summary>
    private static class Moments
    {
        private static readonly HashSet<string> temporal = new(StringComparer.Ordinal)
        {
            "System.DateOnly", "System.TimeOnly", "System.DateTime", "System.DateTimeOffset", "System.TimeSpan"
        };

        /// <summary><c>new DateOnly(2026, 8, 1)</c> and its kin, or null when <paramref name="type"/> is not one or an argument is not a constant.</summary>
        public static V? Construct(string type, ImmutableArray<IArgumentOperation> arguments, Ctx ctx)
        {
            if (!temporal.Contains(type)) return null;

            var values = new Dictionary<string, V>(StringComparer.Ordinal);
            foreach (var argument in arguments)
            {
                if (argument.Parameter is null) return null;
                values[argument.Parameter.Name] = eval(argument.Value, ctx);
            }

            try
            {
                return construct(type, values);
            }
            catch (ArgumentException)
            {
                // Out of range: the run time throws too, and the reviewer sees the expression as written
                return null;
            }
        }

        private static V? construct(string type, Dictionary<string, V> a)
        {
            long n(string name) => number(a.TryGetValue(name, out var v) ? v : null) ?? 0;
            bool has(string name) => a.ContainsKey(name);
            bool all(params string[] names) => names.All(x => number(a.TryGetValue(x, out var v) ? v : null) is not null);

            // Every argument must have been read: a constant number, a kind, an offset, a date or a time
            if (a.Values.Any(x => x is not Lit { IsString: false } and not Moment)) return null;

            switch (type)
            {
                case "System.DateOnly" when all("year", "month", "day") && a.Count == 3:
                    return Moment.Date(new DateTime((int)n("year"), (int)n("month"), (int)n("day")));

                case "System.TimeOnly" when has("ticks") && a.Count == 1:
                    return Moment.Time(new TimeSpan(n("ticks")));

                case "System.TimeOnly" when all("hour", "minute"):
                    return Moment.Time(new TimeSpan(0, (int)n("hour"), (int)n("minute"), (int)n("second"), (int)n("millisecond"))
                                       + TimeSpan.FromTicks(n("microsecond") * 10));

                case "System.TimeSpan" when has("ticks") && a.Count == 1:
                    return Moment.Duration(new TimeSpan(n("ticks")));

                case "System.TimeSpan" when all("hours", "minutes", "seconds"):
                    return Moment.Duration(new TimeSpan((int)n("days"), (int)n("hours"), (int)n("minutes"), (int)n("seconds"), (int)n("milliseconds"))
                                           + TimeSpan.FromTicks(n("microseconds") * 10));

                case "System.DateTime":
                {
                    var kind = a.TryGetValue("kind", out var k) && k is Lit kindName
                        ? kindName.Text switch { "Utc" => DateTimeKind.Utc, "Local" => DateTimeKind.Local, _ => DateTimeKind.Unspecified }
                        : DateTimeKind.Unspecified;

                    if (stamp(a, n, all) is { } at) return Moment.Stamp(DateTime.SpecifyKind(at, kind));
                    return null;
                }

                case "System.DateTimeOffset":
                {
                    if (!a.TryGetValue("offset", out var o) || o is not Moment { Kind: "TimeSpan" } offset)
                    {
                        // new DateTimeOffset(dateTime): a UTC DateTime is at UTC; any other takes the machine's offset, which the review cannot know
                        return a.Count == 1 && a.TryGetValue("dateTime", out var d) && d is Moment { Kind: "DateTime" } utc && utc.At.Kind == DateTimeKind.Utc
                            ? Moment.Offsetted(utc.At, TimeSpan.Zero)
                            : null;
                    }

                    if (a.TryGetValue("dateTime", out var dt) && dt is Moment { Kind: "DateTime" } stamped) return Moment.Offsetted(stamped.At, offset.Span);
                    if (stamp(a, n, all) is { } at) return Moment.Offsetted(at, offset.Span);
                    return null;
                }
            }

            return null;
        }

        // The date and time a DateTime or DateTimeOffset constructor names: by its parts, by a DateOnly and a TimeOnly, or by its ticks
        private static DateTime? stamp(Dictionary<string, V> a, Func<string, long> n, Func<string[], bool> all)
        {
            if (all(new[] { "year", "month", "day" }))
            {
                return new DateTime((int)n("year"), (int)n("month"), (int)n("day"), (int)n("hour"), (int)n("minute"), (int)n("second"), (int)n("millisecond"))
                    .AddTicks(n("microsecond") * 10);
            }

            if (a.TryGetValue("date", out var date) && date is Moment { Kind: "DateOnly" } day)
                return a.TryGetValue("time", out var time) && time is Moment { Kind: "TimeOnly" } clock ? day.At + clock.Span : day.At;

            return a.ContainsKey("ticks") ? new DateTime(n("ticks")) : null;
        }

        private static long? number(V? value)
            => value is Lit { IsString: false } lit && decimal.TryParse(lit.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                                                    && parsed == decimal.Truncate(parsed)
                ? (long)parsed
                : null;

        private static double? real(V? value)
            => value is Lit { IsString: false } lit && double.TryParse(lit.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null;

        /// <summary>
        /// <c>X.Parse("literal")</c> and <c>ParseExact</c>, the <c>TimeSpan.From…</c> factories, <c>DateOnly.FromDateTime</c>,
        /// and <c>Add…</c> on a value already read; null when the call is none of them or an argument is not constant.
        /// </summary>
        public static V? Invoke(string container, IInvocationOperation invocation, Ctx ctx)
        {
            var method = invocation.TargetMethod;

            // decimal.Parse's container displays as the keyword: name it by metadata, System.Decimal
            if (method.ContainingType is { SpecialType: not SpecialType.None } special)
                container = special.ContainingNamespace.ToDisplayString() + "." + special.MetadataName;

            try
            {
                if (method.IsStatic && method.Name is "Parse" or "ParseExact" && invocation.Arguments.Length >= 1)
                    return parse(container, method.Name == "ParseExact", invocation, ctx);

                if (method.IsStatic && container == "System.TimeSpan" && method.Name.StartsWith("From", StringComparison.Ordinal))
                    return from(method.Name.Substring(4), invocation, ctx);

                if (method.IsStatic && container is "System.DateOnly" && method.Name == "FromDateTime" && invocation.Arguments.Length == 1
                    && eval(invocation.Arguments[0].Value, ctx) is Moment { Kind: "DateTime" } stamped)
                    return Moment.Date(stamped.At);

                if (method.IsStatic && container is "System.TimeOnly" && method.Name == "FromTimeSpan" && invocation.Arguments.Length == 1
                    && eval(invocation.Arguments[0].Value, ctx) is Moment { Kind: "TimeSpan" } length)
                    return Moment.Time(length.Span);

                if (!method.IsStatic && temporal.Contains(container) && method.Name.StartsWith("Add", StringComparison.Ordinal)
                    && invocation.Arguments.Length == 1 && eval(invocation.Instance, ctx) is Moment moment)
                    return add(moment, method.Name.Substring(3), eval(invocation.Arguments[0].Value, ctx));
            }
            catch (Exception e) when (e is FormatException or ArgumentException or OverflowException)
            {
                // A literal the run time could not parse either: shown as written
            }

            return null;
        }

        private static V? parse(string container, bool exact, IInvocationOperation invocation, Ctx ctx)
        {
            if (eval(invocation.Arguments[0].Value, ctx) is not Lit { IsString: true } literal) return null;
            var text = literal.Text;

            string? format = null;
            if (exact)
            {
                if (invocation.Arguments.Length < 2 || eval(invocation.Arguments[1].Value, ctx) is not Lit { IsString: true } given) return null;
                format = given.Text;
            }

            var invariant = CultureInfo.InvariantCulture;
            switch (container)
            {
                case "System.DateOnly":
                    return Moment.Date(format is null ? DateTime.Parse(text, invariant) : DateTime.ParseExact(text, format, invariant));

                case "System.TimeOnly":
                    return Moment.Time(format is null
                        ? TimeSpan.TryParse(text, invariant, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1) ? time : DateTime.Parse(text, invariant).TimeOfDay
                        : DateTime.ParseExact(text, format, invariant).TimeOfDay);

                case "System.TimeSpan":
                    return Moment.Duration(format is null ? TimeSpan.Parse(text, invariant) : TimeSpan.ParseExact(text, format, invariant));

                case "System.DateTime":
                    return Moment.Stamp(format is null
                        ? DateTime.Parse(text, invariant, DateTimeStyles.RoundtripKind)
                        : DateTime.ParseExact(text, format, invariant, DateTimeStyles.RoundtripKind));

                case "System.DateTimeOffset":
                {
                    // A literal with no offset takes the machine's, which the review cannot know: only one that says its
                    // own offset (Z, +02:00) is read, and a DateTime parsed from it round-trips as anything but Unspecified
                    var said = format is null
                        ? DateTime.Parse(text, invariant, DateTimeStyles.RoundtripKind)
                        : DateTime.ParseExact(text, format, invariant, DateTimeStyles.RoundtripKind);
                    if (said.Kind == DateTimeKind.Unspecified) return null;

                    var parsed = format is null ? DateTimeOffset.Parse(text, invariant) : DateTimeOffset.ParseExact(text, format, invariant);
                    return Moment.Offsetted(parsed.DateTime, parsed.Offset);
                }

                case "System.Guid":
                    return new GuidLit((format is null ? Guid.Parse(text) : Guid.ParseExact(text, format)).ToString());

                case "System.Decimal":
                    return new Lit(decimal.Parse(text, NumberStyles.Number, invariant).ToString(invariant), isString: false);

                case "System.Int32":
                case "System.Int64":
                case "System.Int16":
                    return new Lit(long.Parse(text, NumberStyles.Integer, invariant).ToString(invariant), isString: false);

                case "System.Double":
                    return new Lit(double.Parse(text, NumberStyles.Float, invariant).ToString("R", invariant), isString: false);
            }

            return null;
        }

        private static V? from(string unit, IInvocationOperation invocation, Ctx ctx)
        {
            // .NET 9's FromDays(int days, int hours = 0, …): only the first argument may be given
            if (invocation.Arguments.Length == 0 || invocation.Arguments.Skip(1).Any(x => x.ArgumentKind != ArgumentKind.DefaultValue)) return null;
            if (real(eval(invocation.Arguments[0].Value, ctx)) is not { } amount) return null;

            return unit switch
            {
                "Days" => Moment.Duration(TimeSpan.FromDays(amount)),
                "Hours" => Moment.Duration(TimeSpan.FromHours(amount)),
                "Minutes" => Moment.Duration(TimeSpan.FromMinutes(amount)),
                "Seconds" => Moment.Duration(TimeSpan.FromSeconds(amount)),
                "Milliseconds" => Moment.Duration(TimeSpan.FromMilliseconds(amount)),
                "Ticks" => Moment.Duration(TimeSpan.FromTicks((long)amount)),
                _ => null
            };
        }

        private static V? add(Moment moment, string unit, V argument)
        {
            if (moment.Kind == "TimeSpan")
                return unit == "" && argument is Moment { Kind: "TimeSpan" } other ? Moment.Duration(moment.Span + other.Span) : null;

            if (real(argument) is not { } amount)
            {
                // dto.Add(TimeSpan), dateTime.Add(TimeSpan)
                return unit == "" && argument is Moment { Kind: "TimeSpan" } span && moment.Kind is "DateTime" or "DateTimeOffset"
                    ? shifted(moment, moment.At + span.Span)
                    : null;
            }

            if (moment.Kind == "TimeOnly")
            {
                var shift = unit switch { "Hours" => TimeSpan.FromHours(amount), "Minutes" => TimeSpan.FromMinutes(amount), _ => (TimeSpan?)null };
                if (shift is null) return null;
                var ticks = (moment.Span + shift.Value).Ticks % TimeSpan.TicksPerDay;
                return Moment.Time(new TimeSpan(ticks < 0 ? ticks + TimeSpan.TicksPerDay : ticks));
            }

            DateTime? at = unit switch
            {
                "Years" => moment.At.AddYears((int)amount),
                "Months" => moment.At.AddMonths((int)amount),
                "Days" => moment.At.AddDays(amount),
                "Hours" when moment.Kind != "DateOnly" => moment.At.AddHours(amount),
                "Minutes" when moment.Kind != "DateOnly" => moment.At.AddMinutes(amount),
                "Seconds" when moment.Kind != "DateOnly" => moment.At.AddSeconds(amount),
                "Milliseconds" when moment.Kind != "DateOnly" => moment.At.AddMilliseconds(amount),
                _ => null
            };

            return at is null ? null : shifted(moment, at.Value);
        }

        private static Moment shifted(Moment moment, DateTime at)
            => moment.Kind switch
            {
                "DateOnly" => Moment.Date(at),
                "DateTimeOffset" => Moment.Offsetted(at, moment.Offset),
                _ => Moment.Stamp(at)
            };
    }
}
