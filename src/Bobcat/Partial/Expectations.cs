using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Bobcat.Partial;
using Bobcat.Runtime;

namespace Bobcat;

/// <summary>
/// An expected value with the members a comparison should show but not judge — a minted id, a
/// timestamp nobody controls (wolverine#4835, moved into Bobcat by bobcat#418). Pass it anywhere an
/// expected object is accepted: <c>Expect.Value(new AppointmentConfirmed(id, default)).Ignoring(x =&gt; x.ConfirmedAt)</c>.
/// </summary>
/// <remarks>
/// The inverse of a partial object: this judges <em>everything except</em> the ignored members, a
/// partial object (<c>Specify&lt;T&gt;()</c>) judges <em>only</em> the members it names. An ignored
/// member is still rendered, as an unjudged value: the minted id is exactly what a reader wants to
/// see when the spec goes red.
/// </remarks>
public interface IExpectedValue
{
    /// <summary>The expected object.</summary>
    object Value { get; }

    /// <summary>Paths (<c>Address.City</c>) shown but not compared. A path also covers everything beneath it.</summary>
    IReadOnlyCollection<string> IgnoredPaths { get; }

    /// <summary>
    /// Everything the expectation relaxed or tightened, the ignored paths included (bobcat#456).
    /// Defaulted, so an older implementation of this interface keeps working and simply has nothing
    /// but its ignored paths to say.
    /// </summary>
    ComparisonRules Rules => ComparisonRules.Ignoring(IgnoredPaths);
}

/// <inheritdoc cref="IExpectedValue" />
public sealed class ExpectedValue<T> : IExpectedValue where T : notnull
{
    private readonly HashSet<string> _ignored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Tolerance> _tolerances = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ordered = new(StringComparer.Ordinal);

    public ExpectedValue(T value) => Value = value;

    /// <summary>The expected object.</summary>
    public T Value { get; }

    object IExpectedValue.Value => Value;

    public IReadOnlyCollection<string> IgnoredPaths => _ignored;

    /// <inheritdoc />
    public ComparisonRules Rules => new() { Ignored = _ignored, Tolerances = _tolerances, Ordered = _ordered };

    /// <summary>Show <paramref name="member" /> but do not judge it — e.g. <c>x =&gt; x.AssignmentId</c> or <c>x =&gt; x.Address.City</c>.</summary>
    public ExpectedValue<T> Ignoring(Expression<Func<T, object?>> member)
    {
        _ignored.Add(MemberPaths.Of(member));
        return this;
    }

    /// <summary>Show the member at <paramref name="path" /> but do not judge it.</summary>
    public ExpectedValue<T> Ignoring(string path)
    {
        _ignored.Add(path);
        return this;
    }

    /// <summary>
    /// Judge <paramref name="member" /> within <paramref name="tolerance" /> rather than exactly —
    /// <c>.Approximately(x =&gt; x.Total, 0.01m)</c> for the decimal nobody rounds the same way twice.
    /// </summary>
    public ExpectedValue<T> Approximately<TValue>(Expression<Func<T, TValue>> member, TValue tolerance)
        where TValue : notnull
        => approximately(MemberPaths.Of(member), Convert.ToDouble(tolerance));

    /// <inheritdoc cref="Approximately{TValue}" />
    public ExpectedValue<T> Approximately(string path, double tolerance) => approximately(path, tolerance);

    /// <summary>
    /// Judge <paramref name="member" /> within <paramref name="window" /> of the expected time —
    /// <c>.Within(x =&gt; x.ConfirmedAt, TimeSpan.FromSeconds(2))</c> for a stamp the system chose.
    /// </summary>
    /// <remarks>
    /// The alternative for such a member is <see cref="Ignoring(string)" />, which judges nothing at
    /// all: a window says the stamp had to be about now, which is usually the real claim.
    /// </remarks>
    public ExpectedValue<T> Within<TValue>(Expression<Func<T, TValue>> member, TimeSpan window)
    {
        _tolerances[MemberPaths.Of(member)] = Tolerance.Of(window);
        return this;
    }

    /// <inheritdoc cref="Within{TValue}" />
    public ExpectedValue<T> Within(string path, TimeSpan window)
    {
        _tolerances[path] = Tolerance.Of(window);
        return this;
    }

    /// <summary>
    /// The order of this collection member is part of the claim. A collection is otherwise matched in
    /// any order, which is what a bare one means (bobcat#456) — this is <c>Expect.Exactly</c> for one
    /// member of a whole object.
    /// </summary>
    public ExpectedValue<T> InOrder<TValue>(Expression<Func<T, TValue>> member)
    {
        _ordered.Add(MemberPaths.Of(member));
        return this;
    }

    /// <inheritdoc cref="InOrder{TValue}" />
    public ExpectedValue<T> InOrder(string path)
    {
        _ordered.Add(path);
        return this;
    }

    private ExpectedValue<T> approximately(string path, double tolerance)
    {
        _tolerances[path] = Tolerance.Of(tolerance);
        return this;
    }
}

/// <summary>
/// Builds the expectations that are not a plain object: <see cref="Value{T}" /> for a whole one with
/// members to ignore, and the collection forms for a member that holds several things (bobcat#456).
/// </summary>
public static class Expect
{
    /// <summary>Expect <paramref name="value" />, to be refined with <c>.Ignoring(...)</c>.</summary>
    public static ExpectedValue<T> Value<T>(T value) where T : notnull => new(value);

    /// <summary>
    /// Exactly these items, <b>in this order</b> — the one collection form that says something a bare
    /// collection does not, since a bare one is matched in any order.
    /// </summary>
    public static ExpectedItems Exactly(params object[] items) => new(SetMode.Ordered, false, items);

    /// <summary>
    /// Exactly these items, in any order — what a bare collection already means, written out for a
    /// specification that would rather say so.
    /// </summary>
    public static ExpectedItems InAnyOrder(params object[] items) => new(SetMode.AnyOrder, false, items);

    /// <summary>These items, among whatever else the collection holds: nothing is unexpected.</summary>
    public static ExpectedItems Containing(params object[] items) => new(SetMode.Contains, false, items);

    /// <summary>
    /// None of these items — a <see cref="Type" /> for "nothing of that type at all", a partial object
    /// for "none that agrees on the members it names". What else the collection holds is not judged.
    /// </summary>
    public static ExpectedItems NoneOf(params object[] items) => new(SetMode.Contains, true, items);

    /// <summary>The collection is empty.</summary>
    public static ExpectedItems NoItems() => new(SetMode.AnyOrder, false, Array.Empty<object>());

    /// <summary>
    /// The elements of a collection as a table, one row per element, read as
    /// <c>Specify&lt;T&gt;(table)</c> reads one — the <c>VerifySet</c> shape for a child collection whose
    /// rows read better as a grid than as a chain of items. The element type comes from the member.
    /// </summary>
    /// <example>
    /// <code>
    /// Specify&lt;Order&gt;().With(x =&gt; x.Lines, Expect.Rows("""
    ///     | Sku | Quantity |
    ///     | ABC | 2        |
    ///     | DEF | 1        |
    ///     """))
    /// </code>
    /// </example>
    /// <remarks>
    /// <b>Named apart from <see cref="InAnyOrder(object[])" /> and the rest on purpose.</b> A
    /// <see cref="StepTable" /> converts implicitly from a string, so an overload taking one would win
    /// against <c>params object[]</c> for a single string argument: <c>Expect.Containing("vip")</c>, over
    /// a collection of strings, would silently have meant "a table that happens to have no rows" — an
    /// expectation that asserts nothing and passes.
    /// </remarks>
    public static ExpectedItems Rows(StepTable rows, SetMode mode = SetMode.AnyOrder) => new(mode, false, rows);

    /// <summary>No element like any row of <paramref name="rows" /> — <see cref="NoneOf" /> as a table.</summary>
    public static ExpectedItems NoRowsLike(StepTable rows) => new(SetMode.Contains, true, rows);

    // bobcat#992, new in 1.6.0: Kotest's inspectors. The description is the predicate as written, so a failure reads
    // "every item satisfies x => x.Quantity > 0" rather than naming a delegate

    /// <summary>Every element satisfies <paramref name="predicate" />; each one that does not is reported.</summary>
    public static InspectedItems ForAll<T>(Func<T, bool> predicate,
        [CallerArgumentExpression(nameof(predicate))] string? description = null)
        => new(InspectedItems.Kind.All, 0, typeof(T), InspectedItems.Predicate(predicate), description ?? "the predicate");

    /// <summary>Every element passes <paramref name="assertion" /> (a Shouldly lambda); each one that does not is reported with its message.</summary>
    public static InspectedItems ForAll<T>(Action<T> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? description = null)
        => new(InspectedItems.Kind.All, 0, typeof(T), InspectedItems.Assertion(assertion), description ?? "the assertion");

    /// <summary>Exactly <paramref name="count" /> elements satisfy <paramref name="predicate" />.</summary>
    public static InspectedItems ForExactly<T>(int count, Func<T, bool> predicate,
        [CallerArgumentExpression(nameof(predicate))] string? description = null)
        => new(InspectedItems.Kind.Exactly, count, typeof(T), InspectedItems.Predicate(predicate), description ?? "the predicate");

    /// <summary>Exactly <paramref name="count" /> elements pass <paramref name="assertion" />.</summary>
    public static InspectedItems ForExactly<T>(int count, Action<T> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? description = null)
        => new(InspectedItems.Kind.Exactly, count, typeof(T), InspectedItems.Assertion(assertion), description ?? "the assertion");

    /// <summary>At least <paramref name="count" /> elements satisfy <paramref name="predicate" />.</summary>
    public static InspectedItems ForAtLeast<T>(int count, Func<T, bool> predicate,
        [CallerArgumentExpression(nameof(predicate))] string? description = null)
        => new(InspectedItems.Kind.AtLeast, count, typeof(T), InspectedItems.Predicate(predicate), description ?? "the predicate");

    /// <summary>At least <paramref name="count" /> elements pass <paramref name="assertion" />.</summary>
    public static InspectedItems ForAtLeast<T>(int count, Action<T> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? description = null)
        => new(InspectedItems.Kind.AtLeast, count, typeof(T), InspectedItems.Assertion(assertion), description ?? "the assertion");

    /// <summary>No element satisfies <paramref name="predicate" />; each one that does is reported.</summary>
    public static InspectedItems ForNone<T>(Func<T, bool> predicate,
        [CallerArgumentExpression(nameof(predicate))] string? description = null)
        => new(InspectedItems.Kind.None, 0, typeof(T), InspectedItems.Predicate(predicate), description ?? "the predicate");

    /// <summary>No element passes <paramref name="assertion" />; each one that does is reported.</summary>
    public static InspectedItems ForNone<T>(Action<T> assertion,
        [CallerArgumentExpression(nameof(assertion))] string? description = null)
        => new(InspectedItems.Kind.None, 0, typeof(T), InspectedItems.Assertion(assertion), description ?? "the assertion");
}
