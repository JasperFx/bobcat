using System.Collections.Concurrent;
using Bobcat.Engine;
using Bobcat.Partial;

namespace Bobcat.Histories;

/// <summary>
/// A generated value that knows how it was put together, so a failing history can be made simpler and built
/// again. Immutable: simplifying gives a new one. Built afresh for every fold, because an aggregate may keep
/// and change a list an event handed it.
/// </summary>
internal abstract class GeneratedValue
{
    public abstract object? Build();

    /// <summary>The same value one step simpler, the biggest steps first. Never the value itself.</summary>
    public virtual IEnumerable<GeneratedValue> Simpler() => [];
}

internal sealed class FixedValue(object? value) : GeneratedValue
{
    public override object? Build() => value;
}

/// <summary>
/// What an <c>Each(...)</c> gives. Never simplified, because the generator may be keeping a rule of its own, and
/// asked again for every fold, because it may give a list the state goes on to change.
/// </summary>
internal sealed class EachValue(Func<Random, object?> generator, int seed) : GeneratedValue
{
    public override object? Build() => generator(new Random(seed));
}

/// <summary>A value the system generates, as the Event Model marks it: never simplified, since a history doesn't choose it.</summary>
internal sealed class HeldValue(GeneratedValue inner) : GeneratedValue
{
    public override object? Build() => inner.Build();
}

/// <summary>A value with simpler ones to try, each strictly simpler than this, so simplifying ends.</summary>
internal sealed class ScalarValue(object? value, Func<object?, IEnumerable<object?>> simpler) : GeneratedValue
{
    public override object? Build() => value;
    public override IEnumerable<GeneratedValue> Simpler() => simpler(value).Select(x => new ScalarValue(x, simpler));
}

/// <summary>A value where null, or an F# None, was as legal; that is always the simpler one.</summary>
internal sealed class OptionalValue(GeneratedValue inner, object? none, Func<object?, object?> wrap) : GeneratedValue
{
    public override object? Build() => wrap(inner.Build());

    public override IEnumerable<GeneratedValue> Simpler()
        => inner.Simpler().Select(x => (GeneratedValue)new OptionalValue(x, none, wrap)).Prepend(new FixedValue(none));
}

/// <summary>An F# single-case union around its one field.</summary>
internal sealed class WrappedValue(GeneratedValue inner, Func<object?, object?> wrap) : GeneratedValue
{
    public override object? Build() => wrap(inner.Build());
    public override IEnumerable<GeneratedValue> Simpler() => inner.Simpler().Select(x => new WrappedValue(x, wrap));
}

internal sealed class CollectionValue(Type type, IReadOnlyList<GeneratedValue> items) : GeneratedValue
{
    public override object Build() => CollectionShapes.Make(type, items.Select(x => x.Build()).ToList());

    public override IEnumerable<GeneratedValue> Simpler()
    {
        for (var i = 0; i < items.Count; i++) yield return new CollectionValue(type, items.Where((_, n) => n != i).ToList());

        for (var i = 0; i < items.Count; i++)
        {
            foreach (var simpler in items[i].Simpler())
                yield return new CollectionValue(type, items.Select((x, n) => n == i ? simpler : x).ToList());
        }
    }
}

internal sealed class GeneratedObject(Type type, IReadOnlyList<(string Name, GeneratedValue Value)> members) : GeneratedValue
{
    public Type Type => type;

    public override object Build()
        => ObjectConstruction.Build(type, members.Select(x => new SpecifiedValue(x.Name, x.Value.Build(), IsText: false)).ToList(),
            PredictableValues.Instance, null);

    public override IEnumerable<GeneratedValue> Simpler()
    {
        for (var i = 0; i < members.Count; i++)
        {
            foreach (var simpler in members[i].Value.Simpler())
                yield return new GeneratedObject(type, members.Select((x, n) => n == i ? (x.Name, simpler) : x).ToList());
        }
    }
}

/// <summary>
/// The values one history's events are made of, all drawn from one seed. Ids agree across the history: a
/// member the starting event also has (<c>CartId</c>) keeps the value it has there, and any other id is one of a few, so
/// that an <c>ItemRemoved</c> can name an item an <c>ItemAdded</c> added.
/// </summary>
internal sealed class HistoryValues(
    Random random,
    IReadOnlyDictionary<(Type Type, string Member), Func<Random, object?>> each,
    IReadOnlyDictionary<Type, IReadOnlyDictionary<string, FieldShape>>? shapes = null)
{
    private const int MaxDepth = 4;
    private const int IdsPerName = 3;
    private const int ItemsPerCollection = 3;

    private static readonly DateTimeOffset _epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] _words = ["alpha", "bravo", "charlie", "delta", "echo"];

    private readonly Dictionary<(string Name, Type Type), List<object>> _ids = new();
    private readonly HashSet<(string Name, Type Type)> _streamIds = new();

    // A field the Event Model marks as the stream's identity, by its type: the value the starting event gave it
    private readonly Dictionary<Type, object> _streamIdentity = new();

    public GeneratedObject StartingEvent(Type type)
    {
        var started = (GeneratedObject)objectOf(type, 0, []);
        _streamIds.UnionWith(membersOf(type).Select(x => (x.Name, underlying(x.Type))).Where(_ids.ContainsKey));
        return started;
    }

    public GeneratedObject Event(Type type) => (GeneratedObject)objectOf(type, 0, []);

    private sealed record Part(string Name, Type Type, bool AllowsNull);

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<Part>> _members = new();

    /// <summary>
    /// What a type is built from: every member it can set, and what only its constructor takes.
    /// </summary>
    private static IReadOnlyList<Part> membersOf(Type type) => _members.GetOrAdd(type, static t =>
    {
        var members = Members.Of(t);
        var parts = members.Writable.Select(x => new Part(x.Name, x.Type, x.AllowsNull)).ToList();

        var longest = t.GetConstructors().OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        foreach (var parameter in longest?.GetParameters() ?? [])
        {
            if (parts.Any(x => Members.Binds(parameter, x.Name, members))) continue;
            parts.Add(new Part(members.Find(parameter.Name!)?.Name ?? parameter.Name!, parameter.ParameterType, Nullability.AllowsNull(parameter)));
        }

        return parts;
    });

    private GeneratedValue objectOf(Type type, int depth, IReadOnlyList<Type> above)
        => new GeneratedObject(type, membersOf(type).Select(x => (x.Name, memberOf(type, x, depth, [.. above, type]))).ToList());

    private GeneratedValue memberOf(Type declaring, Part member, int depth, IReadOnlyList<Type> above)
    {
        if (each.TryGetValue((declaring, member.Name), out var generator)) return new EachValue(generator, random.Next());

        if (shapeOf(declaring, member.Name) is { } shape && shaped(member, shape, depth, above) is { } fromModel) return fromModel;

        if (PartialObjects.UnspecifiedValues is DeclaredDefaults defaults && defaults.Declares(declaring, member.Name)
            && defaults.TryValueFor(new UnspecifiedMember(declaring, member.Name, member.Type, member.AllowsNull), out var declared))
            return new FixedValue(declared);

        if (idOf(member) is { } id) return new FixedValue(id);

        if (!member.AllowsNull) return valueOf(member.Type, depth, above);
        return random.Next(4) == 0
            ? new FixedValue(null)
            : new OptionalValue(valueOf(underlying(member.Type), depth, above), null, x => x);
    }

    private static Type underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private FieldShape? shapeOf(Type declaring, string member)
        => shapes is not null && shapes.TryGetValue(declaring, out var fields) && fields.TryGetValue(member, out var shape) ? shape : null;

    /// <summary>
    /// A value as the Event Model's shape for the field has it (bobcat#1037), or null to generate it as any other:
    /// the stream's identity agrees across the history, a value the system generates is held rather than simplified,
    /// personal data is a placeholder nobody could mistake for a person's, and an optional field may be left out.
    /// </summary>
    private GeneratedValue? shaped(Part member, FieldShape shape, int depth, IReadOnlyList<Type> above)
    {
        var type = underlying(member.Type);
        if (shape.Identity)
        {
            if (_streamIdentity.TryGetValue(type, out var known)) return new FixedValue(known);

            // The starting event's own stream id (CartId on CartCreated), when the model marked no field of it
            var started = _streamIds.Where(x => x.Type == type).Select(x => _ids[x][0]).Take(2).ToList();
            if (started.Count == 1)
            {
                _streamIdentity[type] = started[0];
                return new FixedValue(started[0]);
            }

            if ((idOf(member) ?? freshId(type, 1)) is { } id)
            {
                _streamIdentity[type] = id;
                return new FixedValue(id);
            }
        }

        if (shape.Generated) return new HeldValue(valueOf(type, depth, above));

        if (shape.Pii && type == typeof(string))
        {
            var placeholder = new ScalarValue("pii-" + _words[random.Next(_words.Length)], x => Equals(x, "pii-" + _words[0]) ? [] : ["pii-" + _words[0]]);
            return shape.Optional && !type.IsValueType && random.Next(4) == 0 ? new FixedValue(null) : placeholder;
        }

        if (shape.Optional && !member.AllowsNull && !type.IsValueType)
        {
            return random.Next(4) == 0 ? new FixedValue(null) : new OptionalValue(valueOf(type, depth, above), null, x => x);
        }

        return null;
    }

    private object? idOf(Part member)
    {
        if (!member.Name.EndsWith("Id", StringComparison.Ordinal)) return null;

        var type = underlying(member.Type);
        var key = (member.Name, type);
        if (!_ids.TryGetValue(key, out var known)) known = [];
        if (_streamIds.Contains(key)) return known[0];

        var index = random.Next(IdsPerName);
        if (index < known.Count) return known[index];
        if (freshId(type, known.Count + 1) is not { } id) return null;

        known.Add(id);
        _ids[key] = known;
        return id;
    }

    private object? freshId(Type type, int number)
    {
        if (type == typeof(Guid))
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            return new Guid(bytes);
        }

        if (type == typeof(string)) return "id-" + number;
        if (type == typeof(int)) return number;
        if (type == typeof(long)) return (long)number;
        if (!StrongTypedIds.Is(type)) return null;

        var constructor = type.GetConstructors().FirstOrDefault(x => x.GetParameters().Length == 1);
        return constructor is not null && freshId(constructor.GetParameters()[0].ParameterType, number) is { } inner
            ? constructor.Invoke([inner])
            : null;
    }

    private GeneratedValue valueOf(Type type, int depth, IReadOnlyList<Type> above)
    {
        if (type == typeof(string)) return new ScalarValue(_words[random.Next(_words.Length)], x => Equals(x, _words[0]) ? [] : [_words[0]]);
        if (type == typeof(bool)) return new ScalarValue(random.Next(2) == 1, x => x is true ? [false] : []);
        if (type == typeof(char)) return new ScalarValue((char)('a' + random.Next(26)), x => x is 'a' ? [] : ['a']);
        if (type == typeof(Guid)) return new FixedValue(freshId(type, 0));
        if (type.IsEnum) return enumOf(type);
        if (isNumber(type)) return new ScalarValue(numberOf(type), x => simplerNumbers(x!, type));
        if (momentOf(type) is { } moment) return moment;

        if (FSharpShapes.OptionValueType(type) is { } optional)
        {
            var none = FSharpShapes.None(type);
            return random.Next(4) == 0 ? new FixedValue(none) : new OptionalValue(valueOf(optional, depth, above), none, x => FSharpShapes.Some(type, x));
        }

        if (FSharpShapes.SingleCaseWrapper(type) is { } wrapper)
            return new WrappedValue(valueOf(wrapper.GetParameters()[0].ParameterType, depth, above), x => wrapper.Invoke(null, [x]));

        if (CollectionShapes.IsDictionary(type)) return new FixedValue(CollectionShapes.Empty(type));
        if (CollectionShapes.ElementType(type) is { } element)
        {
            // A type that holds more of itself stops here rather than growing without end
            var count = depth >= MaxDepth || above.Contains(element) ? 0 : random.Next(ItemsPerCollection + 1);
            return new CollectionValue(type, Enumerable.Range(0, count).Select(_ => valueOf(underlying(element), depth + 1, above)).ToList());
        }

        if (depth >= MaxDepth || above.Contains(type) || type.IsAbstract || type.IsInterface
            || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return new FixedValue(type.IsValueType ? Activator.CreateInstance(type) : null);
        }

        return objectOf(type, depth + 1, above);
    }

    private GeneratedValue enumOf(Type type)
    {
        var values = Enum.GetValues(type).Cast<object?>().ToList();
        if (values.Count == 0) return new FixedValue(Activator.CreateInstance(type));
        return new ScalarValue(values[random.Next(values.Count)], x => Equals(x, values[0]) ? [] : [values[0]]);
    }

    private GeneratedValue? momentOf(Type type)
    {
        var at = _epoch.AddMinutes(random.Next(30 * 24 * 60));
        Func<DateTimeOffset, object>? read =
            type == typeof(DateTimeOffset) ? x => x
            : type == typeof(DateTime) ? x => x.UtcDateTime
            : type == typeof(DateOnly) ? x => DateOnly.FromDateTime(x.UtcDateTime)
            : type == typeof(TimeOnly) ? x => TimeOnly.FromDateTime(x.UtcDateTime)
            : type == typeof(TimeSpan) ? x => x - _epoch
            : null;

        return read is null ? null : new ScalarValue(read(at), x => Equals(x, read(_epoch)) ? [] : [read(_epoch)]);
    }

    private static bool isNumber(Type type) => Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;

    // Zero and one more often than chance would have them: they are where a rule most often breaks
    private object numberOf(Type type)
    {
        var number = random.Next(5) switch
        {
            0 => 0m,
            1 => 1m,
            _ => type == typeof(decimal) || type == typeof(double) || type == typeof(float)
                ? random.Next(100_001) / 100m
                : random.Next(101)
        };

        return Convert.ChangeType(number, type, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IEnumerable<object?> simplerNumbers(object value, Type type)
    {
        var number = Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
        return new[] { 0m, 1m, Math.Truncate(number / 2), Math.Truncate(number), number - 1 }
            .Where(x => x >= 0 && x < number)
            .Distinct()
            .Select(x => (object?)Convert.ChangeType(x, type, System.Globalization.CultureInfo.InvariantCulture));
    }
}
