using System.Text;
using JasperFx.CodeGeneration;

namespace Bobcat.EventModel;

/// <summary>
/// Writes an imported event model out as <b>C#</b> (issue #405): one field-less stub record per
/// command, event, aggregate and view on the board, plus one <c>EventModelDefinition</c> that
/// declares the slices through the JasperFx.Events fluent API.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why C# and not YAML.</b> jasperfx#955 settled that YAML is not an authoring syntax: the only
/// YAML Bobcat reads is the Event Modeling platform's own, on import. So an import no longer
/// produces a file to hand-edit — it produces the code the design starts from, which specs can be
/// written against immediately and which a Wolverine <c>scaffold</c> command can later fill in.
/// The imported model is red until the behaviour exists, and that is the point.
/// </para>
/// <para>
/// <b>A stub carries only the fields the board names, plus an <c>Id</c> where it names no identity.</b>
/// When a step declares props (<c>email: string</c>) or a test gives an element example values, the
/// stub is a positional record of exactly those fields, typed from the declaration or inferred from
/// the sample, and <c>string</c> when neither says more (issue #422). A command, aggregate or read
/// model whose model marks no identity also gets <c>Guid Id</c> (bobcat#438): that is Wolverine's own
/// naming convention, so a generated specification can address the stream and a handler's
/// <c>[WriteModel]</c> resolves it with nothing declared. Events get no invented fields.
/// </para>
/// <para>
/// <b>One file per slice, in a folder and namespace per chapter</b> (bobcat#441, see
/// <see cref="ModelLayout"/>). The definition stays one file in the root namespace.
/// </para>
/// <para>
/// <b>Everything goes through <see cref="ISourceWriter"/></b>, the same rule Wolverine's
/// <c>scaffold</c> command follows. That is what jasperfx#956's whitespace fixes are for: no blank
/// line before a closing brace, <c>END</c> only as a whole directive, and backticks for double
/// quotes. Hand-rolled string building is how generated code acquires the stray blank lines nobody
/// can explain.
/// </para>
/// <para>
/// <b>Declared by name, not by type, wherever the board only has a name.</b> Every fluent role
/// method has a string overload, and a string becomes a <c>TypeDescriptor(name, name, "")</c> whose
/// empty assembly makes the merge compare by <c>Name</c> — which is exactly how a declared slice
/// folds into the derived one once the real type exists. The generated definition therefore uses
/// <c>typeof</c>-free string overloads for the roles and <c>&lt;T&gt;</c> only where this writer
/// emitted the stub itself and so knows the type will compile.
/// </para>
/// </remarks>
public static class CSharpModelWriter
{
    /// <summary>What <see cref="Write"/> produced: the stub files and the definition file.</summary>
    /// <param name="StubFiles">
    /// The stubs, one file per slice in a folder per chapter (bobcat#441), each path relative to the
    /// output directory: <c>Features/{Chapter}/{Slice}.cs</c> holds the slice's command (or read
    /// model) and the events it emits, and a type no slice produces gets a file of its own. This is
    /// the file <c>wolverine scaffold</c> adds the handler to, so a command and its handler end up
    /// side by side rather than in one list nobody wants to work in.
    /// </param>
    /// <param name="Definition">The <c>EventModelDefinition</c> subclass, one file in the root namespace.</param>
    /// <param name="StubCount">How many stub types were written.</param>
    /// <param name="Layout">Where each type went, for anything that has to <c>using</c> it.</param>
    public sealed record Output(IReadOnlyList<GeneratedFile> StubFiles, string Definition, int StubCount, ModelLayout Layout)
    {
        /// <summary>
        /// bobcat#448: with <c>perChapter</c>, one <c>EventModelDefinition</c> per chapter, each beside its
        /// chapter's stubs (<c>Features/{Chapter}/{Chapter}Model.cs</c>) and a root one for slices with no
        /// chapter; <see cref="Definition"/> is then empty. Empty for a single definition.
        /// </summary>
        public IReadOnlyList<GeneratedFile> DefinitionFiles { get; init; } = [];

        /// <summary>
        /// The strong-typed identifiers written for this model (bobcat#512), and what each could not
        /// type. Empty without <c>--strong-typed-ids</c>. The structs themselves are an ordinary entry
        /// in <see cref="StubFiles"/> (<c>Identities.cs</c>), so the additive re-import adds a new one
        /// to an existing file and never touches one somebody edited.
        /// </summary>
        public StrongTypedIds Identities { get; init; } = StrongTypedIds.None;

        /// <summary>
        /// Every type written with its members (bobcat#851): the stubs, the streams the specifications need,
        /// and the nested records a <c>Custom</c> field with subfields became — what the definition declares
        /// with <c>model.Shape&lt;T&gt;()</c> and <see cref="ImportedModelMapper"/> puts on the descriptor, so
        /// the two cannot disagree about a field.
        /// </summary>
        public IReadOnlyList<WrittenShape> Shapes { get; init; } = [];
    }

    /// <summary>One type the import wrote, with its members and the namespace it was declared in (bobcat#851).</summary>
    public sealed record WrittenShape(string Type, IReadOnlyList<StubField> Fields, string Namespace)
    {
        /// <summary>The stub this nested record was written beside, or null for a stub of its own.</summary>
        public string? Owner { get; init; }
    }

    public static Output Write(ImportedEventModel model, string? namespaceName = null)
        => Write(model, namespaceName, null);

    /// <summary>
    /// What specifications generated from the model (bobcat#423) need of the stubs beyond the
    /// model's own: the streams they arrange events on, and the documents they load by id.
    /// </summary>
    /// <param name="Streams">
    /// Each becomes a stream type, <c>public class Order { public Guid Id { get; set; } }</c>, unless
    /// the model already stubs it.
    /// </param>
    /// <param name="Documents">Each read model loaded by id, which gains a <c>Guid Id</c> when it names none.</param>
    /// <param name="Elements">
    /// Each command, event or view an example names that no slice does, such as an event a test
    /// arranges from another part of the model; stubbed like any other, with the fields it is given.
    /// </param>
    /// <param name="Fields">Fields an example names that the model's hints never reached, by stub.</param>
    public sealed record StubAdditions(IReadOnlyList<string> Streams, IReadOnlyList<string> Documents,
        IReadOnlyList<string>? Elements = null, IReadOnlyDictionary<string, IReadOnlyList<StubField>>? Fields = null);

    /// <inheritdoc cref="Write(ImportedEventModel, string?)"/>
    /// <param name="additions">What generated specifications need of the stubs; nothing when null.</param>
    public static Output Write(ImportedEventModel model, string? namespaceName, StubAdditions? additions)
        => Write(model, namespaceName, additions, perChapter: false);

    /// <inheritdoc cref="Write(ImportedEventModel, string?, StubAdditions?)"/>
    /// <param name="perChapter">
    /// One definition per chapter (bobcat#448), with the chapter and the chapter's dominant aggregate
    /// said once at the top (<c>model.InChapter</c>, <c>model.ForAggregate&lt;T&gt;()</c>) and no <c>Name</c>,
    /// so every chapter joins the application's model (jasperfx#992).
    /// </param>
    public static Output Write(ImportedEventModel model, string? namespaceName, StubAdditions? additions, bool perChapter)
        => Write(model, namespaceName, additions, perChapter, strongTypedIds: false);

    /// <inheritdoc cref="Write(ImportedEventModel, string?, StubAdditions?, bool)"/>
    /// <param name="strongTypedIds">
    /// Give each aggregate a strong-typed identifier (bobcat#512): <c>readonly record struct OrderId(Guid
    /// Value)</c> in <c>Identities.cs</c>, every <c>Id</c> and <c>{Aggregate}Id</c> member that addresses
    /// that stream typed with it, and <c>.IdentifiedBy&lt;OrderId&gt;()</c> on the aggregate's
    /// declaration. Off by default: an undeclared identity is a <see cref="Guid"/>, and typing one is a
    /// modelling choice no board expresses.
    /// </param>
    public static Output Write(ImportedEventModel model, string? namespaceName, StubAdditions? additions, bool perChapter,
        bool strongTypedIds)
        => Write(model, namespaceName, additions, perChapter,
            strongTypedIds ? StrongTypedIds.For(model, StubNames(model)) : StrongTypedIds.None);

    /// <inheritdoc cref="Write(ImportedEventModel, string?, StubAdditions?, bool, bool)"/>
    /// <param name="identities">
    /// The strong-typed identifiers to write, already decided — what a caller that has also handed them
    /// to the spec writer (in the Wolverine repo since bobcat#744) passes, so the stubs and the specifications cannot be written against
    /// two different answers.
    /// </param>
    public static Output Write(ImportedEventModel model, string? namespaceName, StubAdditions? additions, bool perChapter,
        StrongTypedIds identities)
        => Write(model, namespaceName, additions, perChapter, identities, DefaultCommandName);

    /// <summary>The command the files' headers name when the caller names none (bobcat#894).</summary>
    public const string DefaultCommandName = "bobcat import-event-model";

    /// <inheritdoc cref="Write(ImportedEventModel, string?, StubAdditions?, bool, StrongTypedIds)"/>
    /// <param name="commandName">
    /// The command named in each written file's header, <c>// Imported from … by `{commandName}`.</c> (bobcat#894):
    /// <c>critterstack import-event-model</c> when critterstack runs the import. A re-import recognises the
    /// header whichever command wrote it.
    /// </param>
    public static Output Write(ImportedEventModel model, string? namespaceName, StubAdditions? additions, bool perChapter,
        StrongTypedIds identities, string commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName)) commandName = DefaultCommandName;

        var ns = namespaceName
                 ?? (string.IsNullOrWhiteSpace(model.Namespace) ? null : model.Namespace)
                 ?? Identifiers.Sanitize(model.Model);

        var stubs = StubNames(model)
            .Concat(additions?.Elements ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var streams = (additions?.Streams ?? [])
            .Where(x => !stubs.Contains(x, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var documents = (additions?.Documents ?? []).ToHashSet(StringComparer.Ordinal);

        var extra = additions?.Fields ?? new Dictionary<string, IReadOnlyList<StubField>>();
        var layout = Layout(model, ns, additions);

        var ids = identities;

        // An identity type IS a type of that name, so a stub of the same name would be a second
        // declaration of it. StrongTypedIds skips an aggregate whose id name the MODEL takes; this
        // catches the same collision with a type only an example names, where the identity wins
        // because the stubs and the definition are already written against it.
        if (ids.Any)
        {
            var minted = ids.Declarations.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            stubs = stubs.Where(x => !minted.Contains(x)).ToList();
            streams = streams.Where(x => !minted.Contains(x)).ToList();
        }

        var fields = stubFields(model, stubs, streams, documents, extra, ids);
        var shapes = shapesOf(layout, stubs, streams, fields);

        // A nested record is a type the definition may be generic over, like any stub
        var declared = stubs.Concat(shapes.Where(x => x.Owner is not null).Select(x => x.Type)).Distinct(StringComparer.Ordinal).ToList();

        var stubFiles = writeStubs(layout, model, stubs, streams, fields, shapes, ids, commandName).ToList();
        if (ids.Any) stubFiles.Insert(0, writeIdentities(ns, ids, commandName));

        var definition = perChapter ? "" : writeDefinition(ns, model, declared, layout, ids, shapes, commandName);
        IReadOnlyList<GeneratedFile> definitionFiles = perChapter ? writeChapterDefinitions(ns, model, declared, layout, ids, shapes, commandName) : [];

        // bobcat#964: a type a nearer namespace shadows -- the aggregate Cart named in the chapter Checkout, beside the
        // chapter (and namespace) Cart, or the command AddItem named in the root definition beside the chapter AddItem --
        // is written global::-qualified (CS0118 otherwise). A file with no such name is written exactly as before
        var shadowed = ShadowedTypeNames.For(layout, ns, ids.Declarations.Select(x => x.Name),
            stubFiles.Concat(definitionFiles).Append(new GeneratedFile("", definition)));
        stubFiles = stubFiles.Select(x => x with { Content = shadowed.Qualify(x.Content) }).ToList();
        definitionFiles = definitionFiles.Select(x => x with { Content = shadowed.Qualify(x.Content) }).ToList();
        definition = shadowed.Qualify(definition);

        return new Output(stubFiles, definition, stubs.Count + streams.Count, layout)
        {
            DefinitionFiles = definitionFiles,
            Identities = ids,
            Shapes = shapes,
        };
    }

    /// <summary>
    /// Every type an import of <paramref name="model"/> writes, with its members (bobcat#851), as
    /// <see cref="Write(ImportedEventModel, string?, StubAdditions?, bool, StrongTypedIds)"/> would write them —
    /// for a caller that wants the shapes without the files, such as the descriptor push.
    /// </summary>
    public static IReadOnlyList<WrittenShape> Shapes(ImportedEventModel model, string? namespaceName = null, StrongTypedIds? identities = null)
    {
        var ns = namespaceName ?? (string.IsNullOrWhiteSpace(model.Namespace) ? null : model.Namespace) ?? Identifiers.Sanitize(model.Model);
        var ids = identities ?? StrongTypedIds.None;
        var stubs = StubNames(model).ToList();
        if (ids.Any)
        {
            var minted = ids.Declarations.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            stubs = stubs.Where(x => !minted.Contains(x)).ToList();
        }

        var fields = stubFields(model, stubs, [], new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<StubField>>(), ids);
        return shapesOf(Layout(model, ns), stubs, [], fields);
    }

    /// <summary>
    /// The members of every stub and stream (bobcat#851): the fields the board names, the <c>{Aggregate}Id</c>
    /// members a several-stream command needs (bobcat#444), and the conventional <c>Id</c> where the model
    /// marks no identity (bobcat#438).
    /// </summary>
    private static Dictionary<string, IReadOnlyList<StubField>> stubFields(ImportedEventModel model, IReadOnlyList<string> stubs,
        IReadOnlyList<string> streams, HashSet<string> documents, IReadOnlyDictionary<string, IReadOnlyList<StubField>> extra, StrongTypedIds ids)
    {
        var aggregates = model.Slices.SelectMany(AggregatesOf)
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Concat(streams)
            .ToHashSet(StringComparer.Ordinal);

        return stubs.Concat(streams).Distinct(StringComparer.Ordinal).ToDictionary(x => x, x =>
        {
            var named = FieldsOf(model, x, ids)
                .Concat(Retyped(x, extra.GetValueOrDefault(x) ?? [], ids))
                .ToList();

            // bobcat#444: a command deciding against several streams names each one's identity,
            // {Aggregate}Id, which is how each [WriteModel] IEventStream<T> finds its stream. Each takes the
            // identity type of the stream it names (bobcat#959): a string-keyed stream is not addressed by a Guid
            foreach (var streamId in StreamIdFieldsOf(model, x).Where(id => named.All(f => f.Name != id)))
            {
                named.Add(new StubField(streamId, ids.IdOfMember(streamId) ?? StreamIdentityType(model, streamId[..^2])) { Identity = true });
            }

            // bobcat#438: a command, aggregate or read model the model gives no identity is
            // identified by Id, Wolverine's own convention, so a specification can address it and
            // [WriteModel] resolves it with nothing declared. A document the specs load by id
            // needs one whatever its kind.
            var wantsId = documents.Contains(x) || aggregates.Contains(x) || GetsDefaultId(model, x, named);
            if (wantsId && named.All(f => f.Name != "Id"))
            {
                return (IReadOnlyList<StubField>)[new StubField("Id", DefaultIdType(model, x, ids)) { Identity = true }, .. named];
            }

            // wolverine#6075: a command with no Id addresses each stream it decides against by that stream's
            // {Aggregate}Id, so a member of that name the board already gives it IS its identity, and the shape says so
            if (named.All(f => f.Name != "Id"))
            {
                var streamIdNames = model.Slices.Where(s => Identifiers.Sanitize(s.Command ?? "") == x)
                    .SelectMany(s => s.Aggregates).Select(a => Identifiers.Sanitize(a ?? "") + "Id").Where(n => n.Length > 2)
                    .ToHashSet(StringComparer.Ordinal);
                named = named.Select(f => !f.Identity && streamIdNames.Contains(f.Name) ? f with { Identity = true } : f).ToList();
            }

            // An Id a specification added comes first too, where a reader looks for the identity
            return named.FirstOrDefault(f => f.Name == "Id") is { } id ? [id, .. named.Where(f => f != id)] : named;
        }, StringComparer.Ordinal);
    }

    /// <summary>
    /// The shapes in writing order: each stub and stream, then the nested records its <c>Custom</c> fields
    /// became, each beside the first owner that names it (bobcat#851). A nested record whose name a stub
    /// already takes is that stub, and is not written twice.
    /// </summary>
    private static IReadOnlyList<WrittenShape> shapesOf(ModelLayout layout, IReadOnlyList<string> stubs, IReadOnlyList<string> streams,
        IReadOnlyDictionary<string, IReadOnlyList<StubField>> fields)
    {
        var shapes = new List<WrittenShape>();
        var taken = stubs.Concat(streams).ToHashSet(StringComparer.Ordinal);

        void nested(string owner, string ns, IReadOnlyList<StubField> members)
        {
            foreach (var field in members)
            {
                if (field.Nested is null || !taken.Add(field.ElementType)) continue;

                shapes.Add(new WrittenShape(field.ElementType, field.Nested, ns) { Owner = owner });
                nested(owner, ns, field.Nested);
            }
        }

        foreach (var type in stubs.Concat(streams).Distinct(StringComparer.Ordinal))
        {
            var ns = layout.NamespaceOf(type);
            shapes.Add(new WrittenShape(type, fields[type], ns));
            nested(type, ns, fields[type]);
        }

        return shapes;
    }

    /// <summary>
    /// Where <see cref="Write(ImportedEventModel, string?, StubAdditions?)"/> puts every type, so a
    /// specification writer can <c>using</c> the same namespaces before the stubs are written.
    /// </summary>
    public static ModelLayout Layout(ImportedEventModel model, string ns, StubAdditions? additions = null)
        => ModelLayout.For(model, ns, (additions?.Streams ?? []).Concat(additions?.Elements ?? []));

    /// <summary>
    /// Every type name the board named, in the order a reader would expect: aggregates, then
    /// commands, then events, then views.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Four kinds, because those are the four the issue names</b> — command, event, aggregate,
    /// view. A handler is deliberately NOT stubbed: a handler is behaviour, and an empty one is the
    /// thing the <c>scaffold</c> command exists to write properly. Nor are external systems, which
    /// are not types at all.
    /// </para>
    /// <para>
    /// <b>Consumed events are included, and that matters.</b> A View slice's <c>consumedEvents</c>
    /// routinely names events emitted by a slice in another chapter, so leaving them out produced a
    /// definition referring to names with no stub — which compiles, because the roles are declared
    /// by string, and then quietly loses the type when someone switches to the generic overload.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> StubNames(ImportedEventModel model)
    {
        var names = new List<string>();

        void take(IEnumerable<string?> candidates)
        {
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;

                var name = Identifiers.Sanitize(candidate!);
                if (name.Length > 0 && !names.Contains(name, StringComparer.Ordinal)) names.Add(name);
            }
        }

        take(model.Slices.SelectMany(AggregatesOf));
        take(model.Slices.Select(s => s.Command));
        take(model.Slices.SelectMany(s => s.Events));
        take(model.Slices.SelectMany(s => s.ConsumedEvents));
        take(model.Slices.SelectMany(s => s.Messages));
        take(model.Slices.SelectMany(s => s.ReadModels));
        take(model.Slices.SelectMany(s => s.ReadsFrom));
        take(model.Slices.SelectMany(s => s.Reads.Select(r => r.Type)));
        take(model.Slices.SelectMany(s => s.UntaggedProjections));

        return names;
    }

    private static IReadOnlyList<GeneratedFile> writeStubs(ModelLayout layout, ImportedEventModel model, IReadOnlyList<string> stubs,
        IReadOnlyList<string> streams, IReadOnlyDictionary<string, IReadOnlyList<StubField>> fields, IReadOnlyList<WrittenShape> shapes,
        StrongTypedIds ids, string commandName)
    {
        var aggregates = model.Slices.SelectMany(AggregatesOf)
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Concat(streams)
            .ToHashSet(StringComparer.Ordinal);

        var files = new List<GeneratedFile>();
        foreach (var group in stubs.Concat(streams).Distinct(StringComparer.Ordinal).GroupBy(layout.FileOf))
        {
            var types = group.ToList();
            var nested = shapes.Where(x => x.Owner is not null && types.Contains(x.Owner)).ToList();
            using var writer = new SourceWriter();

            writer.WriteLine($"// Imported from an event model by `{commandName}`.");
            writer.WriteLine("//");
            writer.WriteLine("// A stub has only the fields the model names, typed from what it declares or from its");
            writer.WriteLine("// example values, plus an Id where the model names no identity. Add the rest as the");
            writer.WriteLine("// behaviour takes shape. Nothing regenerates this file, so your edits are safe.");
            writer.BlankLine();

            var typeFields = types.SelectMany(x => fields[x]).Concat(nested.SelectMany(x => x.Fields)).ToList();

            // bobcat#851: an optional field is a nullable member, which the consumer's project may not have
            // nullable reference types on for (CS8632 on every one), so the file says so itself
            if (typeFields.Any(f => f.Optional))
            {
                writer.WriteLine("#nullable enable");
                writer.BlankLine();
            }

            if (typeFields.Count > 0)
            {
                writer.WriteLine("using System;");
                if (typeFields.Any(f => f.Many)) writer.WriteLine("using System.Collections.Generic;");
                if (typeFields.Any(f => f.Generated || f.Pii)) writer.WriteLine("using JasperFx;");
                writer.BlankLine();
            }

            writer.WriteLine($"namespace {layout.NamespaceOf(types[0])};");
            writer.BlankLine();

            foreach (var name in types)
            {
                var isAggregate = aggregates.Contains(name);
                var documented = describe(model, name, isAggregate ? null : fields[name]).ToList();
                if (documented.Count == 0 && isAggregate) documented.Add("<summary>A stream the generated specifications arrange events on.</summary>");
                foreach (var line in documented) writer.WriteLine($"/// {line}");

                if (isAggregate) writeAggregate(writer, name, fields[name], ids);
                else writeRecord(writer, name, fields[name]);

                writer.BlankLine();

                // The nested records this stub's Custom fields became, right after their owner
                foreach (var shape in nested.Where(x => x.Owner == name))
                {
                    writer.WriteLine($"/// <summary>The {shape.Type} of {name}, as the model declares it.</summary>");
                    foreach (var line in parameterDocs(shape.Fields)) writer.WriteLine($"/// {line}");
                    writeRecord(writer, shape.Type, shape.Fields);
                    writer.BlankLine();
                }
            }

            files.Add(new GeneratedFile(group.Key, writer.Code()));
        }

        return files;
    }

    /// <summary>A command, event, message or read model: a positional record of exactly the fields the model names.</summary>
    private static void writeRecord(ISourceWriter writer, string name, IReadOnlyList<StubField> fields)
        => writer.WriteLine(fields.Count == 0
            ? $"public record {name};"
            : $"public record {name}({string.Join(", ", fields.Select(x => $"{attributes(x)}{x.Written} {x.Name}"))});");

    /// <summary>
    /// An aggregate is a class with settable properties rather than a positional record: it is the
    /// write model the event store folds, and every Critter Stack store (Marten, Polecat, Fisher)
    /// builds one from an <c>Id</c> and its events the same way.
    /// </summary>
    private static void writeAggregate(ISourceWriter writer, string name, IReadOnlyList<StubField> fields, StrongTypedIds identities)
    {
        if (fields.Count == 1 && fields[0] is { Name: "Id", Optional: false, Generated: false, Pii: false } id
            && (id.Type == "Guid" || identities.Contains(id.Type)))
        {
            writer.WriteLine($"public class {name} {{ public {id.Type} Id {{ get; set; }} }}");
            return;
        }

        writer.Write($"BLOCK:public class {name}");
        foreach (var field in fields)
        {
            if (field.Description is { Length: > 0 } description) writer.WriteLine($"/// <summary>{xml(description)}</summary>");
            writer.WriteLine($"{attributes(field)}public {field.Written} {field.Name} {{ get; set; }}{initializer(field)}");
        }
        writer.FinishBlock();
    }

    /// <summary>
    /// What a non-nullable reference property starts as, so the class is complete under nullable reference
    /// types: an empty list, an empty string, and <c>null!</c> for a nested record the store fills.
    /// </summary>
    private static string initializer(StubField field)
    {
        if (field.Optional) return "";
        if (field.Many) return " = [];";
        if (field.Type == "string") return " = string.Empty;";
        return field.Nested is not null ? " = null!;" : "";
    }

    /// <summary>The attributes a member carries from the board's flags (bobcat#851): <c>[Generated]</c>, <c>[Pii]</c>.</summary>
    private static string attributes(StubField field)
    {
        var names = new List<string>();
        if (field.Generated) names.Add("Generated");
        if (field.Pii) names.Add("Pii");
        return names.Count == 0 ? "" : $"[{string.Join(", ", names)}] ";
    }

    /// <summary>The <c>&lt;param&gt;</c> lines for the fields the model describes.</summary>
    private static IEnumerable<string> parameterDocs(IReadOnlyList<StubField> fields)
    {
        foreach (var field in fields)
        {
            if (field.Description is { Length: > 0 } description) yield return $"<param name=\"{field.Name}\">{xml(description)}</param>";
        }
    }

    /// <summary>Text as a doc comment holds it: on one line, with the XML characters escaped.</summary>
    private static string xml(string text)
        => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "").Replace("\n", " ").Trim();

    /// <summary>
    /// Whether <paramref name="stub"/> gets the conventional <c>Id</c> (bobcat#438): a command,
    /// aggregate or read model the model names no identity for. An identity is a field the model
    /// marks (<c>idAttribute</c>), one already called <c>Id</c> or <c>AggregateId</c>, or the
    /// <c>{Aggregate}Id</c> of the aggregate its slice declares. Events never get one: an event's
    /// stream is where it is stored, not a field it carries.
    /// </summary>
    /// <remarks>
    /// <b>A command that only starts a stream gets none (bobcat#453).</b> Its handler mints the new
    /// stream's id, a sequential Guid, so an <c>Id</c> on the command is a member nothing reads. A
    /// specification that needs one names it in an example, which puts it in the stub's fields. The
    /// exception is a stream keyed by a <b>string</b>: a natural key cannot be minted, so the command
    /// carries it (<see cref="DefaultIdType"/> types it) and the new stream takes it.
    /// </remarks>
    public static bool GetsDefaultId(ImportedEventModel model, string stub, IReadOnlyList<StubField>? fields = null)
    {
        var commandSlices = model.Slices.Where(s => Identifiers.Sanitize(s.Command ?? "") == stub).ToList();
        var isCommand = commandSlices.Count > 0;
        var isReadModel = model.Slices.Any(s => s.ReadModels.Concat(s.ReadsFrom).Any(x => Identifiers.Sanitize(x ?? "") == stub));
        var isAggregate = model.Slices.Any(s => AggregatesOf(s).Any(x => Identifiers.Sanitize(x ?? "") == stub));
        if (!isCommand && !isReadModel && !isAggregate) return false;

        if (isCommand && !isReadModel && !isAggregate && commandSlices.All(OnlyStartsStream)
            && !commandSlices.Any(s => StreamIdentityType(model, s.StartsStream!) == "string"))
        {
            return false;
        }

        // Several streams: each is addressed by its own {Aggregate}Id, so a lone Id would say nothing
        if (StreamIdFieldsOf(model, stub).Count > 0) return false;

        fields ??= FieldsOf(model, stub);
        if (fields.Any(f => f.Name is "Id" or "AggregateId")) return false;

        var marked = model.Slices
            .SelectMany(s => s.Elements)
            .Any(x => Identifiers.Sanitize(x.Key) == stub && x.Value.Identities.Count > 0);
        if (marked) return false;

        var streamIds = commandSlices.SelectMany(s => s.Aggregates).Select(a => Identifiers.Sanitize(a ?? "") + "Id");
        return !fields.Any(f => streamIds.Contains(f.Name));
    }

    /// <summary>
    /// Whether the slice starts a stream and decides against no other (bobcat#453): its command
    /// addresses nothing that exists yet, so it needs no identity of its own.
    /// </summary>
    public static bool OnlyStartsStream(CuratedSlice slice)
        => slice.StartsStream is { Length: > 0 } && !slice.Aggregates.Any(x => x is { Length: > 0 } && x != slice.StartsStream);

    /// <summary>
    /// The type of a stream's identity: <c>string</c> when an element stored on it, or the aggregate
    /// itself, declares a string identity (a natural key such as an email), else <c>Guid</c>, which is
    /// what every Critter Stack store defaults a stream id to. An identity is a field the model marks
    /// (<c>idAttribute</c>), or else the one named <c>{Aggregate}Id</c> or <c>AggregateId</c>.
    /// </summary>
    public static string StreamIdentityType(ImportedEventModel model, string stream)
    {
        var aggregate = Identifiers.Sanitize(stream);
        var stored = model.EventStreams.Where(x => Identifiers.Sanitize(x.Value) == aggregate).Select(x => Identifiers.Sanitize(x.Key));

        foreach (var element in stored.Append(aggregate).Distinct(StringComparer.Ordinal))
        {
            var marked = model.Slices.SelectMany(s => s.Elements)
                .Where(x => Identifiers.Sanitize(x.Key) == element)
                .SelectMany(x => x.Value.Identities)
                .Select(x => Identifiers.Sanitize(Emlang.EmlangImport.PascalName(x)))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var field in FieldsOf(model, element))
            {
                var identity = marked.Count > 0
                    ? marked.Contains(field.Name)
                    : field.Name == aggregate + "Id" || field.Name == "AggregateId" || (element == aggregate && field.Name == "Id");
                if (identity && field.Type == "string") return "string";
            }
        }

        return "Guid";
    }

    /// <summary>
    /// The members of a stream's identity when the model marks several (bobcat#851): the <c>idAttribute</c>
    /// fields of the aggregate itself, else of the first element stored on its stream that marks more than
    /// one, each with its type. One or none means the identity is a single value, which
    /// <see cref="StreamIdentityType"/> types.
    /// </summary>
    public static IReadOnlyList<(string Name, string Type)> IdentityComponents(ImportedEventModel model, string stream)
    {
        var aggregate = Identifiers.Sanitize(stream);
        var stored = model.EventStreams.Where(x => Identifiers.Sanitize(x.Value) == aggregate).Select(x => Identifiers.Sanitize(x.Key));

        foreach (var element in new[] { aggregate }.Concat(stored).Distinct(StringComparer.Ordinal))
        {
            var marked = model.Slices.SelectMany(s => s.Elements)
                .Where(x => Identifiers.Sanitize(x.Key) == element)
                .SelectMany(x => x.Value.Identities)
                .Select(x => Identifiers.Sanitize(Emlang.EmlangImport.PascalName(x)))
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (marked.Count < 2) continue;

            var fields = FieldsOf(model, element);
            return marked.Select(name => (name, fields.FirstOrDefault(f => f.Name == name)?.Type ?? "string")).ToList();
        }

        return [];
    }

    /// <summary>
    /// The type of the conventional <c>Id</c> a stub is given: <c>string</c> for a command that starts
    /// a string-keyed stream and for that stream's aggregate (bobcat#453), for a command that decides
    /// against one string-keyed stream (bobcat#957), and for a read model projected from one (bobcat#959),
    /// else <c>Guid</c>.
    /// </summary>
    public static string DefaultIdType(ImportedEventModel model, string stub) => DefaultIdType(model, stub, StrongTypedIds.None);

    /// <inheritdoc cref="DefaultIdType(ImportedEventModel, string)"/>
    /// <param name="ids">
    /// The strong-typed identifiers in force (bobcat#512). When the stream this stub addresses has one,
    /// that type IS the stub's <c>Id</c> — an aggregate's own, the <c>Id</c> of a command that decides
    /// against it, and the <c>Id</c> of a read model projected from it are one identity, and Marten
    /// requires a single-stream projection's document id to be the stream's id type.
    /// </param>
    public static string DefaultIdType(ImportedEventModel model, string stub, StrongTypedIds ids)
    {
        if (ids.Any && IdentityOwnerOf(model, stub) is { } owner && ids.IdOf(owner) is { } typed) return typed;

        var commandSlices = model.Slices.Where(s => Identifiers.Sanitize(s.Command ?? "") == stub).ToList();
        var isReadModel = model.Slices.Any(s => s.ReadModels.Concat(s.ReadsFrom).Any(x => Identifiers.Sanitize(x ?? "") == stub));

        // bobcat#957 and #959: a command that decides against one existing stream addresses it by that stream's
        // identity, and a read model projected from one stream is keyed by it, found by the same rule the
        // strong-typed arm above uses
        var decided = (commandSlices.Count > 0 || isReadModel) && IdentityOwnerOf(model, stub) is { } stream
            ? [stream]
            : Array.Empty<string>();

        var streams = commandSlices
            .Where(OnlyStartsStream)
            .Select(s => s.StartsStream!)
            .Concat(model.Slices.SelectMany(AggregatesOf).Where(x => Identifiers.Sanitize(x) == stub))
            .Concat(decided);

        return streams.Any(x => StreamIdentityType(model, x) == "string") ? "string" : "Guid";
    }

    /// <summary>
    /// The aggregate whose identity a stub's identity members ARE, or null when no single stream owns
    /// it (bobcat#512): the aggregate itself; the stream an event is stored on; the one stream a command
    /// starts or decides against; the one aggregate behind every slice that produces a read model, or —
    /// for a view slice, which names no aggregate — the one stream every event it consumes is stored on.
    /// Null where the model names several, or none: a stub whose identity belongs to nothing keeps the
    /// primitive.
    /// </summary>
    /// <remarks>
    /// The read-model arm is a correctness claim, not a convenience: a single-stream projection's
    /// document id must BE the stream's identity type, so a read model projected from <c>Order</c> and
    /// keyed by a bare <c>Guid</c> is a projection that will not register.
    /// </remarks>
    public static string? IdentityOwnerOf(ImportedEventModel model, string stub)
    {
        var name = Identifiers.Sanitize(stub ?? "");
        if (name.Length == 0) return null;

        if (model.Slices.SelectMany(AggregatesOf).Any(x => Identifiers.Sanitize(x) == name)) return name;

        if (Identifiers.Sanitize(model.EventStreams.GetValueOrDefault(name) ?? "") is { Length: > 0 } stream) return stream;

        if (single(model.Slices.Where(s => Identifiers.Sanitize(s.Command ?? "") == name)) is { } byCommand)
        {
            return byCommand;
        }

        var producing = model.Slices
            .Where(s => s.ReadModels.Concat(s.ReadsFrom).Any(x => Identifiers.Sanitize(x ?? "") == name))
            .ToList();

        return single(producing) ?? onlyStreamConsumed(model, producing);

        static string? single(IEnumerable<CuratedSlice> slices)
        {
            var aggregates = slices.SelectMany(AggregatesOf).Select(Identifiers.Sanitize)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();

            return aggregates.Count == 1 ? aggregates[0] : null;
        }
    }

    /// <summary>
    /// The one stream every event these slices consume is stored on, or null when they span several or
    /// the model places none of them.
    /// </summary>
    private static string? onlyStreamConsumed(ImportedEventModel model, IReadOnlyList<CuratedSlice> slices)
    {
        var streams = slices
            .SelectMany(s => s.ConsumedEvents.Concat(s.Events))
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Where(x => x.Length > 0)
            .Select(x => model.EventStreams.GetValueOrDefault(x))
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return streams is [{ Length: > 0 } only] ? only : null;
    }

    /// <summary>
    /// Every aggregate a slice names: the one whose stream it starts, then the ones it decides
    /// against (bobcat#444).
    /// </summary>
    public static IEnumerable<string> AggregatesOf(CuratedSlice slice)
        => new[] { slice.StartsStream }.Concat(slice.Aggregates).OfType<string>().Where(x => x.Length > 0).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The <c>{Aggregate}Id</c> members a command needs (bobcat#444): one per stream it decides
    /// against, when it draws on more than one. A command against a single stream uses <c>Id</c>, and
    /// a stream the slice starts needs none, because the handler mints it.
    /// </summary>
    public static IReadOnlyList<string> StreamIdFieldsOf(ImportedEventModel model, string stub)
    {
        var slice = model.Slices.FirstOrDefault(s => Identifiers.Sanitize(s.Command ?? "") == stub);
        if (slice is null || AggregatesOf(slice).Count() < 2) return [];

        return slice.Aggregates.Select(a => Identifiers.Sanitize(a) + "Id").Where(x => x.Length > 2).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// One field of a stub record, as the writer emits it. <paramref name="Type"/> is the C# spelling, a
    /// <c>List&lt;T&gt;</c> for a list; the board's flags ride beside it (bobcat#851).
    /// </summary>
    public sealed record StubField(string Name, string Type)
    {
        /// <summary>The field may be absent or null: written as a nullable member.</summary>
        public bool Optional { get; init; }

        /// <summary>The field is (part of) the type's identity.</summary>
        public bool Identity { get; init; }

        /// <summary>The system fills the value: written with <c>[Generated]</c>.</summary>
        public bool Generated { get; init; }

        /// <summary>Personally identifiable information: written with <c>[Pii]</c>.</summary>
        public bool Pii { get; init; }

        /// <summary>The DCB tag the value is, by the board's name for it; null when none.</summary>
        public string? Tag { get; init; }

        /// <summary>The type the value is mapped from (the board's <c>mapping</c>, resolved to an element), with <see cref="MappedFromField"/>; null when none.</summary>
        public string? MappedFromType { get; init; }

        /// <summary>The member of <see cref="MappedFromType"/> the value is mapped from.</summary>
        public string? MappedFromField { get; init; }

        /// <summary>Plain text describing the field, when the model has one.</summary>
        public string? Description { get; init; }

        /// <summary>The members of the nested record <see cref="ElementType"/> names, for a <c>Custom</c> field with subfields; null otherwise.</summary>
        public IReadOnlyList<StubField>? Nested { get; init; }

        /// <summary>Whether the type is a <c>List&lt;T&gt;</c>.</summary>
        public bool Many => Type.StartsWith("List<", StringComparison.Ordinal);

        /// <summary>The type, or the element type of a list.</summary>
        public string ElementType => Many ? Type[5..^1] : Type;

        /// <summary>The type as a member is written: nullable when optional.</summary>
        public string Written => Optional ? Type + "?" : Type;
    }

    /// <summary>
    /// The fields the model names for one stub, gathered from every slice's element hints: what the board
    /// declares first, whichever slice declares it (bobcat#1021), then what its examples sketch, in model
    /// order. The first sketch of a field wins, and a sketch the type table does not know (a sample such as
    /// <c>order-123</c>) is a <c>string</c>.
    /// </summary>
    public static IReadOnlyList<StubField> FieldsOf(ImportedEventModel model, string stub) => fieldsOf(model, stub);

    /// <inheritdoc cref="FieldsOf(ImportedEventModel, string)"/>
    /// <param name="ids">
    /// The strong-typed identifiers in force (bobcat#512): a member called <c>{Aggregate}Id</c> takes the
    /// aggregate's identity type, which is the whole of "every OrderId field on its events and commands
    /// uses that type".
    /// </param>
    public static IReadOnlyList<StubField> FieldsOf(ImportedEventModel model, string stub, StrongTypedIds ids)
        => Retyped(stub, fieldsOf(model, stub), ids);

    /// <summary>
    /// Each of <paramref name="stub"/>'s fields with its identity type, where one applies (bobcat#512) —
    /// a member named <c>{Aggregate}Id</c>, or one the model marks as this element's identity.
    /// </summary>
    /// <remarks>
    /// Only where the field already holds what the identity type wraps, so a string the model declared
    /// is never quietly re-read as a Guid.
    /// </remarks>
    public static IReadOnlyList<StubField> Retyped(string stub, IReadOnlyList<StubField> fields, StrongTypedIds ids)
        => !ids.Any
            ? fields
            : fields.Select(x => ids.IdOfMember(stub, x.Name) is { } typed && ids.Inner(typed) == x.Type
                ? x with { Type = typed }
                : x).ToList();

    private static IReadOnlyList<StubField> fieldsOf(ImportedEventModel model, string stub)
    {
        var fields = new List<StubField>();
        var hints = model.Slices
            .SelectMany(slice => slice.Elements.Where(x => Identifiers.Sanitize(x.Key) == stub).Select(x => (Slice: slice, Element: x.Value)))
            .ToList();

        // bobcat#1021: the board's declaration (bobcat#851) wins over a sketch whichever slice made it, so an example
        // in an earlier slice never decides a field a later slice declares
        var declarations = new Dictionary<string, (CuratedSlice Slice, CuratedField Field)>(StringComparer.Ordinal);
        foreach (var (slice, element) in hints)
        {
            foreach (var (fieldName, declared) in element.DeclaredFields) declarations.TryAdd(memberName(stub, fieldName), (slice, declared));
        }

        // The elements that declare fields come first, so the members are in the order the board declares them
        foreach (var (_, element) in hints.OrderBy(x => x.Element.DeclaredFields.Count == 0))
        {
            foreach (var (fieldName, sketch) in element.Fields)
            {
                var name = memberName(stub, fieldName);
                if (name.Length == 0 || fields.Any(x => x.Name == name)) continue;

                fields.Add(declarations.TryGetValue(name, out var declaration)
                    ? declaredField(model, declaration.Slice, stub, name, declaration.Field)
                    : new StubField(name, typeOf(name, sketch.Length > 0 ? sketch : sampleOf(hints.Select(x => x.Element), stub, name))));
            }
        }

        return fields;
    }

    /// <summary>The member a board field becomes on <paramref name="stub"/>; empty when its name holds no identifier.</summary>
    private static string memberName(string stub, string fieldName)
    {
        var name = Identifiers.Sanitize(Emlang.EmlangImport.PascalName(fieldName));

        // A positional member may not share its record's name
        return name == stub ? name + "Value" : name;
    }

    /// <summary>The first example of a field that is not empty: an empty one (bobcat#1022) says nothing about its type.</summary>
    private static string sampleOf(IEnumerable<CuratedElement> elements, string stub, string name)
        => elements.SelectMany(x => x.Fields).Where(x => x.Value.Length > 0 && memberName(stub, x.Key) == name).Select(x => x.Value).FirstOrDefault() ?? "";

    /// <summary>
    /// A field as the board declares it (bobcat#851): its type, a <c>List&lt;T&gt;</c> for a list, the flags,
    /// and the nested record of a <c>Custom</c> field with subfields. A <c>mapping</c> is resolved to the
    /// element it names a field of: the slice's consumed events first, then its command, then any element
    /// of the slice, then of the model; unresolved, it is left off rather than guessed.
    /// </summary>
    private static StubField declaredField(ImportedEventModel model, CuratedSlice slice, string owner, string name, CuratedField declared)
    {
        // A primitive keeps its C# spelling; a named type is an identifier, sanitized like any other
        var type = Primitives.ContainsKey(declared.Type) ? declared.Type : Identifiers.Sanitize(declared.Type);
        if (type.Length == 0) type = "string";
        if (type == owner && declared.Subfields.Count > 0) type += "Value";

        var nested = declared.Subfields.Count == 0
            ? null
            : declared.Subfields
                .Select(x => (Name: Identifiers.Sanitize(Emlang.EmlangImport.PascalName(x.Name)), Field: x))
                .Where(x => x.Name.Length > 0)
                .DistinctBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => declaredField(model, slice, type, x.Name == type ? x.Name + "Value" : x.Name, x.Field))
                .ToList();

        var (mappedType, mappedField) = declared.Mapping is { Length: > 0 } mapping ? resolveMapping(model, slice, owner, mapping) : (null, null);

        return new StubField(name, declared.Many ? $"List<{type}>" : type)
        {
            Optional = declared.Optional,
            Identity = declared.Identity,
            Generated = declared.Generated,
            Pii = declared.Pii,
            Tag = declared.Tag,
            MappedFromType = mappedType,
            MappedFromField = mappedField,
            Description = declared.Description,
            Nested = nested,
        };
    }

    /// <summary>
    /// The element a board <c>mapping</c> names a field of, and that field's member name; nulls when no
    /// element the model knows declares a field of that name.
    /// </summary>
    private static (string? Type, string? Field) resolveMapping(ImportedEventModel model, CuratedSlice slice, string owner, string mapping)
    {
        var wanted = Identifiers.Sanitize(Emlang.EmlangImport.PascalName(mapping));
        if (wanted.Length == 0) return (null, null);

        var candidates = slice.ConsumedEvents.Concat(slice.Command is null ? [] : [slice.Command])
            .Concat(slice.Elements.Keys)
            .Concat(model.Slices.SelectMany(s => s.Elements.Keys))
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Where(x => x.Length > 0 && x != owner)
            .Distinct(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var declares = model.Slices.SelectMany(s => s.Elements)
                .Where(x => Identifiers.Sanitize(x.Key) == candidate)
                .SelectMany(x => x.Value.Fields.Keys)
                .Any(x => Identifiers.Sanitize(Emlang.EmlangImport.PascalName(x)) == wanted);
            if (declares) return (candidate, wanted);
        }

        return (null, null);
    }

    /// <summary>
    /// A declared type wins. Otherwise an identity (a name ending in <c>Id</c>) is a <see cref="Guid"/>,
    /// whatever its example looks like, because a symbolic sample such as <c>order-123</c> stands
    /// for an id and Marten streams default to Guid ids (bobcat#423). Anything else is inferred from
    /// its sample, and is a string when the sample says nothing more.
    /// </summary>
    private static string typeOf(string field, string sketch)
    {
        if (CuratedFieldTypes.IsDeclaration(sketch) && CuratedFieldTypes.TryInfer(sketch, out var declared)) return declared;
        if (field.EndsWith("Id", StringComparison.Ordinal)) return "Guid";
        return CuratedFieldTypes.TryInfer(sketch, out var inferred) ? inferred : "string";
    }

    /// <summary>
    /// A stub's doc comment: the board's description of the type, when it has one (bobcat#851), and what
    /// the board said this type is, which is the one thing the name alone does not carry; then a
    /// <c>&lt;param&gt;</c> for each described field of a record.
    /// </summary>
    private static IEnumerable<string> describe(ImportedEventModel model, string name, IReadOnlyList<StubField>? fields = null)
    {
        var description = model.Slices.SelectMany(s => s.Elements)
            .Where(x => Identifiers.Sanitize(x.Key) == name)
            .Select(x => x.Value.Description)
            .FirstOrDefault(x => x is { Length: > 0 });

        var roles = new List<string>();

        void note(string role, Func<CuratedSlice, IEnumerable<string>> pick)
        {
            var slices = model.Slices
                .Where(s => pick(s).Any(x => Identifiers.Sanitize(x ?? "") == name))
                .Select(s => s.Name)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (slices.Count > 0) roles.Add($"{role} {string.Join(", ", slices)}");
        }

        note("the stream started by", s => s.StartsStream is null ? [] : [s.StartsStream]);
        note("the aggregate behind", s => s.Aggregates);
        note("the command of", s => s.Command is null ? [] : [s.Command]);
        note("emitted by", s => s.Events);
        note("consumed by", s => s.ConsumedEvents);
        note("published by", s => s.Messages);
        note("the read model of", s => s.ReadModels);
        note("read by", s => s.ReadsFrom);
        note("the decider model of", s => s.Reads.Where(r => r.Kind == "Model").Select(r => r.Type));

        if (roles.Count == 0 && description is null) yield break;

        yield return "<summary>";
        if (description is not null)
        {
            foreach (var line in description.Replace("\r\n", "\n").Split('\n').Select(x => x.TrimEnd()).Where(x => x.Length > 0))
                yield return xml(line);
        }
        foreach (var role in roles) yield return role + ".";
        yield return "</summary>";

        foreach (var line in parameterDocs(fields ?? [])) yield return line;
    }

    /// <summary>
    /// The strong-typed identifiers, one file in the root namespace (bobcat#512).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One file, in the root namespace</b>, because an identity is shared: a chapter's stubs and
    /// another chapter's both name <c>OrderId</c>, and the root namespace encloses every chapter's, so
    /// nothing needs a <c>using</c> for it.
    /// </para>
    /// <para>
    /// <b>The shape is Wolverine's generated one</b>: a positional <c>readonly record struct</c> over
    /// <c>Value</c> (which is what Marten, Polecat and Fisher recognise — a constructor for the inner
    /// value and a public <c>Value</c> getter), a <c>ToString</c> that is the value rather than the
    /// record's generated <c>OrderId { Value = ... }</c>, <see cref="IParsable{T}"/> so a route
    /// parameter binds, and a nested JSON converter so the wire carries the value rather than an object
    /// wrapping it. All four are needed by something an imported model routinely does — an HTTP slice
    /// posts the command and reads the id back — so a bare struct would be a type the first endpoint
    /// breaks on.
    /// </para>
    /// </remarks>
    private static GeneratedFile writeIdentities(string ns, StrongTypedIds ids, string commandName)
    {
        using var writer = new SourceWriter();

        writer.WriteLine($"// Imported from an event model by `{commandName} --strong-typed-ids`.");
        writer.WriteLine("//");
        writer.WriteLine("// One identity type per aggregate, wrapping the identity its stream would otherwise have.");
        writer.WriteLine("// Nothing regenerates this file, so your edits are safe.");
        writer.BlankLine();

        // IParsable and the converter take nullable parameters, and the consumer's project may not
        // have nullable reference types on (CS8632 on every one of them). The file says so itself
        // rather than depending on a setting it cannot see.
        writer.WriteLine("#nullable enable");
        writer.BlankLine();
        writer.WriteLine("using System;");
        writer.WriteLine("using System.Text.Json;");
        writer.WriteLine("using System.Text.Json.Serialization;");
        writer.BlankLine();
        writer.WriteLine($"namespace {ns};");
        writer.BlankLine();

        foreach (var (name, inner) in ids.Declarations)
        {
            var aggregate = name[..^2];

            writer.WriteLine($"/// <summary>The identity of {aggregate}, and of everything that addresses its stream.</summary>");
            writer.WriteLine($"[JsonConverter(typeof({name}.Converter))]");
            writer.Write($"BLOCK:public readonly record struct {name}({inner} Value) : IParsable<{name}>");

            writer.Write("public override string ToString() => Value.ToString();");
            writer.BlankLine();

            writer.Write(inner == "Guid"
                ? $"public static {name} Parse(string s, IFormatProvider? provider) => new(Guid.Parse(s));"
                : $"public static {name} Parse(string s, IFormatProvider? provider) => new(s);");
            writer.BlankLine();

            writer.Write($"BLOCK:public static bool TryParse(string? s, IFormatProvider? provider, out {name} result)");
            if (inner == "Guid")
            {
                writer.Write("var parsed = Guid.TryParse(s, out var value);");
                writer.Write($"result = new {name}(value);");
                writer.Write("return parsed;");
            }
            else
            {
                writer.Write($"result = new {name}(s ?? string.Empty);");
                writer.Write("return s is not null;");
            }
            writer.FinishBlock();
            writer.BlankLine();

            writer.WriteLine("/// <summary>So the wire carries the value, not an object wrapping it.</summary>");
            writer.Write($"BLOCK:public sealed class Converter : JsonConverter<{name}>");
            writer.Write($"public override {name} Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)");
            writer.IndentionLevel++;
            writer.Write(inner == "Guid" ? "=> new(reader.GetGuid());" : "=> new(reader.GetString() ?? string.Empty);");
            writer.IndentionLevel--;
            writer.BlankLine();
            writer.Write($"public override void Write(Utf8JsonWriter writer, {name} value, JsonSerializerOptions options)");
            writer.IndentionLevel++;
            writer.Write("=> writer.WriteStringValue(value.Value);");
            writer.IndentionLevel--;
            writer.FinishBlock();

            writer.FinishBlock();
            writer.BlankLine();
        }

        return new GeneratedFile("Identities.cs", writer.Code());
    }

    /// <summary>
    /// The <c>EventModelDefinition</c> subclass's name.
    /// </summary>
    /// <remarks>
    /// <b>It must not equal the namespace</b>, which is the default it would otherwise take: the
    /// model name supplies both, so <c>namespace K9Crush { class K9Crush }</c> came out of the
    /// first cut. That compiles, and then every reference to a sibling stub inside it resolves
    /// against the CLASS before the namespace — so <c>K9Crush.SwipeOnDog</c> stops meaning what it
    /// says and the error names a type nobody wrote. An <c>EventModel</c> suffix, only where the
    /// collision is real, keeps the ordinary case reading as the model's own name.
    /// </remarks>
    public static string DefinitionClassName(string modelName, string namespaceName)
    {
        var name = Identifiers.Sanitize(modelName);
        if (name.Length == 0) return "ImportedEventModel";

        var last = namespaceName.Split('.').LastOrDefault() ?? "";

        return string.Equals(name, last, StringComparison.Ordinal) ? name + "EventModel" : name;
    }

    private static string writeDefinition(string ns, ImportedEventModel model, IReadOnlyList<string> stubs, ModelLayout layout,
        StrongTypedIds ids, IReadOnlyList<WrittenShape> shapes, string commandName)
    {
        var className = DefinitionClassName(model.Model, ns);

        var stubbed = stubs.ToHashSet(StringComparer.Ordinal);

        using var writer = new SourceWriter();

        writer.WriteLine($"// Imported from an eventmodelers.ai board by `{commandName}`.");
        writer.WriteLine("//");
        writer.WriteLine("// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a");
        writer.WriteLine("// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.");
        writer.BlankLine();
        if (needsSystem(shapes, model)) writer.WriteLine("using System;");
        if (needsCollections(model.Slices)) writer.WriteLine("using System.Collections.Generic;");
        writer.WriteLine("using JasperFx.Events.EventModeling;");
        foreach (var chapter in layout.Namespaces.Where(x => x != ns)) writer.WriteLine($"using {chapter};");
        writer.BlankLine();
        writer.WriteLine($"namespace {ns};");
        writer.BlankLine();

        writer.Write($"BLOCK:public class {className} : EventModelDefinition");

        writer.Write($"public override string Name => `{escape(model.Model)}`;");
        writer.BlankLine();

        writer.Write("BLOCK:public override void Configure(EventModelBuilder model)");

        var aggregates = model.Slices
            .SelectMany(AggregatesOf)
            .Select(x => Identifiers.Sanitize(x ?? ""))
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (aggregates.Count > 0)
        {
            foreach (var aggregate in aggregates) writer.Write(declare("model.Aggregate", aggregate, stubbed) + identifiedBy(aggregate, ids) + ";");
            writer.BlankLine();
        }

        writeTags(writer, model, model.Slices);

        foreach (var slice in model.Slices)
        {
            writeSlice(writer, slice, stubbed, null, model.EventStreams);
            writer.BlankLine();
        }

        writeShapes(writer, shapes, stubbed, ids);

        writer.FinishBlock();
        writer.FinishBlock();

        return writer.Code();
    }

    /// <summary>
    /// The fields the board declares, as <c>model.Shape&lt;T&gt;()</c> statements (bobcat#851, jasperfx#1299), so the
    /// Declared rung carries them before the code does and a stub somebody retypes shows up as a disagreement
    /// rather than vanishing. One statement per type with members, a <c>.Field(…)</c> per line.
    /// </summary>
    private static void writeShapes(ISourceWriter writer, IReadOnlyList<WrittenShape> shapes, HashSet<string> stubbed, StrongTypedIds ids)
    {
        var withFields = shapes.Where(x => x.Fields.Count > 0).ToList();
        if (withFields.Count == 0) return;

        writer.WriteLine("// The fields the board declares, so the model carries them before the code does (jasperfx#1299).");
        writer.WriteLine("// Once a type has members, what the code says wins; a field declared here that the code lacks is a hotspot.");
        foreach (var shape in withFields)
        {
            writer.Write(ShapeStatement(shape, stubbed, ids));
            writer.BlankLine();
        }
    }

    /// <summary>
    /// The model's consistency tags the given slices use (bobcat#849, jasperfx#1297), declared on the builder with
    /// their value type where the source says it: <c>model.Tag("courseId", typeof(string))</c>. Tags merge by name
    /// across definitions, so each chapter's definition declares the ones its slices use.
    /// </summary>
    private static void writeTags(ISourceWriter writer, ImportedEventModel model, IReadOnlyList<CuratedSlice> slices)
    {
        var used = slices.SelectMany(s => s.EventTags.Values.SelectMany(x => x).Concat(s.Reads.Select(r => r.Tag)))
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var tags = model.Tags.Keys.Where(used.Contains).Concat(used.Where(x => !model.Tags.ContainsKey(x))).ToList();
        if (tags.Count == 0) return;

        foreach (var tag in tags)
        {
            var inner = model.Tags.GetValueOrDefault(tag);
            writer.Write(inner is { Length: > 0 } && Primitives.ContainsKey(inner)
                ? $"model.Tag(`{escape(tag)}`, typeof({inner}));"
                : $"model.Tag(`{escape(tag)}`);");
        }

        writer.BlankLine();
    }

    /// <summary>Whether a definition's shapes or tags name a <c>System</c> type (<c>Guid</c>, <c>DateOnly</c>…), so it needs the using.</summary>
    private static bool needsSystem(IEnumerable<WrittenShape> shapes, ImportedEventModel model)
        => needsSystem(shapes) || model.Tags.Values.Any(x => x is "Guid" or "DateTimeOffset" or "DateOnly" or "TimeSpan");

    /// <summary>Whether a definition's shapes name a <c>System</c> type (<c>Guid</c>, <c>DateOnly</c>…), so it needs the using.</summary>
    private static bool needsSystem(IEnumerable<WrittenShape> shapes)
        => shapes.SelectMany(x => x.Fields).Any(f => f.ElementType is "Guid" or "DateTimeOffset" or "DateOnly" or "TimeSpan");

    /// <summary>Whether a definition's specification bodies (bobcat#861) carry values, written as dictionaries, so it needs <c>System.Collections.Generic</c>.</summary>
    private static bool needsCollections(IEnumerable<CuratedSlice> slices)
        => slices.SelectMany(x => x.Specifications?.Scenarios ?? [])
            .Any(x => x.Model is { } example && Scenarios.SpecificationBodies.SourceNeedsCollections(BodyOf(example)));

    /// <summary>
    /// A board example as the body the import writes and pushes (bobcat#861): its types named as the stubs are, so
    /// a step's subject is the type the canvas draws.
    /// </summary>
    public static JasperFx.Events.EventModeling.SpecificationBody BodyOf(Scenarios.ScenarioModel example)
        => Scenarios.SpecificationBodies.ToBody(example, x => Identifiers.Sanitize(Emlang.EmlangImport.PascalName(x)));

    /// <summary>One type's <c>model.Shape&lt;T&gt;()</c> statement, the shape the additive re-import appends too.</summary>
    internal static string ShapeStatement(WrittenShape shape, IReadOnlyCollection<string> stubbed, StrongTypedIds ids)
    {
        var known = stubbed as HashSet<string> ?? stubbed.ToHashSet(StringComparer.Ordinal);
        var lines = new List<string> { declare("model.Shape", shape.Type, known) };
        foreach (var field in shape.Fields) lines.Add(fieldCall(field, known, ids));

        return string.Join("\n", lines.Select((x, i) => (i == 0 ? "" : "    ") + x + (i == lines.Count - 1 ? ";" : "")));
    }

    /// <summary>The C# primitives a field may be, as the type the generic <c>OfType&lt;T&gt;()</c> names.</summary>
    internal static readonly IReadOnlyDictionary<string, Type> Primitives = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["Guid"] = typeof(Guid),
        ["string"] = typeof(string),
        ["int"] = typeof(int),
        ["long"] = typeof(long),
        ["bool"] = typeof(bool),
        ["decimal"] = typeof(decimal),
        ["double"] = typeof(double),
        ["DateTimeOffset"] = typeof(DateTimeOffset),
        ["DateOnly"] = typeof(DateOnly),
        ["TimeSpan"] = typeof(TimeSpan),
    };

    private static string fieldCall(StubField field, HashSet<string> stubbed, StrongTypedIds ids)
    {
        var element = field.ElementType;
        var call = new StringBuilder($".Field(`{escape(field.Name)}`)");
        call.Append(Primitives.ContainsKey(element) || stubbed.Contains(element) || ids.Contains(element)
            ? $".OfType<{element}>()"
            : $".OfType(`{escape(element)}`)");

        if (field.Many) call.Append(".Many()");
        if (field.Optional) call.Append(".Optional()");
        if (field.Identity) call.Append(".Identity()");
        if (field.Tag is { Length: > 0 } tag) call.Append($".Tagged(`{escape(tag)}`)");
        if (field.Generated) call.Append(".Generated()");
        if (field.Pii) call.Append(".Pii()");
        if (field.MappedFromType is { Length: > 0 } source && field.MappedFromField is { Length: > 0 } member)
        {
            call.Append(stubbed.Contains(source) ? $".From<{source}>(`{escape(member)}`)" : $".From(`{escape(source)}`, `{escape(member)}`)");
        }

        if (field.Description is { Length: > 0 } description) call.Append($".Describe(`{escape(description)}`)");
        return call.ToString();
    }

    /// <summary>What a per-chapter definition already says at the top, so its slices do not repeat it.</summary>
    /// <param name="AggregateInferred">
    /// Whether the default aggregate is the import's guess (bobcat#870), written <c>model.ForAggregate&lt;T&gt;().Inferred()</c>:
    /// a slice takes the default only when its own aggregate is a guess exactly when the default is, so the marker
    /// JasperFx puts on every slice taking the default is true of each of them.
    /// </param>
    private sealed record SliceDefaults(bool Chapter, bool Domain, string? Aggregate, bool AggregateInferred = false);

    /// <summary>
    /// bobcat#448: one definition per chapter. The chapter, a domain every slice shares, and the
    /// aggregate most of its commands decide against are said once, at the top; a slice that agrees
    /// with the default drops its own <c>.Against</c>, one that does not keeps it.
    /// </summary>
    private static IReadOnlyList<GeneratedFile> writeChapterDefinitions(string ns, ImportedEventModel model, IReadOnlyList<string> stubs,
        ModelLayout layout, StrongTypedIds ids, IReadOnlyList<WrittenShape> shapes, string commandName)
    {
        var stubbed = stubs.ToHashSet(StringComparer.Ordinal);
        var files = new List<GeneratedFile>();
        var declared = new HashSet<string>(StringComparer.Ordinal);

        // A shape goes in the definition of the chapter its type was written under (a nested record under its
        // owner's); a type under no chapter with a definition goes in the first one written
        var chapters = model.Slices.GroupBy(x => ModelLayout.ChapterFolder(x.Chapter)).ToList();
        var folders = chapters.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        string? folderOf(WrittenShape shape) => layout.ChapterOf(shape.Owner ?? shape.Type);
        var placedShapes = shapes.ToLookup(x => folderOf(x) is { } f && folders.Contains(f) ? f : chapters.Count > 0 ? chapters[0].Key : null, StringComparer.Ordinal);

        foreach (var chapter in chapters)
        {
            var slices = chapter.ToList();
            var folder = chapter.Key;
            var chapterNs = ModelLayout.NamespaceFor(ns, folder);
            var className = folder is null ? DefinitionClassName(model.Model, ns) : folder + "Model";
            if (stubbed.Contains(className)) className = (folder ?? Identifiers.Sanitize(model.Model)) + "EventModel";

            var domains = slices.Select(x => x.Domain).Distinct(StringComparer.Ordinal).ToList();
            var sharedDomain = domains.Count == 1 && domains[0] is { Length: > 0 } ? domains[0] : null;
            var (dominant, agreeing, deciding, inferred) = dominantAggregate(slices);

            var chapterShapes = placedShapes[folder].ToList();

            using var writer = new SourceWriter();
            writer.WriteLine($"// Imported from an eventmodelers.ai board by `{commandName}`.");
            writer.WriteLine("//");
            writer.WriteLine("// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a");
            writer.WriteLine("// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.");
            writer.BlankLine();
            if (needsSystem(chapterShapes, model)) writer.WriteLine("using System;");
            if (needsCollections(slices)) writer.WriteLine("using System.Collections.Generic;");
            writer.WriteLine("using JasperFx.Events.EventModeling;");
            foreach (var other in layout.Namespaces.Where(x => x != chapterNs)) writer.WriteLine($"using {other};");
            writer.BlankLine();
            writer.WriteLine($"namespace {chapterNs};");
            writer.BlankLine();

            // No Name: the definition joins the application's model, as every chapter's does (jasperfx#992)
            writer.Write($"BLOCK:public class {className} : EventModelDefinition");
            writer.Write("BLOCK:public override void Configure(EventModelBuilder model)");

            if (slices[0].Chapter is { Length: > 0 } chapterName) writer.Write($"model.InChapter(`{escape(chapterName)}`);");
            if (sharedDomain is not null) writer.Write($"model.InDomain(`{escape(sharedDomain)}`);");

            if (dominant is not null)
            {
                if (inferred)
                {
                    writer.WriteLine($"// ⚠ inferred: {agreeing} of the {deciding} commands here decide against {dominant}, so it is the");
                    writer.WriteLine("// default; .Against<T>() on a slice replaces it, and .NoAggregate() says it has none.");
                }

                // bobcat#870 / jasperfx#1308: the marker after the whole chain, so it marks the default however the
                // identity is declared, and every slice taking the default carries it
                writer.Write(declare("model.ForAggregate", dominant, stubbed) + identifiedBy(dominant, ids) + (inferred ? Inferred : "") + ";");
                declared.Add(dominant);
            }

            // An aggregate is declared in the first chapter that uses it; ForAggregate declares its own
            var aggregates = slices.SelectMany(AggregatesOf).Select(x => Identifiers.Sanitize(x)).Where(x => x.Length > 0)
                .Distinct(StringComparer.Ordinal).Where(declared.Add).ToList();
            foreach (var aggregate in aggregates) writer.Write(declare("model.Aggregate", aggregate, stubbed) + identifiedBy(aggregate, ids) + ";");
            writer.BlankLine();

            writeTags(writer, model, slices);

            var defaults = new SliceDefaults(Chapter: true, Domain: sharedDomain is not null, Aggregate: dominant, AggregateInferred: inferred);
            foreach (var slice in slices)
            {
                writeSlice(writer, slice, stubbed, defaults, model.EventStreams);
                writer.BlankLine();
            }

            writeShapes(writer, chapterShapes, stubbed, ids);

            writer.FinishBlock();
            writer.FinishBlock();

            var path = folder is null ? $"{className}.cs" : $"{ModelLayout.FeaturesFolder}/{folder}/{className}.cs";
            files.Add(new GeneratedFile(path, writer.Code()));
        }

        return files;
    }

    /// <summary>
    /// The aggregate more than half of a chapter's deciding commands — those against an aggregate,
    /// not starting a stream — decide against alone, and at least two; null when none does. It is
    /// <c>Inferred</c> (bobcat#870) when every one of those commands' aggregate is the import's guess: a default
    /// marked <c>.Inferred()</c> marks every slice taking it, so it is marked only when that is true of each. When
    /// some are guesses and some are not, the default is unmarked and the guesses say their own
    /// <c>.Against&lt;T&gt;().Inferred()</c>.
    /// </summary>
    private static (string? Aggregate, int Agreeing, int Deciding, bool Inferred) dominantAggregate(IReadOnlyList<CuratedSlice> slices)
    {
        var deciding = slices
            .Where(x => isCommand(x) && x.StartsStream is not { Length: > 0 } && sanitized(x.Aggregates).Any())
            .ToList();

        var top = deciding
            .Select(x => (Slice: x, Aggregates: sanitized(x.Aggregates).ToList()))
            .Where(x => x.Aggregates.Count == 1)
            .GroupBy(x => x.Aggregates[0], StringComparer.Ordinal)
            .OrderByDescending(x => x.Count())
            .FirstOrDefault();

        if (top is null || top.Count() < 2 || top.Count() * 2 <= deciding.Count) return (null, 0, deciding.Count, false);

        var inferred = top.All(x => IsInferred(x.Slice, top.Key));
        return (top.Key, top.Count(), deciding.Count, inferred);
    }

    private static bool isCommand(CuratedSlice slice) => (slice.Pattern ?? "").Trim().Equals("command", StringComparison.OrdinalIgnoreCase);

    // The slice decides against exactly the default aggregate, so ForAggregate already says it
    private static bool takesDefault(CuratedSlice slice, SliceDefaults? defaults)
        => defaults?.Aggregate is { } aggregate && isCommand(slice) && slice.StartsStream is not { Length: > 0 }
           && sanitized(slice.Aggregates).ToList() is [var only] && only == aggregate
           && IsInferred(slice, only) == defaults.AggregateInferred;

    /// <summary>The marker JasperFx 3.19 reads as "the hint straight before this is a guess" (bobcat#870, jasperfx#1308).</summary>
    internal const string Inferred = ".Inferred()";

    /// <summary>
    /// Whether <paramref name="aggregate"/> (sanitized) is one the import guessed for <paramref name="slice"/>
    /// (<see cref="CuratedSlice.Inferred"/>), rather than one the board or the command line said (bobcat#870).
    /// </summary>
    internal static bool IsInferred(CuratedSlice slice, string aggregate)
        => slice.Inferred.Keys.Any(k => Identifiers.Sanitize(k) == aggregate);

    private static void writeSlice(ISourceWriter writer, CuratedSlice slice, HashSet<string> stubbed)
        => writeSlice(writer, slice, stubbed, null);

    /// <summary>
    /// One slice's declaration, as the statement a definition's <c>Configure</c> holds, for the additive
    /// re-import (<see cref="ImportMerge"/>): written against what the EXISTING definition already says at
    /// its top, not what a fresh import would, so a slice added to a file the user corrected agrees with it.
    /// </summary>
    /// <param name="slice">The slice to declare.</param>
    /// <param name="stubbed">The types that exist, so a role is generic only over a type that compiles.</param>
    /// <param name="chapterSaid">The chapter the definition's <c>model.InChapter</c> names, if any.</param>
    /// <param name="domainSaid">The domain its <c>model.InDomain</c> names, if any.</param>
    /// <param name="aggregateDefault">The aggregate its <c>model.ForAggregate</c> names, if any.</param>
    /// <param name="eventStreams">
    /// Event → aggregate, the model's <see cref="ImportedEventModel.EventStreams"/>, for the <c>.OnStream</c> lanes
    /// (bobcat#845); null writes no lanes.
    /// </param>
    /// <param name="aggregateDefaultInferred">Whether that default carries <c>.Inferred()</c> (bobcat#870).</param>
    internal static string SliceDeclaration(CuratedSlice slice, IReadOnlyCollection<string> stubbed, string? chapterSaid, string? domainSaid,
        string? aggregateDefault, IReadOnlyDictionary<string, string>? eventStreams = null, bool aggregateDefaultInferred = false)
    {
        var defaults = new SliceDefaults(
            Chapter: chapterSaid is not null && string.Equals(chapterSaid, slice.Chapter, StringComparison.Ordinal),
            Domain: domainSaid is not null && string.Equals(domainSaid, slice.Domain, StringComparison.Ordinal),
            Aggregate: aggregateDefault,
            AggregateInferred: aggregateDefaultInferred);

        using var writer = new SourceWriter();
        writeSlice(writer, slice, stubbed.ToHashSet(StringComparer.Ordinal), defaults, eventStreams);
        return writer.Code();
    }

    /// <summary>The declaration of an aggregate, generic when its type exists.</summary>
    internal static string AggregateDeclaration(string aggregate, IReadOnlyCollection<string> stubbed)
        => AggregateDeclaration(aggregate, stubbed, StrongTypedIds.None);

    /// <inheritdoc cref="AggregateDeclaration(string, IReadOnlyCollection{string})"/>
    internal static string AggregateDeclaration(string aggregate, IReadOnlyCollection<string> stubbed, StrongTypedIds ids)
        => (declare("model.Aggregate", aggregate, stubbed.ToHashSet(StringComparer.Ordinal)) + identifiedBy(aggregate, ids))
            .Replace('`', '"') + ";";

    private static void writeSlice(ISourceWriter writer, CuratedSlice slice, HashSet<string> stubbed, SliceDefaults? defaults,
        IReadOnlyDictionary<string, string>? eventStreams = null)
    {
        var name = Identifiers.Sanitize(slice.Name);
        if (name.Length == 0) name = "Unnamed";

        if (slice.Notes is { Length: > 0 } notes)
        {
            foreach (var line in notes.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                writer.WriteLine($"// {line.TrimEnd()}");
        }

        // bobcat#444: every inferred, missing or several-stream aggregate is said where it is used
        foreach (var callout in slice.Callouts) writer.WriteLine($"// {callout}");

        // A command the import found no aggregate for still takes the chapter's default, so say so
        if (defaults?.Aggregate is { } fallback && isCommand(slice) && slice.StartsStream is not { Length: > 0 }
            && !sanitized(slice.Aggregates).Any())
        {
            writer.WriteLine($"// ⚠ no aggregate of its own, so it takes the chapter's default, {fallback}: say .Against<T>() or .NoAggregate() if not.");
        }

        // The pattern verb opens the slice, so the descriptor's Pattern is a fact of the call
        // rather than a separate statement that could disagree with it. A slice whose pattern the
        // board did not say falls back to Slice(name) — Pattern stays null, and a null pattern
        // leaves the canvas uncoloured where a wrong one would miscolour it.
        //
        // A GENERIC verb takes its slice name from the type, so it is only usable when that name
        // is the one the board gave the slice. There is no call that renames a slice afterwards,
        // and the name IS the merge key — so getting this wrong would silently split one slice
        // into two rather than failing. When they differ, the slice opens by name and states its
        // pattern and its role separately, which says exactly the same thing.
        var pattern = (slice.Pattern ?? "").Trim().ToLowerInvariant();
        var command = slice.Command is { Length: > 0 } ? Identifiers.Sanitize(slice.Command) : null;
        var view = sanitized(slice.ReadModels).FirstOrDefault();

        string opener;
        string? namedByOpener = null;

        switch (pattern)
        {
            case "command" when command is { Length: > 0 } && command == name && stubbed.Contains(command):
                opener = $"model.Command<{command}>()";
                namedByOpener = command;
                break;

            case "command":
                opener = $"model.Command(`{escape(name)}`)";
                break;

            case "view" when view is { Length: > 0 } && view == name && stubbed.Contains(view):
                opener = $"model.View<{view}>()";
                namedByOpener = view;
                break;

            case "view":
                opener = $"model.View(`{escape(name)}`)";
                break;

            case "automation":
                opener = $"model.Automation(`{escape(name)}`)";
                break;

            case "translation":
                opener = $"model.Translation(`{escape(name)}`)";
                break;

            case "query":
                opener = $"model.Query(`{escape(name)}`)";
                break;

            default:
                opener = $"model.Slice(`{escape(name)}`)";
                break;
        }

        var calls = new List<string>();

        // A Slice(name) opener carries no pattern, so say it outright when the board knew one.
        // Only for the four the enum has words for: anything else the board might say is not a
        // SlicePattern, and forcing it into the nearest member would miscolour the canvas.
        if (opener.StartsWith("model.Slice(", StringComparison.Ordinal)
            && slicePattern(slice.Pattern) is { } declaredPattern)
        {
            calls.Add($".Pattern(SlicePattern.{declaredPattern})");
        }

        if (defaults?.Domain != true && slice.Domain is { Length: > 0 } domain) calls.Add($".InDomain(`{escape(domain)}`)");
        if (defaults?.Chapter != true && slice.Chapter is { Length: > 0 } chapter) calls.Add($".InChapter(`{escape(chapter)}`)");

        if (slice.Trigger is { } trigger)
        {
            var kind = triggerKind(trigger.Kind);

            if (trigger.Label is { Length: > 0 } label)
            {
                calls.Add(kind is null
                    ? $".TriggeredBy(`{escape(label)}`)"
                    : $".TriggeredBy(`{escape(label)}`, TriggerKind.{kind})");
            }
            else if (kind is not null)
            {
                calls.Add($".TriggeredBy(TriggerKind.{kind})");
            }
        }

        // Stated separately unless the opener already carried it — which is the whole reason
        // namedByOpener exists rather than sniffing the emitted string for a substring.
        if (command is { Length: > 0 } && command != namedByOpener)
        {
            calls.Add(role(".Command", command, stubbed));
        }

        if (slice.Handler is { Length: > 0 } handler)
        {
            // Always by name: a handler is never stubbed (an empty handler is what the scaffold
            // command exists to write), so there is no type to be generic over.
            calls.Add($".HandledBy(`{escape(Identifiers.Sanitize(handler))}`)");
        }

        // bobcat#870: a hint the import guessed says so on the model, straight after it; one the board or the command
        // line stated does not. The comment above the slice keeps the reason, which the marker does not carry
        if (slice.StartsStream is { Length: > 0 } started)
        {
            var startedName = Identifiers.Sanitize(started);
            calls.Add(role(".StartsStream", startedName, stubbed) + (IsInferred(slice, startedName) ? Inferred : ""));
        }

        if (!takesDefault(slice, defaults))
        {
            foreach (var aggregate in sanitized(slice.Aggregates))
                calls.Add(role(".Against", aggregate, stubbed) + (IsInferred(slice, aggregate) ? Inferred : ""));
        }
        // jasperfx#1203 / bobcat#845: the stream lane of an emitted event, right after its Emits, on the aggregates
        // the slice decides against or starts — the only lanes the builder accepts (ImportedModelMapper.StreamLanes)
        var lanes = eventStreams is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : ImportedModelMapper.StreamLanes(slice, eventStreams)
                .GroupBy(x => Identifiers.Sanitize(x.Event), StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => Identifiers.Sanitize(x.First().Aggregate), StringComparer.Ordinal);
        // bobcat#849 / jasperfx#1297: the tags an emitted event carries, right after its Emits (and its lane)
        var eventTags = slice.EventTags.ToDictionary(x => Identifiers.Sanitize(x.Key), x => x.Value, StringComparer.Ordinal);
        foreach (var @event in sanitized(slice.Events))
        {
            calls.Add(role(".Emits", @event, stubbed));
            if (lanes.TryGetValue(@event, out var lane)) calls.Add(role(".OnStream", lane, stubbed));
            foreach (var tag in eventTags.GetValueOrDefault(@event) ?? []) calls.Add($".TaggedBy(`{escape(tag)}`)");
        }
        foreach (var message in sanitized(slice.Messages)) calls.Add(role(".Publishes", message, stubbed));
        foreach (var consumed in sanitized(slice.ConsumedEvents)) calls.Add(role(".On", consumed, stubbed));

        // A decider model read by tag: Decides<T>() once per model, then a ByTag per binding
        foreach (var group in slice.Reads.Where(r => r.Kind == "Model").GroupBy(r => Identifiers.Sanitize(r.Type), StringComparer.Ordinal))
        {
            if (group.Key.Length == 0) continue;
            calls.Add(role(".Decides", group.Key, stubbed));
            foreach (var read in group)
            {
                calls.Add(byTag(".ByTag", read));
                if (of(read, stubbed) is { } narrowed) calls.Add(narrowed);
            }
        }

        // A projection read by tag: Reads<T>() once per projection, then a By per binding; a projection read
        // with no tag binding stays a plain Reads
        var tagged = slice.Reads.Where(r => r.Kind != "Model").GroupBy(r => Identifiers.Sanitize(r.Type), StringComparer.Ordinal)
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var read in sanitized(slice.ReadsFrom).Concat(tagged.Keys).Distinct(StringComparer.Ordinal))
        {
            calls.Add(role(".Reads", read, stubbed));
            foreach (var binding in tagged.GetValueOrDefault(read) ?? [])
            {
                calls.Add(byTag(".By", binding));
                if (of(binding, stubbed) is { } narrowed) calls.Add(narrowed);
            }
        }

        foreach (var untagged in sanitized(slice.UntaggedProjections)) calls.Add(role(".UntaggedProjection", untagged, stubbed));
        foreach (var reason in slice.RejectionReasons.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
            calls.Add($".Refuses(`{escape(reason.Trim())}`)");

        foreach (var projection in sanitized(slice.Projections))
            calls.Add($".Projects(`{escape(projection)}`)");

        foreach (var readModel in sanitized(slice.ReadModels))
        {
            if (readModel == namedByOpener) continue;
            calls.Add(role(".Produces", readModel, stubbed));
        }

        foreach (var external in slice.ExternalSystems)
        {
            if (string.IsNullOrWhiteSpace(external.Name)) continue;

            var direction = (external.Direction ?? "").Trim().Equals("Outbound", StringComparison.OrdinalIgnoreCase)
                ? "Outbound"
                : "Inbound";

            // No endpoint URI: the curated shape carries only a name and a direction, which is
            // all an emlang board names. The fluent overload's third argument is left to whoever
            // edits this file and knows the endpoint.
            calls.Add($".ExternalSystem(`{escape(external.Name)}`, ExternalSystemDirection.{direction})");
        }

        // Spec identities are {Feature}/{Scenario}, and the feature half defaults to the slice
        // name — the same rule the curated shape documents, so a link here is the same string a
        // run's scenario_finished will carry and the two join with no mapping table.
        if (slice.Specifications is { } specifications)
        {
            var feature = specifications.Feature is { Length: > 0 } declared ? declared : slice.Name;

            foreach (var scenario in specifications.Scenarios)
            {
                if (scenario.Name is not { Length: > 0 }) continue;

                // bobcat#861 / jasperfx#1300: the example itself rides the link as the Declared rung's body, so the
                // canvas draws the slice's given/when/then before any specification exists. A scenario no board
                // gave (a curated one) links by identity alone, as before.
                calls.Add(scenario.Model is { } example
                    ? $".LinksToSpecification(`{escape(feature)}/{escape(scenario.Name)}`, {Scenarios.SpecificationBodies.ToSource(BodyOf(example))})"
                    : $".LinksToSpecification(`{escape(feature)}/{escape(scenario.Name)}`)");
            }
        }

        foreach (var hotspot in slice.Hotspots)
        {
            if (hotspot is { Length: > 0 }) calls.Add($".Hotspot(`{escape(hotspot)}`)");
        }

        // bobcat#575 / jasperfx#1307: Example Mapping's middle layer, as the source states it
        foreach (var rule in slice.Rules.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal))
            calls.Add($".Rule(`{escape(rule)}`)");
        foreach (var question in slice.Questions.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal))
            calls.Add($".Question(`{escape(question)}`)");

        // bobcat#851 / jasperfx#1298: the board's prose, on the slice and on its elements, so a canvas shows it
        if (slice.Description is { Length: > 0 } description) calls.Add($".Describe(`{escape(description.Trim())}`)");
        foreach (var (element, hints) in slice.Elements)
        {
            if (hints.Description is not { Length: > 0 } text) continue;

            var elementName = Identifiers.Sanitize(Emlang.EmlangImport.PascalName(element));
            if (elementName.Length == 0) continue;

            calls.Add(stubbed.Contains(elementName)
                ? $".Describe<{elementName}>(`{escape(text.Trim())}`)"
                : $".Describe(`{escape(elementName)}`, `{escape(text.Trim())}`)");
        }

        if (calls.Count == 0)
        {
            writer.Write($"{opener};");
            return;
        }

        // One call per line, indented under the opener — the shape the issue's own example uses,
        // and the one a reviewer can read as a list of claims.
        writer.Write(opener);
        writer.IndentionLevel++;
        for (var i = 0; i < calls.Count; i++)
        {
            writer.Write(i == calls.Count - 1 ? calls[i] + ";" : calls[i]);
        }

        writer.IndentionLevel--;
    }

    /// <summary>The tag binding of a read: <c>.By("courseId", "CourseId")</c>, or by the tag alone when no member supplies it.</summary>
    private static string byTag(string method, CuratedRead read)
    {
        var member = read.Member is { Length: > 0 } ? Identifiers.Sanitize(Emlang.EmlangImport.PascalName(read.Member)) : "";
        return member.Length > 0
            ? $"{method}(`{escape(read.Tag)}`, `{escape(member)}`)"
            : $"{method}(`{escape(read.Tag)}`)";
    }

    /// <summary>
    /// The event types a read by tag selects (bobcat#976, jasperfx#1445): <c>.Of&lt;RoomAdded, RoomBooked&gt;()</c> when this
    /// writer emitted every one as a stub and there are at most six (the generic overloads), <c>.Of("RoomAdded", …)</c>
    /// otherwise. Null when the read does not say.
    /// </summary>
    private static string? of(CuratedRead read, HashSet<string> stubbed)
    {
        var events = sanitized(read.EventTypes).ToList();
        if (events.Count == 0) return null;

        return events.Count <= 6 && events.All(stubbed.Contains)
            ? $".Of<{string.Join(", ", events)}>()"
            : $".Of({string.Join(", ", events.Select(x => $"`{escape(x)}`"))})";
    }

    private static IEnumerable<string> sanitized(IEnumerable<string>? values)
        => (values ?? []).Select(x => Identifiers.Sanitize(x ?? "")).Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// A role call: generic when this writer emitted the stub (so the type is known to compile),
    /// by name otherwise.
    /// </summary>
    /// <remarks>
    /// The two are equivalent to the merge — a string becomes a <c>TypeDescriptor(name, name, "")</c>
    /// whose empty assembly makes comparison fall back to <c>Name</c> (jasperfx#798) — so this is
    /// about the generated file compiling, not about what it means. Reaching for
    /// <c>&lt;Something&gt;</c> that no stub defines would make the import's output not build,
    /// which is the one thing a scaffolded file must never do.
    /// </remarks>
    private static string role(string method, string name, HashSet<string> stubbed)
        => stubbed.Contains(name) ? $"{method}<{name}>()" : $"{method}(`{escape(name)}`)";

    private static string declare(string method, string name, HashSet<string> stubbed)
        => stubbed.Contains(name) ? $"{method}<{name}>()" : $"{method}(`{escape(name)}`)";

    /// <summary>
    /// The aggregate's declared identity type (bobcat#512, jasperfx#1004), or nothing when it keeps a
    /// primitive one. Generic: the struct is written in the same import, so the type is known to compile
    /// — and a <c>Declared</c> claim the store's own projection later agrees with is how the two rungs
    /// of the model meet on an identity rather than minting a hotspot.
    /// </summary>
    private static string identifiedBy(string aggregate, StrongTypedIds ids)
        => ids.IdOf(aggregate) is { } id ? $".IdentifiedBy<{id}>()" : "";

    /// <summary>
    /// The board's pattern word as a <c>SlicePattern</c> member, or null for anything the enum has
    /// no word for — in which case the slice carries no pattern at all, because a null pattern
    /// leaves the canvas uncoloured where a wrong one miscolours it.
    /// </summary>
    private static string? slicePattern(string? pattern)
        => (pattern ?? "").Trim().ToLowerInvariant() switch
        {
            "command" => "Command",
            "view" => "View",
            "automation" => "Automation",
            "translation" => "Translation",
            "query" => "Query",
            _ => null
        };

    /// <summary>
    /// The board's trigger word as a <c>TriggerKind</c> member, or null when it says nothing this
    /// enum has a word for — in which case the label travels alone rather than being forced into
    /// the nearest member.
    /// </summary>
    private static string? triggerKind(string? kind)
        => (kind ?? "").Trim().ToLowerInvariant() switch
        {
            "http" => "Http",
            "grpc" => "Grpc",
            "messagehandler" or "message" => "MessageHandler",
            "jobscheduler" or "scheduler" or "job" => "JobScheduler",
            "human" => "Human",
            "external" => "External",
            _ => null
        };

    /// <summary>
    /// Escape a string for a C# literal written with backticks. The backtick is
    /// <see cref="ISourceWriter.Write"/>'s stand-in for a double quote, so a literal backtick in
    /// the board's own text would silently become one — hence the swap to a single quote, which is
    /// what a person transcribing a quoted phrase into prose would do anyway.
    /// </summary>
    private static string escape(string value)
        => value.Replace("\\", "\\\\").Replace("`", "'").Replace("\r", "").Replace("\n", " ");

    /// <summary>
    /// Board labels into C# identifiers. Shared with the stub writer so a name can never be
    /// sanitized one way in a record declaration and another way in the call that references it.
    /// </summary>
    public static class Identifiers
    {
        public static string Sanitize(string value)
        {
            var builder = new StringBuilder(value.Length);

            foreach (var character in value)
            {
                if (char.IsLetterOrDigit(character) || character == '_') builder.Append(character);
            }

            var name = builder.ToString();
            if (name.Length == 0) return name;

            // A C# identifier cannot start with a digit, and a board label like "2FA enrolled"
            // would otherwise produce a record declaration that does not parse.
            if (char.IsDigit(name[0])) name = "_" + name;

            return char.IsLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : name;
        }
    }
}
