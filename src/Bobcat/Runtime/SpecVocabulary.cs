using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bobcat.Runtime;

/// <summary>
/// The step helpers a spec project can call (bobcat#552): the project's own, and those of every
/// vocabulary it references. Storyteller's <c>dump-fixtures</c>. <c>bobcat vocabulary</c> prints it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Written the way the spec manifest is.</b> The generator reads the helpers at compile time, from
/// their attributes and signatures, and bakes the document into the spec assembly. A listing sets
/// <see cref="PathVariable"/> beside <c>--list-tests</c> and the generated module initializer writes it
/// there: the one request that reaches code Bobcat owns in a projected suite's process without running
/// a test. Nothing is written unless something asked.
/// </para>
/// <para>
/// <b>The document is the generator's, as JSON.</b> The generator hands over text and this type only
/// writes it, so a field a newer generator adds needs nothing here, and a reader that predates the field
/// ignores it.
/// </para>
/// </remarks>
/// <param name="Suite">The spec assembly the catalogue was read for.</param>
/// <param name="Helpers">Every helper, the project's own first, then by class, keyword and text.</param>
public sealed record SpecVocabulary(string Suite, IReadOnlyList<VocabularyHelper> Helpers)
{
    /// <summary>
    /// Set this to a file path and the suite writes its vocabulary there. Read once, by the suite's
    /// generated module initializer.
    /// </summary>
    public const string PathVariable = "BOBCAT_LIST_VOCABULARY";

    /// <summary>A helper declared in the spec project's own compilation.</summary>
    public const string ProjectSource = "project";

    /// <summary>A helper from a referenced assembly: a shared vocabulary.</summary>
    public const string ReferenceSource = "reference";

    /// <summary>A helper whose text is its step attribute's template.</summary>
    public const string StepKind = "step";

    /// <summary>
    /// A scenario vocabulary method that writes its own sentence when it runs, such as
    /// WolverineFx.Bobcat's <c>GivenEvents</c>. Its text is its name as words.
    /// </summary>
    public const string VocabularyKind = "vocabulary";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private static Assembly? _writtenBy;
    private static readonly object _gate = new();

    public string ToJson() => JsonSerializer.Serialize(this, _json);

    public static SpecVocabulary? FromJson(string json) => JsonSerializer.Deserialize<SpecVocabulary>(json, _json);

    /// <summary>Read a vocabulary a suite wrote.</summary>
    public static SpecVocabulary Read(string path)
        => FromJson(File.ReadAllText(path))
           ?? throw new InvalidOperationException($"'{path}' is not a Bobcat vocabulary.");

    /// <summary>The path a caller asked for a vocabulary at, or null when nobody did.</summary>
    public static string? RequestedPath()
        => Environment.GetEnvironmentVariable(PathVariable) is { Length: > 0 } path ? path : null;

    /// <summary>
    /// Write <paramref name="json"/> if, and only if, something asked. Called from generated code;
    /// <paramref name="json"/> is not evaluated unless it is written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It cannot fail the suite</b>, for <see cref="SpecManifest.WriteIfRequested(Func{SpecManifest})"/>'s
    /// reason: a test run that collapsed because a listing could not be saved would be a far worse bug
    /// than a listing that did not arrive.
    /// </para>
    /// <para>
    /// <b>The entry assembly's catalogue wins.</b> A spec assembly's catalogue already holds every helper
    /// of the assemblies it references, so when a referenced assembly carries a catalogue of its own (a
    /// shared base class library with specifications in it) the host's is the one kept, whichever
    /// initializer ran first.
    /// </para>
    /// </remarks>
    public static bool WriteIfRequested(Assembly from, Func<string> json) => WriteIfRequested(from, json, Console.Error);

    internal static bool WriteIfRequested(Assembly from, Func<string> json, TextWriter errors)
    {
        var path = RequestedPath();
        if (path is null) return false;

        lock (_gate)
        {
            if (_writtenBy is not null && !ReferenceEquals(from, Assembly.GetEntryAssembly())) return false;

            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.WriteAllText(path, json());
                _writtenBy = from;
                return true;
            }
            catch (Exception e)
            {
                errors.WriteLine($"Bobcat could not write its vocabulary to '{path}': {e.Message}");
                return false;
            }
        }
    }

    /// <summary>Forget that this process wrote a vocabulary. Test-only.</summary>
    internal static void Reset()
    {
        lock (_gate) _writtenBy = null;
    }
}

/// <summary>One step helper in a <see cref="SpecVocabulary"/>.</summary>
/// <param name="Id">
/// The helper's full signature, which is unique among overloads:
/// <c>Shipping.OrderSteps.AnOrderFor(string, int)</c>. What a results file's step names as its
/// <c>helper</c>, so a run's timings join the catalogue exactly.
/// </param>
/// <param name="Keyword">
/// Given, When or Then, or empty for a step that spells none. A <c>[Check]</c> reads as Then.
/// </param>
/// <param name="Text">
/// For a <see cref="SpecVocabulary.StepKind"/> helper, the template its attribute declares, placeholders
/// and all (<c>an order for {customer}</c>). For a <see cref="SpecVocabulary.VocabularyKind"/> one, its
/// name after the keyword as words (<c>events</c>): its sentence is written from its arguments when it
/// runs, so there is no template to show.
/// </param>
/// <param name="Class">The class the helper is declared on, fully qualified.</param>
/// <param name="Method">The method's name.</param>
public sealed record VocabularyHelper(string Id, string Keyword, string Text, string Class, string Method)
{
    /// <summary><see cref="SpecVocabulary.StepKind"/> or <see cref="SpecVocabulary.VocabularyKind"/>.</summary>
    public string Kind { get; init; } = SpecVocabulary.StepKind;

    /// <summary>The call as it is written: <c>GivenEvents&lt;TAggregate&gt;(object id, params object[] events)</c>.</summary>
    public string Signature { get; init; } = "";

    /// <summary>The return type, or null for <c>void</c>.</summary>
    public string? Returns { get; init; }

    public IReadOnlyList<VocabularyParameter> Parameters { get; init; } = [];

    /// <summary>The method's own type parameters, or null when it has none.</summary>
    public IReadOnlyList<string>? TypeParameters { get; init; }

    /// <summary>
    /// The Event Model roles the helper declares with <c>[EventModelRole]</c>, each with the parameter
    /// or type parameter it reads the type from. Null when it declares none.
    /// </summary>
    public IReadOnlyList<VocabularyRole>? Roles { get; init; }

    /// <summary>
    /// What kind of act the helper is, from <c>[EventModelAct]</c>: an <c>ActKind</c> member's name, or
    /// <c>Act</c> when the attribute states no kind. Null when the helper is not declared an act.
    /// </summary>
    public string? Act { get; init; }

    /// <summary>How the act reaches the application, from <c>[EventModelTrigger]</c>: an <c>ActTrigger</c> member's name.</summary>
    public string? Trigger { get; init; }

    /// <summary>What the helper expects, from <c>[EventModelOutcome]</c>: an <c>OutcomeKind</c> member's name.</summary>
    public string? Outcome { get; init; }

    /// <summary><see cref="SpecVocabulary.ProjectSource"/> or <see cref="SpecVocabulary.ReferenceSource"/>.</summary>
    public string Source { get; init; } = SpecVocabulary.ProjectSource;

    /// <summary>The assembly that declares the helper.</summary>
    public string? Assembly { get; init; }

    /// <summary>True for a static helper, which is called on its class rather than on an instance.</summary>
    public bool? Static { get; init; }

    /// <summary>
    /// How many call sites in the spec project call the helper. Counted by the compiler, so it needs
    /// no run; a call made from a referenced assembly is not seen.
    /// </summary>
    public int Calls { get; init; }

    /// <summary>
    /// How many test methods call the helper directly. A helper only another helper calls has calls
    /// and no specs.
    /// </summary>
    public int Specs { get; init; }
}

/// <summary>One parameter of a <see cref="VocabularyHelper"/>.</summary>
/// <param name="Name">The parameter's name, which is what a step template's placeholder binds to.</param>
/// <param name="Type">Its type, fully qualified, with C#'s keywords for the built-in types.</param>
public sealed record VocabularyParameter(string Name, string Type)
{
    /// <summary><c>params</c>, <c>ref</c>, <c>out</c> or <c>in</c>; null for an ordinary parameter.</summary>
    public string? Modifier { get; init; }

    /// <summary>True when the parameter has a default and may be left out.</summary>
    public bool? Optional { get; init; }
}

/// <summary>An Event Model role a helper declares.</summary>
/// <param name="Role">The <c>SliceRole</c> member's name.</param>
/// <param name="From">The parameter or type parameter the role's type is read from.</param>
public sealed record VocabularyRole(string Role, string From);
