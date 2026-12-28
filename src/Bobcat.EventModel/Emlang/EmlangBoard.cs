using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Bobcat.EventModel.Emlang;

/// <summary>The four element kinds of an emlang step, plus the exception marker.</summary>
public enum EmlangElementKind
{
    /// <summary><c>t:</c> — a SCREEN / wireframe trigger.</summary>
    Screen,

    /// <summary><c>c:</c> — a COMMAND.</summary>
    Command,

    /// <summary><c>e:</c> — an EVENT.</summary>
    Event,

    /// <summary><c>v:</c> — a READMODEL / view.</summary>
    View,

    /// <summary><c>x:</c> — a SPEC_ERROR / exception outcome.</summary>
    Error,
}

/// <summary>
/// One step of an emlang chapter. Names arrive as <c>Actor/Label</c> swimlane strings; a name
/// with no slash keeps an empty actor.
/// </summary>
/// <param name="Props">Every prop as text: a list reads as its items joined by <c>, </c>, an
/// empty prop as an empty string. <see cref="Values"/> keeps what the YAML actually held.</param>
public sealed record EmlangStep(
    EmlangElementKind Kind,
    string Actor,
    string Label,
    IReadOnlyDictionary<string, string> Props)
{
    /// <summary>
    /// The props as the YAML held them (issue #422): a string, a list of values, a nested map, or
    /// null for a prop left empty. Numbers and booleans arrive as the text they were written as,
    /// which is how YAML hands them over untyped.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = EmlangReader.NoValues;

    /// <summary>
    /// The stream (aggregate) this command or event belongs to, when the model says. An emlang
    /// event's swimlane; an eventmodelers.ai element's <c>aggregate</c>.
    /// </summary>
    public string? Stream { get; init; }

    /// <summary>
    /// The props that are the element's identity, when the model marks them: an eventmodelers.ai
    /// field's <c>idAttribute</c>. Emlang has no such marker.
    /// </summary>
    public IReadOnlyList<string> Identities { get; init; } = [];

    /// <summary>The props the model marks <c>generated</c> (bobcat#846): the system fills them, so a comparison leaves them out.</summary>
    public IReadOnlyList<string> Generated { get; init; } = [];

    /// <summary>The props the model marks as DCB tags (<c>tag: true</c>), whose values tag the event.</summary>
    public IReadOnlyList<string> TagFields { get; init; } = [];

    /// <summary>
    /// The element's fields as the model declares them (bobcat#851): the type, cardinality, optionality
    /// and flags an EM Spec <c>fields[]</c> entry carries, which <see cref="Props"/>'s one-line sketches
    /// cannot. Empty for emlang, whose props are sketches and nothing more.
    /// </summary>
    public IReadOnlyList<EmlangField> Fields { get; init; } = [];

    /// <summary>A command's HTTP endpoint as the board writes it (<c>apiEndpoint</c>, e.g. <c>POST /carts/{cartId}/items</c>); null when none.</summary>
    public string? ApiEndpoint { get; init; }

    /// <summary>The element's description, when the board has one.</summary>
    public string? Description { get; init; }

    /// <summary>The board's id for the element, when it has one, so a scenario step can be resolved to it.</summary>
    public string? SourceId { get; init; }
}

/// <summary>
/// One field of an element as the model declares it (bobcat#851). <paramref name="Type"/> is the model's
/// own word — an EM Spec field's <c>String</c>, <c>Boolean</c>, <c>Int</c>, <c>Long</c>, <c>Double</c>,
/// <c>Decimal</c>, <c>Number</c>, <c>Date</c>, <c>DateTime</c>, <c>UUID</c> or <c>Custom</c> — which the
/// import turns into a C# type; a <c>Custom</c> field with <see cref="Subfields"/> is a nested record.
/// </summary>
public sealed record EmlangField(string Name, string Type)
{
    /// <summary>The field holds a list of its type (<c>cardinality: List</c>).</summary>
    public bool List { get; init; }

    /// <summary>The field may be absent or null (<c>optional</c>).</summary>
    public bool Optional { get; init; }

    /// <summary>The field is (part of) the element's identity (<c>idAttribute</c>).</summary>
    public bool Identity { get; init; }

    /// <summary>The system fills the value (<c>generated</c>).</summary>
    public bool Generated { get; init; }

    /// <summary>The value is personally identifiable information (<c>pii</c>).</summary>
    public bool Pii { get; init; }

    /// <summary>The value is a DCB tag (<c>tag</c>).</summary>
    public bool Tag { get; init; }

    /// <summary>The field the value is mapped from on another element (<c>mapping</c>), by name; null when none.</summary>
    public string? Mapping { get; init; }

    /// <summary>The named type a <c>Custom</c> field is of (<c>schema</c>), when the model names one.</summary>
    public string? Schema { get; init; }

    /// <summary>A <c>Custom</c> field's own fields (<c>subfields</c>).</summary>
    public IReadOnlyList<EmlangField> Subfields { get; init; } = [];

    /// <summary>Plain text describing the field, when the source has one.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// An element named by a test's <c>given</c>, <c>when</c> or <c>then</c>, with the example props
/// the test gives it (issue #422). A test's props are sample values, never type names.
/// </summary>
public sealed record EmlangRef(EmlangElementKind Kind, string Actor, string Label)
{
    /// <inheritdoc cref="EmlangStep.Props"/>
    public IReadOnlyDictionary<string, string> Props { get; init; } = EmlangReader.NoProps;

    /// <inheritdoc cref="EmlangStep.Values"/>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = EmlangReader.NoValues;
}

/// <summary>A GWT test attached to a chapter: given events, when commands, then events or a read model.</summary>
public sealed record EmlangTest(
    string Name,
    IReadOnlyList<EmlangRef> Given,
    IReadOnlyList<EmlangRef> When,
    IReadOnlyList<EmlangRef> Then)
{
    private Scenarios.ScenarioModel? _model;

    /// <summary>
    /// The example as a specification states it (bobcat#846): the typed given/act/outcome record every
    /// reader produces. A reader that knows more than the element names (an EM Spec export) sets it;
    /// otherwise it is <see cref="Scenarios.ScenarioModel.From"/> this test.
    /// </summary>
    public Scenarios.ScenarioModel Model
    {
        get => _model ??= Scenarios.ScenarioModel.From(this);
        init => _model = value;
    }

    /// <summary>
    /// The fields the example gives an empty text value, each as <c>Element.field</c> (bobcat#1022). Kept as values,
    /// because the step they are on was filled in, and called out, because an export writes a field nobody filled in
    /// the same way.
    /// </summary>
    public IReadOnlyList<string> EmptyValues { get; init; } = [];

    /// <summary>
    /// The steps whose every example value is empty, by element name (bobcat#1022): read as not filled in, so none of
    /// their values is kept.
    /// </summary>
    public IReadOnlyList<string> UnfilledSteps { get; init; } = [];
}

/// <summary>
/// One emlang slice as the file writes it, which this importer treats as a chapter — a run of
/// steps it segments. A file slice usually holds one curated slice, but may hold several (a
/// screen, a command and a view), and splitting them is <see cref="EmlangImport"/>'s whole job.
/// </summary>
public sealed record EmlangChapter(
    string Name,
    IReadOnlyList<EmlangStep> Steps,
    IReadOnlyList<EmlangTest> Tests)
{
    /// <summary>
    /// The board's chapter this slice sits in, when the model says so (bobcat#845): an EM Spec
    /// slice's <c>chapter</c>, or the timeline a board backup's slice was read from. Null for an
    /// emlang slice, which is its own chapter; <see cref="ChapterTitle"/> is the one to stamp.
    /// </summary>
    public string? BoardChapter { get; init; }

    /// <summary>
    /// The slice pattern the model declares — <c>Command</c>, <c>View</c>, <c>Automation</c> or
    /// <c>Translation</c>, read from an EM Spec <c>sliceType</c> (bobcat#845). Null when the model
    /// does not say (emlang has no slice type, and the platform writes <c>UNDEFINED</c>), so the
    /// import infers it from the steps as before.
    /// </summary>
    public string? SliceType { get; init; }

    /// <summary>What the imported slice is stamped with as its chapter: the board's, else this slice's own name.</summary>
    public string ChapterTitle => BoardChapter is { Length: > 0 } ? BoardChapter : Name;

    /// <summary>The slice's status as the board has it (<c>Planned</c>, <c>Done</c>, <c>Blocked</c>, <c>Informational</c>…); null when the source has none (bobcat#846).</summary>
    public string? Status { get; init; }

    /// <summary>The slice's documentation, markdown as the board holds it; null when the source has none.</summary>
    public string? Description { get; init; }

    /// <summary>Who acts on the slice, when the board says (an EM Spec slice's <c>actors[]</c>).</summary>
    public IReadOnlyList<EmlangActor> Actors { get; init; } = [];

    /// <summary>
    /// What a generated specification's status is for this slice's examples (bobcat#846): a <c>Blocked</c>
    /// slice is pending, an <c>Informational</c> one informational, anything else normal.
    /// </summary>
    public Scenarios.ScenarioStatus ScenarioStatus => Status?.Trim().ToLowerInvariant() switch
    {
        "blocked" => Scenarios.ScenarioStatus.Pending,
        "informational" => Scenarios.ScenarioStatus.Informational,
        _ => Scenarios.ScenarioStatus.Normal,
    };
}

/// <summary>An actor of a slice (bobcat#846): who issues the command, whether they must be signed in, and the roles required.</summary>
public sealed record EmlangActor(string Name, bool AuthRequired, IReadOnlyList<string> Roles);

public sealed record EmlangBoard(IReadOnlyList<EmlangChapter> Chapters);

/// <summary>
/// Parses an emlang file (issue #202) as the emlang specification writes it and as published
/// models actually use it (issue #422):
/// <list type="bullet">
/// <item>a top-level <c>slices:</c> map, in one YAML document or several separated by
/// <c>---</c>, whose slices are all read in order;</item>
/// <item>a slice written out as <c>steps</c>/<c>tests</c>, or as just its list of steps;</item>
/// <item>each step a map with one element key, short (<c>t/c/e/v/x</c>), acronym (<c>trg/cmd/evt/err</c>) or long
/// (<c>trigger/command/event/view/exception</c>), and optional <c>props</c> whose values may be
/// text, numbers, lists, maps or empty;</item>
/// <item><c>given:</c> and <c>then:</c> that may be written and left empty.</item>
/// </list>
/// Parsed into plain records here; every interpretation decision (what is a slice, what is an
/// automation) lives in <see cref="EmlangImport"/> where it is a pure, testable function.
/// </summary>
public static class EmlangReader
{
    internal static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>();
    internal static readonly IReadOnlyDictionary<string, string> NoProps = new Dictionary<string, string>();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder().Build();

    private static readonly IReadOnlyDictionary<string, EmlangElementKind> Keys =
        new Dictionary<string, EmlangElementKind>(StringComparer.Ordinal)
        {
            // Short, acronym and long: the three prefix forms Emlang spec v1.0.0 makes equivalent (bobcat#847)
            ["t"] = EmlangElementKind.Screen,
            ["trg"] = EmlangElementKind.Screen,
            ["trigger"] = EmlangElementKind.Screen,
            ["c"] = EmlangElementKind.Command,
            ["cmd"] = EmlangElementKind.Command,
            ["command"] = EmlangElementKind.Command,
            ["e"] = EmlangElementKind.Event,
            ["evt"] = EmlangElementKind.Event,
            ["event"] = EmlangElementKind.Event,
            ["v"] = EmlangElementKind.View,
            ["view"] = EmlangElementKind.View,
            ["x"] = EmlangElementKind.Error,
            ["err"] = EmlangElementKind.Error,
            ["exception"] = EmlangElementKind.Error,
        };

    public static EmlangBoard Read(string yaml)
    {
        List<Dictionary<object, object>> documents;
        try
        {
            documents = Documents(yaml);
        }
        catch (YamlException e)
        {
            throw new EmlangFormatException($"not parseable as YAML: {e.Message}");
        }

        if (documents.Count == 0) throw new EmlangFormatException("the file was empty");

        var withSlices = documents.Where(x => x.ContainsKey("slices")).ToList();
        if (withSlices.Count == 0)
        {
            throw new EmlangFormatException("an emlang file has a top-level `slices:` map");
        }

        var chapters = new List<EmlangChapter>();
        foreach (var document in withSlices)
        {
            // `slices:` with nothing under it is an empty document, not a malformed one
            if (document["slices"] is null) continue;

            if (document["slices"] is not Dictionary<object, object> slices)
            {
                throw new EmlangFormatException("`slices:` is not a map of slice names");
            }

            foreach (var (key, value) in slices)
            {
                var name = key.ToString() ?? string.Empty;
                chapters.Add(value switch
                {
                    null => new EmlangChapter(name, [], []),

                    // The short form: a slice that is only its steps
                    List<object> steps => new EmlangChapter(name, readSteps(name, steps), []),

                    Dictionary<object, object> chapter => new EmlangChapter(name, readSteps(name, chapter), readTests(name, chapter)),

                    _ => throw new EmlangFormatException(
                        $"slice '{name}' is neither a list of steps nor a map of `steps:`/`tests:`")
                });
            }
        }

        return new EmlangBoard(chapters);
    }

    /// <summary>
    /// Every YAML document in the text that holds a map, in order. A document holding only
    /// comments — the usual preamble before the first <c>---</c> — is skipped.
    /// </summary>
    internal static List<Dictionary<object, object>> Documents(string yaml)
    {
        var parser = new Parser(new StringReader(yaml));
        parser.Consume<YamlDotNet.Core.Events.StreamStart>();

        var documents = new List<Dictionary<object, object>>();
        while (parser.Accept<YamlDotNet.Core.Events.DocumentStart>(out _))
        {
            var document = Deserializer.Deserialize<object?>(parser);
            switch (document)
            {
                case Dictionary<object, object> map:
                    documents.Add(map);
                    break;
                case null:
                    break;
                default:
                    throw new EmlangFormatException("a YAML document in the file is not a map");
            }
        }

        return documents;
    }

    private static IReadOnlyList<EmlangStep> readSteps(string chapter, Dictionary<object, object> node)
    {
        if (!node.TryGetValue("steps", out var stepsNode) || stepsNode is null) return [];
        if (stepsNode is not List<object> items)
        {
            throw new EmlangFormatException($"slice '{chapter}' has a `steps:` that is not a list");
        }

        return readSteps(chapter, items);
    }

    private static IReadOnlyList<EmlangStep> readSteps(string chapter, List<object> items)
    {
        var steps = new List<EmlangStep>();
        foreach (var item in items)
        {
            if (item is not Dictionary<object, object> step)
            {
                throw new EmlangFormatException($"slice '{chapter}' has a step that is not a map");
            }

            var element = readElement(step)
                          ?? throw new EmlangFormatException(
                              $"slice '{chapter}' has a step with none of the element keys "
                              + "(t/c/e/v/x, trg/cmd/evt/err, or trigger/command/event/view/exception)");

            steps.Add(new EmlangStep(element.Kind, element.Actor, element.Label, element.Props)
            {
                Values = element.Values
            });
        }

        return steps;
    }

    private static IReadOnlyList<EmlangTest> readTests(string chapter, Dictionary<object, object> node)
    {
        if (!node.TryGetValue("tests", out var testsNode) || testsNode is null) return [];
        if (testsNode is not Dictionary<object, object> tests)
        {
            throw new EmlangFormatException($"slice '{chapter}' has a `tests:` that is not a map");
        }

        var result = new List<EmlangTest>();
        foreach (var (key, value) in tests)
        {
            var name = key.ToString() ?? string.Empty;
            var test = value switch
            {
                null => new Dictionary<object, object>(),
                Dictionary<object, object> map => map,
                _ => throw new EmlangFormatException($"slice '{chapter}' test '{name}' is not a map")
            };

            result.Add(new EmlangTest(name, readRefs(test, "given"), readRefs(test, "when"), readRefs(test, "then")));
        }

        return result;
    }

    private static IReadOnlyList<EmlangRef> readRefs(Dictionary<object, object> test, string section)
    {
        if (!test.TryGetValue(section, out var sectionNode) || sectionNode is not List<object> items) return [];

        var refs = new List<EmlangRef>();
        foreach (var item in items)
        {
            if (item is not Dictionary<object, object> reference) continue;
            if (readElement(reference) is { } element) refs.Add(element);
        }

        return refs;
    }

    private static EmlangRef? readElement(Dictionary<object, object> node)
    {
        EmlangElementKind? kind = null;
        var name = string.Empty;
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var (key, value) in node)
        {
            var keyText = key.ToString() ?? string.Empty;
            if (kind is null && Keys.TryGetValue(keyText, out var elementKind))
            {
                kind = elementKind;
                name = value?.ToString() ?? string.Empty;
            }
            else if (keyText == "props" && value is Dictionary<object, object> propsNode)
            {
                foreach (var (propKey, propValue) in propsNode)
                {
                    var propName = propKey.ToString() ?? string.Empty;
                    values[propName] = propValue;
                    props[propName] = Text(propValue);
                }
            }
        }

        if (kind is null) return null;

        var (actor, label) = split(name);
        return new EmlangRef(kind.Value, actor, label) { Props = props, Values = values };
    }

    /// <summary>A prop value as one line of text: a list joins its items, a map its entries.</summary>
    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        List<object> items => string.Join(", ", items.Select(Text)),
        Dictionary<object, object> map => string.Join(", ", map.Select(x => $"{x.Key}: {Text(x.Value)}")),
        _ => value.ToString() ?? string.Empty
    };

    private static (string actor, string label) split(string name)
    {
        var index = name.IndexOf('/');
        return index < 0
            ? (string.Empty, name.Trim())
            : (name[..index].Trim(), name[(index + 1)..].Trim());
    }
}

/// <summary>
/// A board, Playground model or ESDM document that cannot be read: not parseable, or not the shape the reader expects.
/// The message says what was wrong and ends with a line linking to its page in the Bobcat error reference
/// (bobcat#931).
/// </summary>
public sealed class EmlangFormatException : Exception
{
    /// <summary>
    /// This exception's page in the Bobcat error reference. Written out rather than taken from core's
    /// <c>Bobcat.Runtime.BobcatErrorReference</c>, which this package does not reference; the line it appends is the same.
    /// </summary>
    internal const string Page = "https://bobcat.jasperfx.net/errors/emlang-format-exception";

    public EmlangFormatException(string message) : base(message)
    {
        HelpLink = Page;
    }

    /// <summary>The message, with a last line linking to this exception's page in the error reference (bobcat#931).</summary>
    public override string Message
    {
        get
        {
            var message = base.Message;
            if (string.IsNullOrEmpty(HelpLink)) return message;

            var line = "See " + HelpLink;
            if (message.EndsWith(line, StringComparison.Ordinal)) return message;

            return message.Length == 0 ? line : message.TrimEnd() + Environment.NewLine + line;
        }
    }
}
