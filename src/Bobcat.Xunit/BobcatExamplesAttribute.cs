using System.Reflection;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Bobcat.Xunit;

/// <summary>
/// A data-driven specification's rows written as one pipe-table literal (bobcat#570): one row, one
/// specification.
/// </summary>
/// <remarks>
/// <code>
/// [BobcatTheory(typeof(ApplyDiscount))]
/// [BobcatExamples("""
///     | amount | tier | expected |
///     | 100    | Gold | 90       |
///     | 100    | None | 100      |
///     """)]
/// public async Task discount_is_applied(decimal amount, Tier tier, decimal expected) { … }
/// </code>
/// <para>
/// Columns bind to the method's parameters by name (a <see cref="HeaderAttribute"/> title, else the
/// name, case-insensitive), and cells read through <c>CellValues</c>, so <c>NULL</c>, <c>EMPTY</c>,
/// relative times, enums by name and registered domain types mean what they mean in any table. See
/// <see cref="SpecExamples"/>.
/// </para>
/// <para>
/// <b>Checked at compile time.</b> The table is a constant, so the generator reads it: a column naming
/// no parameter is BOBCAT032; a missing column, a ragged row or an unreadable cell is BOBCAT042; and
/// each row is listed in the spec manifest under its identity,
/// <c>Discounts/discount is applied (amount: 100, tier: Gold, expected: 90)</c>.
/// </para>
/// <para>
/// <b>Not <c>TableRunner</c>.</b> That judges many rows inside ONE specification; this gives each row
/// its own run, verdict and identity. Rows are read at discovery, so a domain type's
/// <c>CellValues.Register</c> belongs in a module initializer, not in a fixture.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class BobcatExamplesAttribute : DataAttribute
{
    /// <param name="table">
    /// A pipe-table literal: a header row naming the method's parameters, then one row per example.
    /// </param>
    public BobcatExamplesAttribute(string table) => Table = table;

    /// <summary>A table with a name (bobcat#1010), for a theory with several: each says what its rows show.</summary>
    /// <param name="name">
    /// What this group of examples shows, <c>"Double digits"</c>. The preview and every report print it with the rows,
    /// and each row's test carries it as the trait <c>Examples</c>. It is not part of a row's identity.
    /// </param>
    /// <param name="table">
    /// A pipe-table literal: a header row naming the method's parameters, then one row per example.
    /// </param>
    public BobcatExamplesAttribute(string name, string table) : this(table) => Name = name;

    /// <summary>What this group of examples shows, or null.</summary>
    public string? Name { get; }

    /// <summary>The table as written.</summary>
    public string Table { get; }

    /// <inheritdoc />
    public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(
        MethodInfo testMethod, DisposalTracker disposalTracker)
        => new(SpecExamples.Rows(testMethod, Table).Select(convert).ToList());

    private ITheoryDataRow convert(object?[] row)
    {
        var converted = ConvertDataRow(row);
        if (string.IsNullOrWhiteSpace(Name)) return converted;

        // A trait, because it is the one thing about a row that xUnit carries from here to the running test
        var traits = converted.Traits?.ToDictionary(x => x.Key, x => new HashSet<string>(x.Value), StringComparer.OrdinalIgnoreCase)
                     ?? new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        traits[ExamplesTrait] = [Name.Trim()];

        return new TheoryDataRow(converted.GetData())
        {
            Explicit = converted.Explicit,
            Label = converted.Label,
            Skip = converted.Skip,
            SkipType = converted.SkipType,
            SkipUnless = converted.SkipUnless,
            SkipWhen = converted.SkipWhen,
            TestDisplayName = converted.TestDisplayName,
            Timeout = converted.Timeout,
            Traits = traits
        };
    }

    /// <summary>The trait a named table's rows carry.</summary>
    public const string ExamplesTrait = "Examples";

    /// <inheritdoc />
    public override bool SupportsDiscoveryEnumeration() => true;
}
