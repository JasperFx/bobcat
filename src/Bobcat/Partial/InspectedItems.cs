using Bobcat.Engine;
using Bobcat.Runtime;

namespace Bobcat;

/// <summary>
/// An inspector over a collection (bobcat#992, new in 1.6.0), after Kotest's: every element is judged by the
/// same predicate or assertion, and the expectation is about how many pass. <see cref="Expect.ForAll{T}(Func{T, bool}, string?)"/>,
/// <see cref="Expect.ForExactly{T}(int, Func{T, bool}, string?)"/>, <see cref="Expect.ForAtLeast{T}(int, Func{T, bool}, string?)"/>
/// and <see cref="Expect.ForNone{T}(Func{T, bool}, string?)"/> build one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every element that broke it is reported</b>, by its position, not only the first: <c>Lines[1]</c> and
/// <c>Lines[4]</c> for a <c>ForAll</c> two elements failed, each with the reason its assertion gave. A count form
/// that is short or over also says so once, under the member: <c>2 of 5 matched; expected at least 3</c>.
/// </para>
/// <para>
/// An element of another type than the inspector's is one that failed it. An exception from the inspector that is
/// not an assertion is not caught: the code broke rather than disagreed, as everywhere else in Bobcat.
/// </para>
/// </remarks>
public sealed class InspectedItems
{
    private readonly Kind _kind;
    private readonly int _count;
    private readonly Type _elementType;
    private readonly Func<object?, string?> _check;
    private readonly string _description;

    internal enum Kind
    {
        All,
        Exactly,
        AtLeast,
        None
    }

    internal InspectedItems(Kind kind, int count, Type elementType, Func<object?, string?> check, string description)
    {
        if (count < 0)
            throw new SpecCriticalException($"An inspector needs a count of zero or more, not {count}.");

        _kind = kind;
        _count = count;
        _elementType = elementType;
        _check = check;
        _description = description;
    }

    /// <summary>How the inspector reads: <c>every item satisfies x =&gt; x.Quantity &gt; 0</c>.</summary>
    public override string ToString() => _kind switch
    {
        Kind.All => $"every item satisfies {_description}",
        Kind.Exactly => $"exactly {_count} {itemsWord(_count)} {satisfies(_count)} {_description}",
        Kind.AtLeast => $"at least {_count} {itemsWord(_count)} {satisfies(_count)} {_description}",
        _ => $"no item satisfies {_description}"
    };

    private static string itemsWord(int count) => count == 1 ? "item" : "items";

    private static string satisfies(int count) => count == 1 ? "satisfies" : "satisfy";

    /// <summary>
    /// The leaves of judging <paramref name="actualItems"/> under <paramref name="name"/>: one that matched when the
    /// inspector held, otherwise a summary for a count form and one leaf per element that broke it.
    /// </summary>
    internal IReadOnlyList<ObjectComparison.Leaf> Inspect(IReadOnlyList<object> actualItems, string name)
    {
        var reasons = actualItems.Select(item => reasonOf(item is NullItem ? null : item)).ToList();
        var passed = reasons.Count(x => x is null);
        var total = actualItems.Count;
        var description = ToString();

        var holds = _kind switch
        {
            Kind.All => passed == total,
            Kind.Exactly => passed == _count,
            Kind.AtLeast => passed >= _count,
            _ => passed == 0
        };

        if (holds) return [new ObjectComparison.Leaf(name, true, false, description, $"{passed} of {total} matched")];

        var leaves = new List<ObjectComparison.Leaf>();

        // Said once, under the member: what was claimed and how many held it
        var wanted = _kind switch
        {
            Kind.All => "all",
            Kind.Exactly => $"exactly {_count}",
            Kind.AtLeast => $"at least {_count}",
            _ => "none"
        };
        leaves.Add(new ObjectComparison.Leaf(name, false, false, description,
            $"{passed} of {total} matched, not {wanted}"));

        // Which elements broke it: those that failed, unless too MANY passed, when it is those that passed
        var tooMany = _kind == Kind.None || (_kind == Kind.Exactly && passed > _count);
        for (var i = 0; i < total; i++)
        {
            var failed = reasons[i] is not null;
            if (failed == tooMany) continue;

            leaves.Add(new ObjectComparison.Leaf($"{name}[{i}]", false, false, tooMany ? "no match" : "a match",
                PartialMatching.DescribeItem(actualItems[i]),
                tooMany ? $"MATCHED: {_description}" : $"FAILED: {reasons[i]}"));
        }

        return leaves;
    }

    // Null when the element passes, else why not
    private string? reasonOf(object? item)
    {
        if (item is not null && !_elementType.IsInstanceOfType(item))
            return $"a {item.GetType().Name}, not a {_elementType.Name}";

        if (item is null && _elementType.IsValueType && Nullable.GetUnderlyingType(_elementType) is null)
            return $"null, not a {_elementType.Name}";

        return _check(item);
    }

    internal static Func<object?, string?> Predicate<T>(Func<T, bool> predicate)
        => item => predicate((T)item!) ? null : "was false";

    internal static Func<object?, string?> Assertion<T>(Action<T> assertion)
        => item =>
        {
            try
            {
                assertion((T)item!);
                return null;
            }
            catch (Exception e) when (ProjectedFailure.IsAssertion(e))
            {
                return ReasonOf(e.Message);
            }
        };

    /// <summary>
    /// An assertion's message on one line, for a leaf's note. Shouldly's starts with the subject it read off the
    /// source line, which inside an inspector is the line the inspector is written on, not the element: the element
    /// is the leaf's path already, so that first line is dropped when the rest is Shouldly's "should …".
    /// </summary>
    internal static string ReasonOf(string message)
    {
        var lines = message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

        if (lines.Count > 1 && lines[1].StartsWith("should ", StringComparison.Ordinal)) lines.RemoveAt(0);

        return string.Join(" ", lines);
    }
}
