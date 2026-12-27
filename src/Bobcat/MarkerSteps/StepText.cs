using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Bobcat.Engine;
using Bobcat.Engine.Verification;

namespace Bobcat;

/// <summary>
/// One argument a <c>[BobcatStep]</c> helper was called with, as the generated interceptor hands
/// it to <see cref="ScenarioRecorder"/> (issue #339).
/// </summary>
/// <param name="Name">The parameter's name — what a <c>{placeholder}</c> in the template matches.</param>
/// <param name="Value">The value at the call site, as it actually is at run time.</param>
public readonly record struct StepArgument(string Name, object? Value);

/// <summary>
/// Renders a <c>[BobcatStep]</c> template against the values the helper was called with
/// (issue #339).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why from the value and not from the call-site syntax.</b> The feature was designed for the
/// DaemonContext shape — <c>PublishMultiThreaded(3)</c> → "the events are published on 3 threads"
/// — where every argument is a literal, and only a literal could be substituted. A typed store
/// vocabulary is the opposite by nature: its arguments are types, minted ids and constructed
/// command objects. Measured on CritterCrush's projected lane, 73 of 95 generated step texts
/// carried a raw <c>{placeholder}</c>, and the canvas showed <c>{event} is emitted</c> sixteen
/// times. The more faithfully the vocabulary was built, the less of it rendered.
/// </para>
/// <para>
/// <b>The interceptor already holds every argument</b> — it has to, to forward the call — so
/// substituting at execution time costs one array and is also when a step's real data is worth
/// showing. It closes the workaround loop #324 left behind, too: a generic helper cannot be
/// intercepted (CS0411), so <c>GivenEvents&lt;Appointment&gt;(id)</c> has to become
/// <c>GivenEvents(typeof(Appointment), id)</c> — and <c>typeof(Appointment)</c> was exactly the
/// argument shape that could not bind.
/// </para>
/// <para>
/// <b>A sentence, not a dump.</b> Scalars render as their values; anything else renders as its
/// TYPE name, so <c>new ConfirmAppointment(id)</c> is "ConfirmAppointment" rather than a record's
/// whole <c>ToString</c>. A step's text is prose on a canvas — the data belongs in a table.
/// </para>
/// <para>
/// <b>Unless the type has said how it reads (bobcat#668).</b> A <c>Uri</c> is a value the way a
/// <c>Guid</c> is, and a type that writes its own <c>ToString()</c> — a cluster node handle reading
/// "node 2" — has told us its reader-facing text. Rendering those by type name made a suite take
/// <c>int</c>s and <c>string</c>s instead of its domain handles. A record's compiler-generated
/// <c>ToString</c> is the state dump this rule exists to keep out, so it does not count.
/// </para>
/// <para>
/// <b>The placeholder is the floor for a placeholder nothing resolved.</b> A <c>{name}</c> naming no
/// argument, or an argument whose value renders to nothing — an empty string, an empty sequence, a
/// table — is left as written, which is the honest outcome: a reader can see that something did not
/// resolve, rather than being shown a blank and believing it. (The generator reports the first case
/// as BOBCAT027, so at run time a surviving placeholder is a template typo or a value with nothing
/// to say, never a null.)
/// </para>
/// <para>
/// <b>A present-but-null argument reads <c>NULL</c> (bobcat#826).</b> An argument that was bound and
/// is null is a value the specification stated — a <c>decimal?</c> rate of null, a <c>NULL</c> cell
/// in an examples table — and it reads the way a null reads in every cell and table in Bobcat:
/// <see cref="CellTokens.Null"/>. Leaving the placeholder standing made <c>at {rate}</c> look
/// unresolved when it was resolved to nothing, and because no span was recorded for it, a
/// <c>Check("rate", …)</c> named for the parameter could not fold into the sentence and sat as a
/// loose <c>rate: NULL</c> line underneath. The null is rendered and given a span like any other
/// value, so the check lands where the word is.
/// </para>
/// </remarks>
public static class StepText
{
    /// <summary>The sentence of a step's text: its first line. A value of several lines follows it (bobcat#1007).</summary>
    public static string Sentence(string text)
    {
        var end = text.IndexOf('\n');
        return end < 0 ? text : text[..end].TrimEnd('\r');
    }

    /// <summary>The lines under a step's sentence, a value of several lines the step was given. Empty for most steps.</summary>
    public static IReadOnlyList<string> Block(string text)
    {
        var end = text.IndexOf('\n');
        return end < 0 ? [] : text[(end + 1)..].Split('\n').Select(line => line.TrimEnd('\r')).ToList();
    }

    /// <summary>
    /// The template with every <c>{name}</c> it can resolve replaced by the corresponding
    /// argument's rendering.
    /// </summary>
    public static string Render(string template, IReadOnlyList<StepArgument> arguments)
        => RenderWithValues(template, arguments).Text;

    /// <summary>
    /// The same rendering, plus <b>where the values landed</b> in the finished sentence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Storyteller italicised a sentence's input cells, and it is worth copying: a step reads as
    /// prose, and the one thing a reader scans for is which parts of it were the data. Once the
    /// values are substituted into a flat string that information is gone, so it is carried out
    /// alongside the text rather than recovered later by searching for the values — which would
    /// mark the wrong run of characters whenever a value happens to appear in the prose too.
    /// </para>
    /// <para>
    /// Resolved in ONE pass over the template, which also fixes a smaller thing: substituting one
    /// argument at a time with <c>string.Replace</c> re-scanned text it had already written, so a
    /// value that itself looked like <c>{x}</c> could be substituted a second time.
    /// </para>
    /// </remarks>
    public static RenderedStepText RenderWithValues(string template, IReadOnlyList<StepArgument> arguments)
    {
        if (arguments.Count == 0 || template.IndexOf('{') < 0) return new RenderedStepText(template, []);

        var text = new StringBuilder(template.Length);
        var values = new List<StepTextSpan>();
        var blocks = new List<string>();
        renderParts(StepTemplateSyntax.Parse(template), arguments, text, values, blocks);
        return new RenderedStepText(StepTemplateSyntax.WithBlocks(text.ToString(), blocks), values);
    }

    // One pass over the parsed template; a clause renders its own parts into the same sentence (bobcat#971)
    private static void renderParts(List<StepTemplateSyntax.Part> parts, IReadOnlyList<StepArgument> arguments,
        StringBuilder text, List<StepTextSpan> values, List<string> blocks)
    {
        foreach (var part in parts)
        {
            switch (part)
            {
                case StepTemplateSyntax.Text literal:
                    text.Append(literal.Value);
                    break;

                case StepTemplateSyntax.Clause clause:
                    if (!tryFind(clause.Name, arguments, out var argument))
                    {
                        text.Append(clause.Source);
                        break;
                    }

                    renderParts(IsPresent(argument.Value) ? clause.Then : clause.Otherwise, arguments, text, values, blocks);
                    break;

                case StepTemplateSyntax.Placeholder placeholder:
                    renderPlaceholder(placeholder, arguments, text, values, blocks);
                    break;
            }
        }
    }

    /// <remarks>
    /// <para>
    /// A placeholder naming no argument, or an argument whose value renders to nothing, is left as written: a
    /// reader can see that something did not resolve, rather than being shown a blank and believing it.
    /// </para>
    /// <para>
    /// A bound argument that is null is distinguished here, not in <see cref="Value"/>: <c>Value</c>'s null answer
    /// for a null is what a cell producer relies on to fall back to its own description (<c>AssertionRun</c>), and
    /// this is the one place that knows whether the null was an argument or the absence of one (bobcat#826).
    /// </para>
    /// </remarks>
    private static void renderPlaceholder(StepTemplateSyntax.Placeholder placeholder, IReadOnlyList<StepArgument> arguments,
        StringBuilder text, List<StepTextSpan> values, List<string> blocks)
    {
        if (!tryFind(placeholder.Name, arguments, out var argument))
        {
            text.Append(placeholder.Source);
            return;
        }

        if (placeholder.Format is "count" or "times" or "plural")
        {
            var words = StepTemplateSyntax.CountWords(placeholder, CountOf(argument.Value)) ?? "";

            // A count is the step's data; plural's word is grammar, not a value
            if (placeholder.Format != "plural") values.Add(new StepTextSpan(text.Length, words.Length, placeholder.Name));
            text.Append(words);
            return;
        }

        var rendered = argument.Value is null ? CellTokens.Null : Value(argument.Value);
        if (rendered is null)
        {
            text.Append(placeholder.Source);
            return;
        }

        // bobcat#1007: a document is not part of a sentence. It goes under the step, as a table does
        if (argument.Value is string)
        {
            rendered = StepTemplateSyntax.TrimLines(rendered);
            if (StepTemplateSyntax.IsBlock(rendered))
            {
                text.Append(StepTemplateSyntax.BlockMark);
                blocks.Add(rendered);
                return;
            }
        }

        if (placeholder.Format == "a") text.Append(StepTemplateSyntax.ArticleFor(rendered)).Append(' ');
        values.Add(new StepTextSpan(text.Length, rendered.Length, placeholder.Name));
        text.Append(rendered);
    }

    private static bool tryFind(string name, IReadOnlyList<StepArgument> arguments, out StepArgument found)
    {
        foreach (var argument in arguments)
        {
            if (argument.Name != name) continue;
            found = argument;
            return true;
        }

        found = default;
        return false;
    }

    /// <summary>
    /// How many a value holds, for a template's <c>{name:plural(…)}</c>, <c>{name:count}</c> and <c>{name:times}</c>
    /// (bobcat#971): a sequence's length, a whole number's value, 0 for null, 1 for anything else.
    /// </summary>
    public static long CountOf(object? value) => value switch
    {
        null => 0,
        string => 1,
        byte or sbyte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        ulong number => (long)Math.Min(number, long.MaxValue),
        ICollection collection => collection.Count,
        IEnumerable sequence => sequence.Cast<object?>().LongCount(),
        _ => 1
    };

    /// <summary>
    /// Whether a value has something to say, for a template's optional clause <c>{name?:…}</c> (bobcat#971): not
    /// null, not <c>false</c>, not zero, not an empty string or sequence, and not its type's default.
    /// </summary>
    public static bool IsPresent(object? value)
    {
        switch (value)
        {
            case null:
                return false;
            case bool flag:
                return flag;
            case string text:
                return text.Length > 0;
            case IEnumerable sequence:
                return sequence.Cast<object?>().Any();
        }

        var type = value.GetType();
        return !type.IsValueType || !value.Equals(RuntimeHelpers.GetUninitializedObject(type));
    }

    /// <summary>
    /// How one value reads inside a step sentence, or null when it has nothing to say and the
    /// placeholder should stand. A null value answers null here; whether that null was a bound
    /// argument (which renders <c>NULL</c>) or no argument at all is <c>RenderWithValues</c>'s call.
    /// </summary>
    /// <remarks>
    /// Culture-invariant on purpose: a step's text travels to a report, a canvas and a wire event,
    /// and a number that reads differently per machine would make two runs of one scenario look
    /// like two scenarios.
    /// </remarks>
    public static string? Value(object? value)
        => value switch
        {
            null => null,

            // The type-capture case, and the reason this exists: a {aggregate}/{command}/{event}
            // helper takes a System.Type because a generic one cannot be intercepted.
            Type type => type.Name,

            string text => text.Length == 0 ? null : text,

            bool flag => flag ? "true" : "false",
            char character => character.ToString(),
            Enum @enum => @enum.ToString(),
            // bobcat#682: an id reads as the scenario's name for it (#meeting), as the tables beside it do
            Guid id => ScenarioValues.Format(id),
            Uri uri => uri.ToString(),
            // bobcat#979: 2026-08-01, 2026-08-01 09:00 UTC, 09:00, 3 days -- as the review reads them from source
            DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan => ScenarioValues.FormatMoment(value),
            IFormattable number when isNumeric(number) => number.ToString(null, CultureInfo.InvariantCulture),

            // A table is the step's data, and a step's text is prose: it renders as a grid under the
            // sentence, so it has nothing to say inside it. The placeholder standing is the honest
            // outcome for a template that names it anyway.
            StepTable => null,

            IEnumerable sequence => sequenceOf(sequence),

            // A strong-typed id reads by its Guid's name, or as ScreeningId(SCR-104) (bobcat#433)
            _ when StrongTypedIds.Is(value.GetType()) => ScenarioValues.Format(value),

            // A type that wrote its own ToString has said how it reads (bobcat#668)
            _ when ownText(value) is { } own => own,

            // Everything else — a command record, an entity, a fixture — by the name of its type.
            _ => value.GetType().Name
        };

    private static readonly ConcurrentDictionary<Type, bool> declaresToString = new();

    /// <summary>
    /// The value's own <c>ToString()</c>, when its type wrote one: not <c>object</c>'s or
    /// <c>ValueType</c>'s, not a record's compiler-generated dump, and not an exception's stack
    /// trace. A rendering that is blank, spans lines, or throws is no sentence, so it is refused too.
    /// </summary>
    private static string? ownText(object value)
    {
        if (!declaresToString.GetOrAdd(value.GetType(), declaresItsOwnToString)) return null;

        try
        {
            var text = value.ToString();
            if (string.IsNullOrWhiteSpace(text) || text.IndexOfAny(['\r', '\n']) >= 0) return null;
            return text;
        }
        catch
        {
            return null;
        }
    }

    private static bool declaresItsOwnToString(Type type)
    {
        if (typeof(Exception).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type)) return false;

        var method = type.GetMethod("ToString", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
        if (method is null) return false;

        var declaring = method.DeclaringType;
        if (declaring == typeof(object) || declaring == typeof(ValueType) || declaring == typeof(Enum)) return false;

        // A record's ToString is generated and prints every member, as an anonymous type's does:
        // the dump, not a sentence
        return !method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
               && !declaring!.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
    }

    private static bool isNumeric(object value)
        => value is byte or sbyte or short or ushort or int or uint or long or ulong
            or float or double or decimal or nint or nuint;

    /// <summary>
    /// A sequence as the names of what is in it — <c>ThenEvents(a, b)</c> reads "a, b are
    /// emitted". Capped, because a step is a sentence and a hundred-element list is not one.
    /// </summary>
    private static string? sequenceOf(IEnumerable sequence)
    {
        const int cap = 5;

        var rendered = new List<string>();
        var extra = 0;

        foreach (var item in sequence)
        {
            if (rendered.Count == cap)
            {
                extra++;
                continue;
            }

            // An item of several lines reads on one, so the list stays part of the sentence
            if (Value(item) is { } text) rendered.Add(text.ReplaceLineEndings(" "));
        }

        if (rendered.Count == 0) return null;

        return extra > 0
            ? string.Join(", ", rendered) + $", and {extra} more"
            : string.Join(", ", rendered);
    }
}

/// <summary>Where one substituted value sits in a rendered step sentence.</summary>
/// <param name="Start">0-based index into the rendered text.</param>
/// <param name="Length">Length of the value's rendering.</param>
/// <param name="Name">
/// The placeholder this span was substituted for — <c>sum</c> for <c>{sum}</c>. Null for a span from
/// a producer that did not record one.
/// </param>
/// <remarks>
/// The name is what lets a rendered cell find its place in the sentence: a comparison reported as
/// <c>Check("Sum", …)</c> belongs where <c>{sum}</c> was, and Storyteller rendered the verdict there
/// rather than on a line underneath. Matching by position would break the moment a template named
/// its placeholders in a different order from the checks.
/// </remarks>
public readonly record struct StepTextSpan(int Start, int Length, string? Name = null);

/// <summary>
/// A rendered step sentence and the spans of it that came from the step's arguments — its input
/// values, which a renderer shows in italics the way Storyteller did.
/// </summary>
public sealed record RenderedStepText(string Text, IReadOnlyList<StepTextSpan> Values);
