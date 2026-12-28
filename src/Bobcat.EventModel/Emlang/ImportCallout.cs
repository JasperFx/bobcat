using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Bobcat.EventModel.Emlang;

/// <summary>
/// bobcat#454. The stable codes an <see cref="ImportCallout"/> carries, for tooling such as Stoat
/// (JasperFx/stoat#91) to group the import's guesses and explain them. The message may be reworded;
/// a code is not, and codes are only ever added. Mirrors Wolverine's <c>ScaffoldNoticeCodes</c>.
/// </summary>
public static class ImportCalloutCodes
{
    /// <summary>The slice was inferred to start a stream: no example gives it an earlier event there.</summary>
    public const string InferredStreamStart = "inferred-stream-start";

    /// <summary>The slice was inferred to decide against an aggregate whose events its examples give first.</summary>
    public const string InferredAgainst = "inferred-against";

    /// <summary>The slice draws on several streams: several <c>[WriteModel]</c> streams, or a DCB decider.</summary>
    public const string SeveralStreams = "several-streams";

    /// <summary>
    /// The slice was inferred to decide against an aggregate, but the only evidence is events no
    /// imported slice emits, typically from a chapter that was not imported. It may really start the
    /// stream (CritterCrush's RequestHomeCheck).
    /// </summary>
    public const string StreamStartFromUnimportedChapter = "stream-start-from-unimported-chapter";

    /// <summary>The slice appends to a stream, and no example says whether it starts it, so it is assumed to append.</summary>
    public const string StreamStartUnknown = "stream-start-unknown";

    /// <summary>No aggregate could be declared or inferred for the command.</summary>
    public const string MissingAggregate = "missing-aggregate";

    /// <summary>
    /// <c>--aggregate Slice=Type</c> says the slice decides against a stream its examples alone would have it start
    /// (no example gives it an earlier event there). The override wins, so the slice appends (bobcat#889);
    /// <c>--starts-stream Slice=Type</c> says it starts the stream instead.
    /// </summary>
    public const string StreamStartOverridden = "stream-start-overridden";

    // The board's own shape (bobcat#847): the Emlang Project's lint rules, under the same names, so a board
    // that `emlang lint` would warn about is called out by the import that reads it. None has a flag:
    // each is settled on the board.

    /// <summary>A command slice emits no event and raises no exception: nothing says what the command does.</summary>
    public const string CommandWithoutEvent = "command-without-event";

    /// <summary>A view slice consumes no event: no event precedes the read model anywhere on the board.</summary>
    public const string ViewWithoutEvent = "view-without-event";

    /// <summary>An exception step with no command before it in its chapter, so no slice to attach it to.</summary>
    public const string OrphanException = "orphan-exception";

    /// <summary>
    /// A screen (trigger) that triggers no command: no command comes after it in its chapter, or another screen followed
    /// it and no later command in its lane took it (bobcat#896).
    /// </summary>
    public const string TriggerWithoutCommand = "trigger-without-command";

    /// <summary>
    /// A command with no screen right before it was triggered by the last screen in its lane (its actor) earlier in
    /// the chapter (bobcat#896). <c>slice</c> names the command's slice and <c>chapters</c> the chapter.
    /// </summary>
    public const string TriggerInherited = "trigger-inherited";

    /// <summary>
    /// An event step no command precedes in its chapter (it comes first, or after a screen with no command between),
    /// no example produces and no view consumes, so no slice to attach it to (bobcat#891). <c>slice</c> is empty and
    /// <c>chapters</c> names the chapter.
    /// </summary>
    public const string OrphanEvent = "orphan-event";

    /// <summary>
    /// An event step no command precedes in its chapter was attached to the slice whose example produces it: the
    /// example acts with the slice's command and expects the event (bobcat#891). Settled on the board.
    /// </summary>
    public const string EventAttachedFromExample = "event-attached-from-example";

    /// <summary>
    /// <c>--chapter</c> left out the chapter that first names a command or view an imported chapter repeats. A whole
    /// import folds the repeat into that chapter's slice, so it was not imported here (bobcat#890); <c>chapters</c>
    /// names the chapter that declares it. Import that chapter to declare it.
    /// </summary>
    public const string SliceFromUnimportedChapter = "slice-from-unimported-chapter";

    /// <summary>
    /// An example gives a text field an empty value beside others with one, so it was kept as <c>""</c> (bobcat#1022).
    /// The board's export writes a field nobody filled in the same way, so the import asks. <c>slice</c> and
    /// <c>examples</c> name the example.
    /// </summary>
    public const string EmptyExampleValue = "empty-example-value";

    /// <summary>
    /// An example acts and its <c>then</c> is empty, so it was read as "the act succeeds and emits nothing"
    /// (bobcat#1023). An example nobody finished looks the same, so the import asks.
    /// </summary>
    public const string NothingEmittedAssumed = "nothing-emitted-assumed";

    /// <summary>An example acts and states no outcome the import can read, so its specification asserts nothing (bobcat#1023).</summary>
    public const string ExampleWithoutOutcome = "example-without-outcome";

    // The spec project and the application it runs against (bobcat: import writes the spec project).
    // These are about the project, not a slice, so their Slice is empty and File names what they are about.

    /// <summary>A spec project file (.csproj, global.json, AssemblyAttributes.cs) already exists and was kept, never overwritten.</summary>
    public const string SpecProjectFileKept = "spec-project-file-kept";

    /// <summary>The existing spec project references nothing that provides a package the generated specifications need.</summary>
    public const string SpecProjectMissingReference = "spec-project-missing-reference";

    /// <summary>The existing spec project declares no <c>[assembly: EventModelName]</c>, so its slices cannot join the application's model.</summary>
    public const string SpecProjectMissingEventModelName = "spec-project-missing-event-model-name";

    /// <summary>The global.json that governs the spec project does not put <c>dotnet test</c> on Microsoft.Testing.Platform.</summary>
    public const string GlobalJsonMissingTestRunner = "global-json-missing-test-runner";

    /// <summary>The repository manages package versions centrally, so the versions the spec project needs go in Directory.Packages.props.</summary>
    public const string CentralPackageVersions = "central-package-versions";

    /// <summary>The spec project is not in the solution beside it.</summary>
    public const string SpecProjectNotInSolution = "spec-project-not-in-solution";

    /// <summary>No single application project was found, so the spec project has no ProjectReference to it.</summary>
    public const string AppProjectNotFound = "app-project-not-found";

    /// <summary>The application declares no public <c>Program</c>, which Alba needs to start it.</summary>
    public const string AppProgramNotPublic = "app-program-not-public";

    /// <summary>The application does not end with <c>RunJasperFxCommands(args)</c>, so <c>wolverine scaffold</c> and the codegen commands cannot run.</summary>
    public const string AppMissingRunJasperFxCommands = "app-missing-run-jasperfx-commands";

    /// <summary>The application references no WolverineFx.RuntimeCompilation, so a TypeLoadMode.Dynamic host fails to start.</summary>
    public const string AppMissingRuntimeCompilation = "app-missing-runtime-compilation";

    // The additive re-import (import-additive-merge): what a run without --force added to a file that
    // already existed, and what it could not place. These name the File they are about; a merged slice
    // or specification also names its Slice, and a merged or differing type its Type.

    /// <summary>A slice the board has and no definition declared was added to the end of an existing definition's <c>Configure</c>.</summary>
    public const string MergedSliceDeclaration = "merged-slice-declaration";

    /// <summary>An aggregate a merged slice names, and no definition declared, was declared beside it.</summary>
    public const string MergedAggregateDeclaration = "merged-aggregate-declaration";

    /// <summary>A stub type the board names and the project did not declare was added to an existing stub file.</summary>
    public const string MergedType = "merged-type";

    /// <summary>A specification for an example with none was added to the existing class bound to its feature.</summary>
    public const string MergedSpec = "merged-spec";

    /// <summary>A <c>global using</c> the specifications need was added to an existing GlobalUsings.cs.</summary>
    public const string MergedUsing = "merged-using";

    /// <summary>
    /// A type the project declares lacks a member the board names, or types it differently. The type was left alone.
    /// <b>No longer raised since Bobcat 1.2 (bobcat#851)</b>: the difference is reported per field as
    /// <see cref="FieldDiffersFromBoard"/>, and a missing field is appended where the type is still a stub
    /// (<see cref="MergedField"/>). The code stays, because codes are never removed.
    /// </summary>
    public const string TypeDiffersFromBoard = "type-differs-from-board";

    /// <summary>
    /// The board gives an existing type a field no declaration of it has, and the type is still the stub the
    /// import wrote (a positional record, or a class of settable properties), so the member was appended to it
    /// (bobcat#851). <see cref="ImportCallout.Type"/> and <see cref="ImportCallout.Field"/> name it.
    /// </summary>
    public const string MergedField = "merged-field";

    /// <summary>
    /// A <c>model.Shape&lt;T&gt;()</c> statement declaring a type's fields was added at the end of a definition's
    /// <c>Configure</c>, because the board declares the type's fields and no definition did (bobcat#851).
    /// </summary>
    public const string MergedShape = "merged-shape";

    /// <summary>
    /// A field the board names is typed differently in the code, or is missing from a type that is no longer a
    /// stub. Report only: the code is the correction, so nothing was changed (bobcat#851).
    /// </summary>
    public const string FieldDiffersFromBoard = "field-differs-from-board";

    /// <summary>
    /// A stub declares a field the board does not give its type, because the board removed it or because it was
    /// added by hand. Report only: nothing is ever removed (bobcat#851).
    /// </summary>
    public const string FieldRemovedOnBoard = "field-removed-on-board";

    /// <summary>
    /// The board gives an existing slice roles no declaration of it says (an event it emits, a message it
    /// publishes, an event it is on, what it reads, produces or projects), so a statement reopening the slice by
    /// name, <c>model.Slice("X").Emits&lt;E&gt;()</c>, was added at the end of the definition's <c>Configure</c>.
    /// A rule, a question (bobcat#575) and an example's specification link (bobcat#1024) are added the same way.
    /// The slice's own declaration was left alone. <see cref="ImportCallout.Roles"/> lists what was added.
    /// </summary>
    public const string MergedSliceRoles = "merged-slice-roles";

    /// <summary>
    /// The board gives a slice a role no declaration of it says, and the re-import could not add it: the slice
    /// is declared in a file other than its chapter's definition. Nothing was changed.
    /// </summary>
    public const string SliceDiffersFromBoard = "slice-differs-from-board";

    /// <summary>
    /// The board's aggregate for an existing slice (what it decides against, which stream it starts) is not
    /// what its declaration says. Report only: the declaration was left alone.
    /// </summary>
    public const string SliceAggregateDiffers = "slice-aggregate-differs";

    /// <summary>The board's trigger for an existing slice (its label or kind) is not what its declaration says. Report only.</summary>
    public const string SliceTriggerDiffers = "slice-trigger-differs";

    /// <summary>The board's pattern for an existing slice (command, view, automation, translation) is not what its declaration says. Report only.</summary>
    public const string SlicePatternDiffers = "slice-pattern-differs";

    /// <summary>
    /// A declaration says a role the board no longer gives the slice, or never did: a role added by hand looks
    /// the same. Report only: nothing is ever removed.
    /// </summary>
    public const string SliceRoleRemovedOnBoard = "slice-role-removed-on-board";

    /// <summary>
    /// A definition declares a slice the board does not have, because the board removed it or because it was
    /// declared by hand. Report only: nothing is ever removed.
    /// </summary>
    public const string SliceRemovedOnBoard = "slice-removed-on-board";

    /// <summary>
    /// A definition declares slices of a chapter the board file does not have at all (bobcat#1025): the chapter is kept
    /// in another board file, or the board dropped it, and the import can't tell which. One callout per chapter, with
    /// no <see cref="ImportCallout.Fix"/>; <see cref="ImportCallout.Chapters"/> names it. Nothing was changed.
    /// </summary>
    public const string ChapterNotOnBoard = "chapter-not-on-board";

    /// <summary>
    /// A type the board names was left out of the stub file the import wrote, because another file in the project
    /// already declares it (bobcat#888). <see cref="ImportCallout.Type"/> names it and <see cref="ImportCallout.File"/>
    /// the file that declares it. When that declaration is in another namespace, such as another chapter's, the files
    /// the import writes that name the type get a <c>using</c> for it.
    /// </summary>
    public const string TypeDeclaredElsewhere = "type-declared-elsewhere";

    /// <summary>
    /// A slice was left out of the definition the import wrote, because another definition in the project already
    /// declares it. <see cref="ImportCallout.File"/> names that definition's file.
    /// </summary>
    public const string SliceDeclaredElsewhere = "slice-declared-elsewhere";

    /// <summary>An existing file does not parse, so nothing was merged into it.</summary>
    public const string MergeSkippedUnparseable = "merge-skipped-unparseable";

    /// <summary>The namespace, definition class, <c>Configure</c> method or feature class the merge inserts into is not in the file.</summary>
    public const string MergeSkippedNoInsertionPoint = "merge-skipped-no-insertion-point";

    /// <summary>More than one place in the file could take the addition, so none was chosen.</summary>
    public const string MergeSkippedAmbiguous = "merge-skipped-ambiguous";

    /// <summary>
    /// <c>--strong-typed-ids</c> was asked for and one aggregate keeps a primitive identity, because the
    /// model already names a type <c>{Aggregate}Id</c> (bobcat#512). Writing both would be two types of
    /// one name in one namespace.
    /// </summary>
    public const string StrongTypedIdNameTaken = "strong-typed-id-name-taken";

    /// <summary>
    /// <c>--strong-typed-ids</c> was asked for and one aggregate keeps primitive identity members, because the model
    /// marks several <c>idAttribute</c>s on it: a compound identity (bobcat#898). The event stores key a stream by one
    /// <c>Guid</c> or <c>string</c>, so which member, or which key derived from them, identifies the stream is the
    /// user's decision. <c>type</c> names the aggregate; the message names the members.
    /// </summary>
    public const string CompoundIdentity = "compound-identity";
}

/// <summary>
/// bobcat#454. One guess the import made about a slice, or a gap it found, in a form a tool can read:
/// what it is about, a stable <see cref="Code"/>, the evidence it was drawn from, and the
/// <c>import-event-model</c> flag that settles it.
/// </summary>
/// <param name="Slice">The slice's name.</param>
/// <param name="Code">One of <see cref="ImportCalloutCodes"/>.</param>
/// <param name="Aggregates">The aggregates it is about, in the order the message names them.</param>
/// <param name="Message">The sentence the report and the generated definition say.</param>
/// <param name="Override">
/// The flag that states the answer outright and silences the callout (<c>--aggregate Slice=Type</c>,
/// <c>--starts-stream Slice=Type</c>); null when no flag settles it, such as a decision that needs a
/// DCB decider.
/// </param>
public sealed record ImportCallout(string Slice, string Code, IReadOnlyList<string> Aggregates, string Message, string? Override)
{
    /// <summary>The events the guess was drawn from.</summary>
    public IReadOnlyList<string> Events { get; init; } = [];

    /// <summary>The examples (tests) the guess was drawn from, by name.</summary>
    public IReadOnlyList<string> Examples { get; init; } = [];

    /// <summary>The chapters the evidence came from that were not imported, for <see cref="ImportCalloutCodes.StreamStartFromUnimportedChapter"/>, or the chapter a callout is about.</summary>
    public IReadOnlyList<string> Chapters { get; init; } = [];

    /// <summary>The file a project-level callout is about (a .csproj, global.json or Program.cs); null for a slice's callout.</summary>
    public string? File { get; init; }

    /// <summary>The exact line, package or command that settles a project-level callout; null when the message says it all.</summary>
    public string? Fix { get; init; }

    /// <summary>The type a merge callout is about (<c>merged-type</c>, <c>merged-field</c>, <c>field-differs-from-board</c>); null otherwise.</summary>
    public string? Type { get; init; }

    /// <summary>The field of <see cref="Type"/> a merge callout is about (<c>merged-field</c>, <c>field-differs-from-board</c>, <c>field-removed-on-board</c>); null otherwise.</summary>
    public string? Field { get; init; }

    /// <summary>
    /// The slice roles a merge callout is about, each as <c>Verb(Name)</c>, e.g. <c>Emits(AppointmentNoShowRecorded)</c>:
    /// the roles added (<c>merged-slice-roles</c>), missing (<c>slice-differs-from-board</c>) or no longer on the
    /// board (<c>slice-role-removed-on-board</c>). Empty otherwise.
    /// </summary>
    public IReadOnlyList<string> Roles { get; init; } = [];
}

/// <summary>A file <c>import-event-model</c> wrote, or kept because it already exists.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Mode">
/// <c>write</c>; <c>merge</c> when it existed and the re-import added to it; or <c>kept</c> when it existed,
/// <c>--force</c> was not given and there was nothing to add.
/// </param>
public sealed record ImportedFile(string Path, string Mode);

/// <summary>bobcat#454: the machine-readable form of an import, which <c>import-event-model --json</c> writes.</summary>
public static class ImportJson
{
    /// <summary>
    /// The import as JSON: the model, every callout with its code, evidence and override, the text
    /// report, and every file with how it was written. Written with <see cref="Utf8JsonWriter"/>, so no
    /// reflection.
    /// </summary>
    public static string Write(string model, IReadOnlyList<ImportCallout> callouts, IReadOnlyList<string> report,
        IReadOnlyList<ImportedFile>? files = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("model", model);

            json.WriteStartArray("callouts");
            foreach (var callout in callouts)
            {
                json.WriteStartObject();
                json.WriteString("slice", callout.Slice);
                json.WriteString("code", callout.Code);
                strings(json, "aggregates", callout.Aggregates);
                json.WriteString("message", callout.Message);

                json.WriteStartObject("evidence");
                strings(json, "events", callout.Events);
                strings(json, "examples", callout.Examples);
                if (callout.Chapters.Count > 0) strings(json, "chapters", callout.Chapters);
                json.WriteEndObject();

                if (callout.Override is not null) json.WriteString("override", callout.Override);
                if (callout.File is not null) json.WriteString("file", callout.File);
                if (callout.Fix is not null) json.WriteString("fix", callout.Fix);
                if (callout.Type is not null) json.WriteString("type", callout.Type);
                if (callout.Field is not null) json.WriteString("field", callout.Field);
                if (callout.Roles.Count > 0) strings(json, "roles", callout.Roles);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            strings(json, "report", report);

            json.WriteStartArray("files");
            foreach (var file in files ?? [])
            {
                json.WriteStartObject();
                json.WriteString("path", file.Path);
                json.WriteString("mode", file.Mode);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void strings(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (var value in values) json.WriteStringValue(value);
        json.WriteEndArray();
    }
}
