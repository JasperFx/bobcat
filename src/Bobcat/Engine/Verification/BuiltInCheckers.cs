using System.ComponentModel;
using System.Globalization;

namespace Bobcat.Engine.Verification;

/// <summary>
/// Shared formatting helpers for built-in checkers so actual/expected render consistently.
/// </summary>
internal static class CheckFormat
{
    public static string Of(object? value) => value switch
    {
        null => CellTokens.Null,

        // ISO, not the invariant culture's short date. Invariant renders a DateOnly as
        // "09/28/2026", which reads as one thing to an American and another to everyone else, and
        // disagreed with the ISO form a relative token's own note resolved to — the same value
        // printed two ways in one cell. The projected lane already formats dates with "O".
        DateTime at => at.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset at => at.ToString("O", CultureInfo.InvariantCulture),
        DateOnly on => on.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly at => at.ToString("O", CultureInfo.InvariantCulture),

        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}

/// <summary>
/// Default numeric checker shared by integral and floating-point types. Honors
/// <see cref="CheckOptions.Tolerance"/> for approximate comparisons.
/// </summary>
internal abstract class NumericChecker<T> : IValueChecker<T>
{
    protected abstract bool tryParse(string text, out double value);
    protected abstract string format(T value);
    protected abstract double toDouble(T value);

    public CheckResult Check(T actual, string expectedText, CheckOptions options)
    {
        var text = expectedText.Trim();
        var actualText = format(actual);

        if (!tryParse(text, out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid {typeof(T).Name}");

        var actualValue = toDouble(actual);
        // Echo the author's expected text (preserves scale like "9.00") rather than the
        // reduced double representation.
        var expectedDisplay = text;

        if (options.Tolerance is { } tol)
        {
            var within = Math.Abs(actualValue - expected) <= tol;
            var note = $"±{tol.ToString(CultureInfo.InvariantCulture)}";
            return within
                ? CheckResult.Match(expectedDisplay, actualText, note)
                : CheckResult.Mismatch(expectedDisplay, actualText, note);
        }

        return actualValue == expected
            ? CheckResult.Match(expectedDisplay, actualText)
            : CheckResult.Mismatch(expectedDisplay, actualText);
    }
}

internal sealed class Int32Checker : NumericChecker<int>
{
    protected override bool tryParse(string text, out double value)
    {
        var ok = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i);
        value = i;
        return ok;
    }

    protected override string format(int value) => value.ToString(CultureInfo.InvariantCulture);
    protected override double toDouble(int value) => value;
}

internal sealed class Int64Checker : NumericChecker<long>
{
    protected override bool tryParse(string text, out double value)
    {
        var ok = long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l);
        value = l;
        return ok;
    }

    protected override string format(long value) => value.ToString(CultureInfo.InvariantCulture);
    protected override double toDouble(long value) => value;
}

internal sealed class DoubleChecker : NumericChecker<double>
{
    protected override bool tryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    protected override string format(double value) => value.ToString(CultureInfo.InvariantCulture);
    protected override double toDouble(double value) => value;
}

internal sealed class SingleChecker : NumericChecker<float>
{
    protected override bool tryParse(string text, out double value)
    {
        var ok = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f);
        value = f;
        return ok;
    }

    protected override string format(float value) => value.ToString(CultureInfo.InvariantCulture);
    protected override double toDouble(float value) => value;
}

internal sealed class DecimalChecker : NumericChecker<decimal>
{
    protected override bool tryParse(string text, out double value)
    {
        var ok = decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d);
        value = ok ? (double)d : 0d;
        return ok;
    }

    protected override string format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    protected override double toDouble(decimal value) => (double)value;
}

internal sealed class BoolChecker : IValueChecker<bool>
{
    public CheckResult Check(bool actual, string expectedText, CheckOptions options)
    {
        var actualText = actual ? "true" : "false";
        var text = expectedText.Trim().ToLowerInvariant();

        bool? expected = text switch
        {
            "true" or "yes" or "1" => true,
            "false" or "no" or "0" => false,
            _ => null
        };

        if (expected is null)
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid bool");

        var expectedText2 = expected.Value ? "true" : "false";
        return expected.Value == actual
            ? CheckResult.Match(expectedText2, actualText)
            : CheckResult.Mismatch(expectedText2, actualText);
    }
}

internal sealed class DateTimeChecker : IValueChecker<DateTime>
{
    public CheckResult Check(DateTime actual, string expectedText, CheckOptions options)
    {
        var actualText = CheckFormat.Of(actual);

        if (RelativeTimeResolver.TryResolve(expectedText, BobcatClock.Current, out var token, out var tokenNote))
        {
            return token == actual
                ? CheckResult.Match(CheckFormat.Of(token), actualText, tokenNote)
                : CheckResult.Mismatch(CheckFormat.Of(token), actualText, tokenNote);
        }

        if (!DateTime.TryParse(expectedText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid DateTime");

        return expected == actual
            ? CheckResult.Match(CheckFormat.Of(expected), actualText)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText);
    }
}

/// <summary>
/// bobcat#1011: a relative time against a <see cref="DateTimeOffset"/> carries its token as the note, as
/// <see cref="DateTimeChecker"/> and <see cref="DateOnlyChecker"/> do. The token resolves in UTC, and two offsets
/// are equal when they are the same instant. A literal reads exactly as it did through the fallback.
/// </summary>
internal sealed class DateTimeOffsetChecker : IValueChecker<DateTimeOffset>
{
    private static readonly FallbackChecker<DateTimeOffset> literal = new();

    public CheckResult Check(DateTimeOffset actual, string expectedText, CheckOptions options)
    {
        if (!RelativeTimeResolver.TryResolve(expectedText, BobcatClock.Current, out var token, out var tokenNote))
            return literal.Check(actual, expectedText, options);

        var actualText = CheckFormat.Of(actual);
        var expected = new DateTimeOffset(DateTime.SpecifyKind(token, DateTimeKind.Utc), TimeSpan.Zero);
        return expected == actual
            ? CheckResult.Match(CheckFormat.Of(expected), actualText, tokenNote)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText, tokenNote);
    }
}

internal sealed class DateOnlyChecker : IValueChecker<DateOnly>
{
    public CheckResult Check(DateOnly actual, string expectedText, CheckOptions options)
    {
        var actualText = CheckFormat.Of(actual);

        if (RelativeTimeResolver.TryResolve(expectedText, BobcatClock.Current, out var token, out var tokenNote))
        {
            var tokenDate = DateOnly.FromDateTime(token);
            return tokenDate == actual
                ? CheckResult.Match(CheckFormat.Of(tokenDate), actualText, tokenNote)
                : CheckResult.Mismatch(CheckFormat.Of(tokenDate), actualText, tokenNote);
        }

        if (!DateOnly.TryParse(expectedText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid DateOnly");

        return expected == actual
            ? CheckResult.Match(CheckFormat.Of(expected), actualText)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText);
    }
}

internal sealed class TimeOnlyChecker : IValueChecker<TimeOnly>
{
    public CheckResult Check(TimeOnly actual, string expectedText, CheckOptions options)
    {
        var actualText = CheckFormat.Of(actual);

        if (RelativeTimeResolver.TryResolve(expectedText, BobcatClock.Current, out var token, out var tokenNote))
        {
            var tokenTime = TimeOnly.FromDateTime(token);
            return tokenTime == actual
                ? CheckResult.Match(CheckFormat.Of(tokenTime), actualText, tokenNote)
                : CheckResult.Mismatch(CheckFormat.Of(tokenTime), actualText, tokenNote);
        }

        if (!TimeOnly.TryParse(expectedText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid TimeOnly");

        return expected == actual
            ? CheckResult.Match(CheckFormat.Of(expected), actualText)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText);
    }
}

internal sealed class TimeSpanChecker : IValueChecker<TimeSpan>
{
    public CheckResult Check(TimeSpan actual, string expectedText, CheckOptions options)
    {
        var actualText = CheckFormat.Of(actual);
        if (!FriendlyTimeSpanParser.TryParse(expectedText, out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid duration");

        return expected == actual
            ? CheckResult.Match(CheckFormat.Of(expected), actualText)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText);
    }
}

internal sealed class GuidChecker : IValueChecker<Guid>
{
    public CheckResult Check(Guid actual, string expectedText, CheckOptions options)
    {
        var actualText = actual.ToString();
        if (!Guid.TryParse(expectedText.Trim(), out var expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid Guid");

        return expected == actual
            ? CheckResult.Match(expected.ToString(), actualText)
            : CheckResult.Mismatch(expected.ToString(), actualText);
    }
}

/// <summary>
/// Enum checker — matches by name (case-insensitive) or by numeric value.
/// </summary>
internal sealed class EnumChecker<T> : IValueChecker<T> where T : struct, Enum
{
    public CheckResult Check(T actual, string expectedText, CheckOptions options)
    {
        var actualText = actual.ToString();
        var text = expectedText.Trim();

        if (!Enum.TryParse<T>(text, ignoreCase: true, out var expected) || !isDefinedOrNumeric(text, expected))
            return CheckResult.Invalid(expectedText, actualText, $"'{expectedText}' is not a valid {typeof(T).Name}");

        return EqualityComparer<T>.Default.Equals(expected, actual)
            ? CheckResult.Match(expected.ToString(), actualText)
            : CheckResult.Mismatch(expected.ToString(), actualText);
    }

    private static bool isDefinedOrNumeric(string text, T parsed)
    {
        // Enum.TryParse accepts arbitrary numeric strings; treat a bare number as valid
        // (numeric match), but reject undefined names.
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return true;
        return Enum.IsDefined(typeof(T), parsed);
    }
}

/// <summary>
/// Last-resort checker: read expected text as <typeparamref name="T"/> through
/// <see cref="Bobcat.Runtime.CellValues"/> — so a registered conversion, <see cref="IParsable{TSelf}"/>,
/// a <see cref="TypeConverter"/> or a <c>ctor(string)</c> means the same on both sides of a table —
/// then compare with <see cref="EqualityComparer{T}.Default"/>.
/// </summary>
internal sealed class FallbackChecker<T> : IValueChecker<T>
{
    public CheckResult Check(T actual, string expectedText, CheckOptions options)
    {
        var actualText = CheckFormat.Of(actual);
        var text = options.Trim ? expectedText.Trim() : expectedText;

        if (!tryConvert(text, out var expected, out var problem))
            return CheckResult.Invalid(expectedText, actualText, problem);

        // A collection read from a comma list (bobcat#543) is a new instance, so it is compared by its
        // items — in order, unless it is a set — and shown as the list it was written as.
        if (Bobcat.Partial.CollectionShapes.ItemsOf(actual!) is { } actualItems
            && Bobcat.Partial.CollectionShapes.ItemsOf(expected!) is { } expectedItems)
        {
            var expectedList = formatItems(expectedItems);
            var actualList = formatItems(actualItems);
            return sameItems(actualItems, expectedItems, isSet(typeof(T)))
                ? CheckResult.Match(expectedList, actualList)
                : CheckResult.Mismatch(expectedList, actualList);
        }

        return EqualityComparer<T>.Default.Equals(actual, expected!)
            ? CheckResult.Match(CheckFormat.Of(expected), actualText)
            : CheckResult.Mismatch(CheckFormat.Of(expected), actualText);
    }

    private static string formatItems(IReadOnlyList<object?> items)
        => string.Join(", ", items.Select(CheckFormat.Of));

    private static bool isSet(Type type)
        => type.GetInterfaces().Append(type).Any(i => i.IsGenericType
            && (i.GetGenericTypeDefinition() == typeof(ISet<>)
                || i.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)));

    private static bool sameItems(IReadOnlyList<object?> actual, IReadOnlyList<object?> expected, bool unordered)
    {
        if (actual.Count != expected.Count) return false;
        if (!unordered) return actual.SequenceEqual(expected);

        var remaining = expected.ToList();
        foreach (var item in actual)
        {
            var index = remaining.FindIndex(x => Equals(x, item));
            if (index < 0) return false;
            remaining.RemoveAt(index);
        }

        return true;
    }

    private static bool tryConvert(string text, out T value, out string problem)
    {
        value = default!;
        problem = $"could not convert '{text}' to {typeof(T).Name}";
        try
        {
            var converted = Bobcat.Runtime.CellValues.Read(text, typeof(T));
            if (converted is null) return false;
            value = (T)converted;
            return true;
        }
        catch (BadCellException e)
        {
            problem = e.Message;
            return false;
        }
        catch (Exception e) when (e is InvalidCastException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// String checker — case-sensitive by default. Trims both sides unless the expected text
/// is wrapped in double quotes, in which case the inner value is compared verbatim.
/// </summary>
internal sealed class StringChecker : IValueChecker<string>
{
    public CheckResult Check(string actual, string expectedText, CheckOptions options)
    {
        actual ??= "";

        string expected;
        string actualToCompare;

        if (expectedText.Length >= 2 && expectedText.StartsWith("\"") && expectedText.EndsWith("\""))
        {
            // Quoted — preserve whitespace exactly on both sides.
            expected = expectedText.Substring(1, expectedText.Length - 2);
            actualToCompare = actual;
        }
        else if (options.Trim)
        {
            expected = expectedText.Trim();
            actualToCompare = actual.Trim();
        }
        else
        {
            expected = expectedText;
            actualToCompare = actual;
        }

        var comparison = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(actualToCompare, expected, comparison)
            ? CheckResult.Match(expected, actual)
            : CheckResult.Mismatch(expected, actual);
    }
}
