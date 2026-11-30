using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#861: the <b>body</b> of a projected specification — what it gives, the one act, and what it then
/// expects — read off the same role-stamped vocabulary calls the Event Model fold reads
/// (<see cref="ProjectedRoles"/>), and emitted as JasperFx's <c>SpecificationBody</c> (jasperfx#1300) on the
/// spec manifest's <c>SpecificationBindingDescriptor.Body</c> and on the generated descriptor's
/// <c>SpecificationDescriptor.Body</c>, so a console draws the real spec's steps beside its verdict.
/// </summary>
/// <remarks>
/// <para>
/// <b>Kinds from metadata, values from constants.</b> A given event is an <c>ArrangedEvent</c> role (on the
/// stream the call's <c>Aggregate</c> or <c>Context</c> role names), context is an <c>ArrangedReadModel</c> or a
/// <c>Context</c> role, an emitted event an <c>Event</c> role, a read model expectation a <c>ReadModel</c> role
/// on a call that is not the act, a caused message a <c>Message</c> role; the act is the fold's act
/// (<see cref="ProjectedRoles.Reading"/>), its kind from <c>[EventModelAct(ActKind.…)]</c> or else from its
/// trigger and roles; a refusal, nothing emitted and a boundary come from <c>[EventModelOutcome]</c>. A step's
/// values are the compile-time constants its argument carries — <c>new Deposit(id, 10m)</c> is
/// <c>{ Amount: 10 }</c>, <c>Specify&lt;Deposit&gt;().With(x =&gt; x.Amount, 10m)</c> the same — and anything
/// that is not constant (a variable, <c>Guid.NewGuid()</c>) is left out rather than guessed.
/// </para>
/// <para>
/// <b>What stays off the body.</b> An arranging command (an earlier <c>When…</c>) has no slot and keeps to the
/// resolved types; a <c>Document</c> role is a prior message or an asserted document, which the body cannot
/// tell apart; an act that states neither a command, a read, a trigger nor a kind (<c>WhenActing</c>) leaves
/// <c>Act</c> null, since a wrong act is believed where a missing one is noticed. A call inside a lambda or a
/// local function is skipped, as the fold skips it for the act.
/// </para>
/// </remarks>
internal static class SpecificationBodies
{
    internal const string OutcomeAttributeName = "Bobcat.EventModelOutcomeAttribute";

    private const string Ns = "global::JasperFx.Events.EventModeling";

    /// <summary>The members of JasperFx's <c>SpecificationActKind</c>, which <c>Bobcat.ActKind</c> mirrors by name.</summary>
    internal static readonly string[] ActKinds =
    {
        "MessageReceived", "MessagePublished", "HttpRequest", "ReadModelQueried", "TimeAdvances", "ForeignEventReceived", "ScheduledMessagesExecute"
    };

    /// <summary>The members of JasperFx's <c>SpecificationOutcomeKind</c>.</summary>
    internal static readonly string[] OutcomeKinds =
    {
        "EventEmitted", "ReadModel", "Refusal", "MessageCaused", "BoundaryExpectation", "NothingEmitted"
    };

    /// <summary><c>Bobcat.OutcomeKind</c> member → JasperFx <c>SpecificationRefusalKind</c> member, for the refusal kinds.</summary>
    internal static readonly IReadOnlyDictionary<string, string> RefusalKinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Refusal"] = "Refused",
        ["ValidationRefusal"] = "Validation",
        ["ProblemDetailsRefusal"] = "ProblemDetails",
        ["NotFoundRefusal"] = "NotFound",
    };

    // netstandard2.0: classes with value equality rather than records, so the pipeline stays incremental

    /// <summary>Named values in call order: <c>(Amount, 10)</c>.</summary>
    internal readonly struct Values : IEquatable<Values>
    {
        public static readonly Values None = new(ImmutableArray<(string Key, string Value)>.Empty);

        private readonly ImmutableArray<(string Key, string Value)> _pairs;

        public Values(ImmutableArray<(string Key, string Value)> pairs) => _pairs = pairs;

        /// <summary>Never default: a <c>default(Values)</c> reads as none.</summary>
        public ImmutableArray<(string Key, string Value)> Pairs => _pairs.IsDefault ? ImmutableArray<(string Key, string Value)>.Empty : _pairs;

        public int Count => Pairs.Length;

        public bool Equals(Values other) => Pairs.SequenceEqual(other.Pairs);

        public override bool Equals(object? obj) => obj is Values other && Equals(other);

        public override int GetHashCode() => Pairs.Length;
    }

    internal sealed class Given : IEquatable<Given>
    {
        public Given(string @event, Values values, string? stream)
        {
            Event = @event;
            Values = values;
            Stream = stream;
        }

        public string Event { get; }
        public Values Values { get; }
        public string? Stream { get; }

        public bool Equals(Given? other) => other is not null && Event == other.Event && Values.Equals(other.Values) && Stream == other.Stream;
        public override bool Equals(object? obj) => Equals(obj as Given);
        public override int GetHashCode() => Event.GetHashCode();
    }

    internal sealed class Context : IEquatable<Context>
    {
        public Context(string readModel, Values values)
        {
            ReadModel = readModel;
            Values = values;
        }

        public string ReadModel { get; }
        public Values Values { get; }

        public bool Equals(Context? other) => other is not null && ReadModel == other.ReadModel && Values.Equals(other.Values);
        public override bool Equals(object? obj) => Equals(obj as Context);
        public override int GetHashCode() => ReadModel.GetHashCode();
    }

    internal sealed class Act : IEquatable<Act>
    {
        public Act(string kind) => Kind = kind;

        /// <summary>A <c>SpecificationActKind</c> member name.</summary>
        public string Kind { get; }

        public string? Subject { get; set; }
        public Values Values { get; set; } = Values.None;
        public string? Method { get; set; }
        public string? Route { get; set; }
        public string? By { get; set; }

        public bool Equals(Act? other)
            => other is not null && Kind == other.Kind && Subject == other.Subject && Values.Equals(other.Values)
               && Method == other.Method && Route == other.Route && By == other.By;

        public override bool Equals(object? obj) => Equals(obj as Act);
        public override int GetHashCode() => Kind.GetHashCode();
    }

    internal sealed class Outcome : IEquatable<Outcome>
    {
        public Outcome(string kind) => Kind = kind;

        /// <summary>A <c>SpecificationOutcomeKind</c> member name.</summary>
        public string Kind { get; }

        public string? Subject { get; set; }
        public Values Values { get; set; } = Values.None;
        public string? Stream { get; set; }

        /// <summary>A <c>SpecificationReadModelShape</c> member name, for a read model.</summary>
        public string? Shape { get; set; }

        /// <summary>A <c>SpecificationMatchMode</c> member name, for a read model.</summary>
        public string? Match { get; set; }

        public string? Reason { get; set; }

        /// <summary>A <c>SpecificationRefusalKind</c> member name, for a refusal.</summary>
        public string? RefusalKind { get; set; }

        public ImmutableArray<string> Mentioned { get; set; } = ImmutableArray<string>.Empty;
        public bool Scheduled { get; set; }
        public string? Query { get; set; }
        public ImmutableArray<string> Conflicting { get; set; } = ImmutableArray<string>.Empty;
        public ImmutableArray<string> NotConflicting { get; set; } = ImmutableArray<string>.Empty;

        public bool Equals(Outcome? other)
            => other is not null && Kind == other.Kind && Subject == other.Subject && Values.Equals(other.Values) && Stream == other.Stream
               && Shape == other.Shape && Match == other.Match && Reason == other.Reason && RefusalKind == other.RefusalKind
               && Mentioned.SequenceEqual(other.Mentioned) && Scheduled == other.Scheduled && Query == other.Query
               && Conflicting.SequenceEqual(other.Conflicting) && NotConflicting.SequenceEqual(other.NotConflicting);

        public override bool Equals(object? obj) => Equals(obj as Outcome);
        public override int GetHashCode() => Kind.GetHashCode();
    }

    internal sealed class Body : IEquatable<Body>
    {
        /// <summary>A <c>SpecificationStatus</c> member name.</summary>
        public string Status { get; set; } = "Normal";

        public ImmutableArray<Given> GivenEvents { get; set; } = ImmutableArray<Given>.Empty;
        public ImmutableArray<Context> Context { get; set; } = ImmutableArray<Context>.Empty;
        public Act? Act { get; set; }
        public ImmutableArray<Outcome> Outcomes { get; set; } = ImmutableArray<Outcome>.Empty;

        /// <summary>Whether the body says anything a console could draw; an empty one is not emitted.</summary>
        public bool IsEmpty => Status == "Normal" && GivenEvents.Length == 0 && Context.Length == 0 && Act is null && Outcomes.Length == 0;

        public bool Equals(Body? other)
            => other is not null && Status == other.Status && GivenEvents.SequenceEqual(other.GivenEvents)
               && Context.SequenceEqual(other.Context) && Equals(Act, other.Act) && Outcomes.SequenceEqual(other.Outcomes);

        public override bool Equals(object? obj) => Equals(obj as Body);
        public override int GetHashCode() => GivenEvents.Length * 31 + Outcomes.Length;
    }

    // ---------------------------------------------------------------- reading

    private sealed class Stamped
    {
        public string Role = "";
        public string Subject = "";
        public Values Values = Values.None;
    }

    /// <summary>
    /// What <paramref name="method"/>'s body gives, does and expects, read beside <paramref name="roles"/> — the
    /// fold's reading of the same body, after any bound command was adopted — which settles which call is the act.
    /// </summary>
    public static Body Read(MethodDeclarationSyntax method, SemanticModel model, ProjectedRoles.Reading roles, bool pending, CancellationToken ct)
    {
        var result = new Body { Status = pending ? "Pending" : "Normal" };
        if (roles.StatedCalls.Count == 0) return result;

        var compilation = model.Compilation;

        var givens = ImmutableArray.CreateBuilder<Given>();
        var context = ImmutableArray.CreateBuilder<Context>();
        var outcomes = new List<Outcome>();
        var conflicting = new List<string>();
        var notConflicting = new List<string>();
        IInvocationOperation? lastAct = null;
        List<Stamped>? lastActStamped = null;

        // The fold bound these once (ProjectedRoles.read): the body is read off them, never off a walk of its own
        foreach (var operation in roles.StatedCalls)
        {
            ct.ThrowIfCancellationRequested();
            var target = operation.TargetMethod;
            var (carrier, roleAttributes) = ProjectedRoles.AttributesOf(target, ProjectedRoles.RoleAttributeName);
            var trigger = ProjectedRoles.AttributesOf(target, ProjectedRoles.TriggerAttributeName).Attributes.FirstOrDefault();
            var act = ProjectedRoles.AttributesOf(target, ProjectedRoles.ActAttributeName).Attributes.FirstOrDefault();
            var outcome = ProjectedRoles.AttributesOf(target, OutcomeAttributeName).Attributes.FirstOrDefault();
            if (carrier is null && trigger is null && act is null && outcome is null) continue;

            var stamped = new List<Stamped>();
            foreach (var role in roleAttributes)
            {
                if (role.ConstructorArguments.Length < 2) continue;
                if (ProjectedRoles.RoleWordOf(role.ConstructorArguments[0]) is not { } word) continue;
                if (role.ConstructorArguments[1].Value is not string source) continue;

                foreach (var (subject, values) in subjectsFrom(operation, carrier!, source, compilation))
                    stamped.Add(new Stamped { Role = word, Subject = subject, Values = values });
            }

            var isCommand = stamped.Any(x => x.Role == EventModelEmitter.Command);
            var reads = stamped.Any(x => x.Role == EventModelEmitter.ReadModel) && ProjectedRoles.IsReadTrigger(target);
            var isAct = isCommand || reads || trigger is not null || act is not null;
            if (isAct)
            {
                lastAct = operation;
                lastActStamped = stamped;
            }

            // Givens: an arranged event sits on the stream the call's aggregate or context names
            var stream = stamped.FirstOrDefault(x => x.Role is EventModelEmitter.Aggregate or EventModelEmitter.Context)?.Subject;
            var arrangesEvents = false;
            foreach (var arranged in stamped.Where(x => x.Role == EventModelEmitter.Consumed))
            {
                arrangesEvents = true;
                givens.Add(new Given(arranged.Subject, arranged.Values, stream));
            }

            foreach (var arranged in stamped.Where(x => x.Role == EventModelEmitter.ArrangedReadModel))
                context.Add(new Context(arranged.Subject, arranged.Values));

            // A context stream arranged with no events is still something the act looks up
            if (!arrangesEvents)
            {
                foreach (var lookup in stamped.Where(x => x.Role == EventModelEmitter.Context))
                    context.Add(new Context(lookup.Subject, Values.None));
            }

            // Outcomes, in call order
            var aggregate = stamped.FirstOrDefault(x => x.Role == EventModelEmitter.Aggregate)?.Subject;
            foreach (var emitted in stamped.Where(x => x.Role == EventModelEmitter.Event))
                outcomes.Add(new Outcome("EventEmitted") { Subject = emitted.Subject, Values = emitted.Values, Stream = aggregate });

            if (!isAct)
            {
                foreach (var readModel in stamped.Where(x => x.Role == EventModelEmitter.ReadModel))
                {
                    outcomes.Add(new Outcome("ReadModel")
                    {
                        Subject = readModel.Subject,
                        Values = readModel.Values,
                        Shape = readModel.Values.Count > 0 ? "Partial" : "Single",
                        Match = "Subset"
                    });
                }
            }

            var outcomeKind = outcome is { ConstructorArguments.Length: > 0 } ? ProjectedRoles.EnumMemberName(outcome.ConstructorArguments[0]) : null;
            foreach (var message in stamped.Where(x => x.Role == EventModelEmitter.Message))
                outcomes.Add(new Outcome("MessageCaused") { Subject = message.Subject, Values = message.Values, Scheduled = outcomeKind == "MessageScheduled" });

            if (outcome is null || outcomeKind is null) continue;

            var from = outcome.ConstructorArguments.Length > 1 ? outcome.ConstructorArguments[1].Value as string : null;
            switch (outcomeKind)
            {
                case "Refusal":
                case "ValidationRefusal":
                case "ProblemDetailsRefusal":
                case "NotFoundRefusal":
                    var mentioning = outcome.NamedArguments.FirstOrDefault(x => x.Key == "Mentioning").Value.Value as string;
                    outcomes.Add(new Outcome("Refusal")
                    {
                        Reason = from is null ? null : constantOf(operation, from),
                        RefusalKind = RefusalKinds[outcomeKind],
                        Mentioned = mentioning is null ? ImmutableArray<string>.Empty : constantsOf(operation, mentioning)
                    });
                    break;

                case "NothingEmitted":
                    outcomes.Add(new Outcome("NothingEmitted"));
                    break;

                case "BoundaryExpectation":
                    outcomes.Add(new Outcome("BoundaryExpectation") { Query = from is null ? null : constantOf(operation, from) });
                    break;

                case "WouldConflict":
                    if (from is not null) conflicting.AddRange(subjectsFrom(operation, target, from, compilation).Select(x => x.Subject));
                    break;

                case "WouldNotConflict":
                    if (from is not null) notConflicting.AddRange(subjectsFrom(operation, target, from, compilation).Select(x => x.Subject));
                    break;
            }
        }

        if (conflicting.Count > 0 || notConflicting.Count > 0)
        {
            var boundary = outcomes.FirstOrDefault(x => x.Kind == "BoundaryExpectation");
            if (boundary is null)
            {
                boundary = new Outcome("BoundaryExpectation");
                outcomes.Add(boundary);
            }

            boundary.Conflicting = boundary.Conflicting.AddRange(conflicting.Distinct(StringComparer.Ordinal));
            boundary.NotConflicting = boundary.NotConflicting.AddRange(notConflicting.Distinct(StringComparer.Ordinal));
        }

        result.GivenEvents = givens.ToImmutable();
        result.Context = context.ToImmutable();
        result.Act = actOf(roles, lastAct, lastActStamped, compilation);
        result.Outcomes = outcomes.ToImmutableArray();
        return result;
    }

    /// <summary>
    /// The act, from the fold's reading: its kind as the act's method declares it, or else as its trigger and
    /// roles say. The call's own constants ride along only when the fold's act IS the last act call this walk
    /// saw — an act reached through a project helper (bobcat#681) has its command but no readable values here.
    /// </summary>
    private static Act? actOf(ProjectedRoles.Reading roles, IInvocationOperation? lastAct, List<Stamped>? stamped, Compilation compilation)
    {
        if (!roles.HasAct) return null;

        var own = lastAct is not null && roles.WrappedAct is null && lastAct.TargetMethod.Name == roles.ActMethod ? lastAct : null;
        var declared = own is null ? null : ProjectedRoles.AttributesOf(own.TargetMethod, ProjectedRoles.ActAttributeName).Attributes.FirstOrDefault();
        var declaredKind = declared is { ConstructorArguments.Length: > 0 } ? ProjectedRoles.EnumMemberName(declared.ConstructorArguments[0]) : null;
        if (declaredKind is not null && !ActKinds.Contains(declaredKind)) declaredKind = null;

        var kind = declaredKind
                   ?? (roles.ReadAct is not null ? "ReadModelQueried"
                       : roles.TriggerKind == "Http" ? "HttpRequest"
                       : roles.Act is not null ? "MessageReceived"
                       : null);
        if (kind is null) return null;

        var act = new Act(kind);
        var command = roles.Act is null ? null : EventModelEmitter.SimpleNameOf(roles.Act);
        var commandValues = own is null || command is null
            ? Values.None
            : stamped!.LastOrDefault(x => x.Role == EventModelEmitter.Command && x.Subject == command)?.Values ?? Values.None;
        var from = declared?.NamedArguments.FirstOrDefault(x => x.Key == "From").Value.Value as string;

        switch (kind)
        {
            case "MessageReceived":
            case "MessagePublished":
                act.Subject = command;
                act.Values = commandValues;
                break;

            case "HttpRequest":
                act.Subject = command;
                // WhenPosted(new { Amount = 10 }, route): no command to name, but the anonymous body's constants still say
                // what was sent
                act.Values = command is null && own is not null ? anonymousBodyValues(own) : commandValues;
                act.Method = roles.HttpMethod ?? "POST";
                act.Route = roles.TriggerRoute;
                break;

            case "ReadModelQueried":
                act.Subject = roles.ReadAct is null ? command : EventModelEmitter.SimpleNameOf(roles.ReadAct);
                break;

            case "ForeignEventReceived":
                if (own is not null && from is not null)
                {
                    var foreign = subjectsFrom(own, own.TargetMethod, from, compilation).FirstOrDefault();
                    act.Subject = foreign.Subject;
                    act.Values = foreign.Values;
                }

                break;

            case "TimeAdvances":
                // A span is never a C# constant, so the test's own expression is the honest rendering of "as the source wrote it"
                if (own is not null && from is not null) act.By = constantOf(own, from) ?? sourceOf(own, from);
                break;
        }

        return act;
    }

    /// <summary>
    /// The subjects <paramref name="from"/> names at this call, each with the constants its argument carries: a
    /// type argument of the method (no values), an argument's type(s), or the type argument a constructed
    /// declaring type supplies — the same three sources <see cref="ProjectedRoles"/> reads a role's type from.
    /// </summary>
    private static IEnumerable<(string Subject, Values Values)> subjectsFrom(IInvocationOperation operation, IMethodSymbol carrier, string from, Compilation compilation)
    {
        var definition = operation.TargetMethod.OriginalDefinition;
        for (var i = 0; i < definition.TypeParameters.Length; i++)
        {
            if (definition.TypeParameters[i].Name != from) continue;
            if (i < operation.TargetMethod.TypeArguments.Length
                && ProjectedRoles.TypeArgumentOrNull(operation.TargetMethod.TypeArguments[i], compilation) is { } type)
            {
                // GivenReadModel<Account>(new Account { Owner = "Ann" }): the type is the type argument, and its values
                // are on the one argument that carries an instance of it
                yield return (EventModelEmitter.SimpleNameOf(type), valuesOfAnArgumentTyped(operation, type, compilation));
            }

            yield break;
        }

        foreach (var argument in operation.Arguments)
        {
            if (argument.Parameter?.Name != from) continue;
            if (argument.ArgumentKind == ArgumentKind.DefaultValue) yield break;

            foreach (var element in elementsOf(argument.Value))
            {
                var types = ProjectedRoles.TypesOf(element, compilation).ToList();
                if (types.Count == 1) yield return (EventModelEmitter.SimpleNameOf(types[0]), valuesOf(element));
                else foreach (var type in types) yield return (EventModelEmitter.SimpleNameOf(type), Values.None);
            }

            yield break;
        }

        for (var type = carrier.ContainingType; type is not null; type = type.ContainingType)
        {
            var parameters = type.OriginalDefinition.TypeParameters;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Name != from) continue;
                if (i < type.TypeArguments.Length && ProjectedRoles.TypeArgumentOrNull(type.TypeArguments[i], compilation) is { } supplied)
                    yield return (EventModelEmitter.SimpleNameOf(supplied), Values.None);
                yield break;
            }
        }
    }

    /// <summary>The constants of the first explicit argument that is an anonymous object, or none.</summary>
    private static Values anonymousBodyValues(IInvocationOperation operation)
    {
        foreach (var argument in operation.Arguments)
        {
            if (argument.ArgumentKind != ArgumentKind.Explicit) continue;
            if (unwrap(argument.Value) is IAnonymousObjectCreationOperation) return valuesOf(argument.Value);
        }

        return Values.None;
    }

    /// <summary>The constants carried by the one explicit argument whose value is a <paramref name="type"/>, or none.</summary>
    private static Values valuesOfAnArgumentTyped(IInvocationOperation operation, string type, Compilation compilation)
    {
        foreach (var argument in operation.Arguments)
        {
            if (argument.ArgumentKind != ArgumentKind.Explicit) continue;
            foreach (var element in elementsOf(argument.Value))
            {
                var types = ProjectedRoles.TypesOf(element, compilation).ToList();
                if (types.Count == 1 && types[0] == type) return valuesOf(element);
            }
        }

        return Values.None;
    }

    /// <summary>A params array, an explicit array or a collection expression is its elements; anything else is itself.</summary>
    private static IEnumerable<IOperation> elementsOf(IOperation value)
    {
        var operand = unwrap(value);
        switch (operand)
        {
            case IArrayCreationOperation { Initializer: { } initializer }:
                return initializer.ElementValues;
            case ICollectionExpressionOperation collection:
                return collection.Elements.Select(x => x is ISpreadOperation spread ? spread.Operand : x);
            default:
                return new[] { operand };
        }
    }

    private static IOperation unwrap(IOperation value)
    {
        while (true)
        {
            switch (value)
            {
                case IConversionOperation conversion:
                    value = conversion.Operand;
                    continue;
                case IParenthesizedOperation parenthesized:
                    value = parenthesized.Operand;
                    continue;
                default:
                    return value;
            }
        }
    }

    /// <summary>
    /// The named constants one argument value carries: a <c>new T(…)</c>'s constant arguments by parameter name
    /// and its initializer's constant assignments, an anonymous object's, a <c>Specify&lt;T&gt;().With(x =&gt; x.Member, constant)</c>
    /// chain's pairs, or a <c>Tagged(value, …)</c>'s inner value. Nothing for a <c>typeof</c>, a variable or a
    /// value nothing constant reaches.
    /// </summary>
    internal static Values valuesOf(IOperation value)
    {
        var operand = unwrap(value);
        var pairs = ImmutableArray.CreateBuilder<(string Key, string Value)>();

        switch (operand)
        {
            case IObjectCreationOperation creation:
                foreach (var argument in creation.Arguments)
                {
                    if (argument.ArgumentKind != ArgumentKind.Explicit || argument.Parameter is null) continue;
                    if (constantText(argument.Value) is { } text) pairs.Add((argument.Parameter.Name, text));
                }

                if (creation.Initializer is { } initializer)
                {
                    foreach (var assignment in initializer.Initializers.OfType<ISimpleAssignmentOperation>())
                    {
                        var member = assignment.Target switch
                        {
                            IPropertyReferenceOperation property => property.Property.Name,
                            IFieldReferenceOperation field => field.Field.Name,
                            _ => null
                        };
                        if (member is not null && constantText(assignment.Value) is { } text) pairs.Add((member, text));
                    }
                }

                break;

            // An anonymous body (WhenPosted(new { Amount = 10 }, route)): its initializer's constants, by member name
            case IAnonymousObjectCreationOperation anonymous:
                foreach (var assignment in anonymous.Initializers.OfType<ISimpleAssignmentOperation>())
                {
                    if (assignment.Target is IPropertyReferenceOperation property && constantText(assignment.Value) is { } text)
                        pairs.Add((property.Property.Name, text));
                }

                break;

            case IInvocationOperation invocation when isBobcat(invocation.TargetMethod.ContainingType, "Specified`1"):
                var chain = new List<(string, string)>();
                var current = (IOperation?)invocation;
                while (unwrap(current!) is IInvocationOperation with && isBobcat(with.TargetMethod.ContainingType, "Specified`1") && with.TargetMethod.Name == "With")
                {
                    if (with.Arguments.Length >= 2 && memberPath(with.Arguments[0].Value) is { } path && constantText(with.Arguments[1].Value) is { } text)
                        chain.Add((path, text));
                    current = with.Instance;
                    if (current is null) break;
                }

                chain.Reverse();
                pairs.AddRange(chain);
                break;

            case IInvocationOperation tagged when isBobcat(tagged.Type as INamedTypeSymbol, "TaggedValue") && tagged.Arguments.Length > 0:
                var first = tagged.Arguments.FirstOrDefault(x => x.Parameter?.Ordinal == 0) ?? tagged.Arguments[0];
                return valuesOf(first.Value);
        }

        return pairs.Count == 0 ? Values.None : new Values(pairs.ToImmutable());
    }

    private static bool isBobcat(INamedTypeSymbol? type, string metadataName)
        => type is not null && type.OriginalDefinition.MetadataName == metadataName && type.ContainingNamespace?.ToDisplayString() == "Bobcat";

    /// <summary><c>x =&gt; x.Address.City</c> is <c>Address.City</c>; a string path is itself; anything else names nothing.</summary>
    private static string? memberPath(IOperation value)
    {
        var operand = unwrap(value);
        if (operand.ConstantValue is { HasValue: true, Value: string path }) return path;

        if (operand is IDelegateCreationOperation delegateCreation) operand = unwrap(delegateCreation.Target);
        if (operand is not IAnonymousFunctionOperation lambda) return null;

        var returned = lambda.Body.Operations.OfType<IReturnOperation>().FirstOrDefault()?.ReturnedValue;
        if (returned is null) return null;

        var segments = new List<string>();
        var member = unwrap(returned);
        while (true)
        {
            switch (member)
            {
                case IPropertyReferenceOperation property:
                    segments.Add(property.Property.Name);
                    member = property.Instance is null ? null : unwrap(property.Instance);
                    continue;
                case IFieldReferenceOperation field:
                    segments.Add(field.Field.Name);
                    member = field.Instance is null ? null : unwrap(field.Instance);
                    continue;
                case IParameterReferenceOperation:
                    segments.Reverse();
                    return segments.Count == 0 ? null : string.Join(".", segments);
                default:
                    return null;
            }
        }
    }

    /// <summary>The constant the argument named <paramref name="parameter"/> carries at this call, or null.</summary>
    private static string? constantOf(IInvocationOperation operation, string parameter)
    {
        var argument = operation.Arguments.FirstOrDefault(x => x.Parameter?.Name == parameter);
        if (argument is null || argument.ArgumentKind == ArgumentKind.DefaultValue) return null;
        return constantText(argument.Value);
    }

    /// <summary>The constants among the values the (params) argument named <paramref name="parameter"/> carries.</summary>
    private static ImmutableArray<string> constantsOf(IInvocationOperation operation, string parameter)
    {
        var argument = operation.Arguments.FirstOrDefault(x => x.Parameter?.Name == parameter);
        if (argument is null || argument.ArgumentKind == ArgumentKind.DefaultValue) return ImmutableArray<string>.Empty;

        return elementsOf(argument.Value).Select(constantText).Where(x => x is not null).Select(x => x!).ToImmutableArray();
    }

    private static readonly Regex whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>The argument named <paramref name="parameter"/> as the test wrote it, whitespace collapsed.</summary>
    private static string? sourceOf(IInvocationOperation operation, string parameter)
    {
        var argument = operation.Arguments.FirstOrDefault(x => x.Parameter?.Name == parameter);
        if (argument is null || argument.ArgumentKind == ArgumentKind.DefaultValue) return null;
        var text = whitespace.Replace(argument.Syntax.ToString(), " ").Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// A compile-time constant as a table cell would spell it: strings verbatim, <c>NULL</c> for null,
    /// <c>true</c>/<c>false</c>, an enum by member name, numbers in the invariant culture. Null when the value
    /// is not a constant.
    /// </summary>
    internal static string? constantText(IOperation value)
    {
        var operand = unwrap(value);
        if (operand is IFieldReferenceOperation { Field: { ContainingType.TypeKind: TypeKind.Enum } field }) return field.Name;
        if (!operand.ConstantValue.HasValue) return null;

        var constant = operand.ConstantValue.Value;
        if (constant is null) return "NULL";
        if (constant is string text) return text;
        if (constant is bool flag) return flag ? "true" : "false";
        if (operand.Type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
        {
            var member = enumType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, constant));
            if (member is not null) return member.Name;
        }

        return constant is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture)
            : Convert.ToString(constant, CultureInfo.InvariantCulture) ?? "";
    }

    // ---------------------------------------------------------------- emitting

    /// <summary>The body as a C# object creation of JasperFx's <c>SpecificationBody</c>, every name <c>global::</c>-qualified.</summary>
    public static string Emit(Body body) => Emit(body, null);

    /// <summary>
    /// The same, with the Example Mapping rule the specification claims (bobcat#575) as the body's <c>Rule</c>,
    /// so a body on the wire agrees with the binding's claim. <c>SpecificationBody.Rule</c> is JasperFx 3.18's,
    /// as old as the body itself.
    /// </summary>
    public static string Emit(Body body, string? rule)
    {
        var members = new List<string>();
        if (body.Status != "Normal") members.Add($"Status = {Ns}.SpecificationStatus.{body.Status}");
        if (rule is not null) members.Add($"Rule = {literal(rule)}");

        if (body.GivenEvents.Length > 0)
        {
            var items = body.GivenEvents.Select(x =>
            {
                var init = new List<string>();
                if (x.Values.Count > 0) init.Add($"Values = {values(x.Values)}");
                if (x.Stream is not null) init.Add($"Stream = {literal(x.Stream)}");
                return $"new({literal(x.Event)}){initializer(init)}";
            });
            members.Add($"GivenEvents = new {Ns}.GivenEventDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        if (body.Context.Length > 0)
        {
            var items = body.Context.Select(x =>
            {
                var init = new List<string>();
                if (x.Values.Count > 0) init.Add($"Values = {values(x.Values)}");
                return $"new({literal(x.ReadModel)}){initializer(init)}";
            });
            members.Add($"Context = new {Ns}.ContextReadModelDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        if (body.Act is { } act)
        {
            var init = new List<string>();
            if (act.Subject is not null) init.Add($"Subject = {literal(act.Subject)}");
            if (act.Values.Count > 0) init.Add($"Values = {values(act.Values)}");
            if (act.Method is not null) init.Add($"Method = {literal(act.Method)}");
            if (act.Route is not null) init.Add($"Route = {literal(act.Route)}");
            if (act.By is not null) init.Add($"By = {literal(act.By)}");
            members.Add($"Act = new {Ns}.SpecificationActDescriptor({Ns}.SpecificationActKind.{act.Kind}){initializer(init)}");
        }

        if (body.Outcomes.Length > 0)
        {
            var items = body.Outcomes.Select(x =>
            {
                var init = new List<string>();
                if (x.Subject is not null) init.Add($"Subject = {literal(x.Subject)}");
                if (x.Values.Count > 0) init.Add($"Values = {values(x.Values)}");
                if (x.Stream is not null) init.Add($"Stream = {literal(x.Stream)}");
                if (x.Shape is not null) init.Add($"Shape = {Ns}.SpecificationReadModelShape.{x.Shape}");
                if (x.Match is not null) init.Add($"Match = {Ns}.SpecificationMatchMode.{x.Match}");
                if (x.Reason is not null) init.Add($"Reason = {literal(x.Reason)}");
                if (x.RefusalKind is not null) init.Add($"RefusalKind = {Ns}.SpecificationRefusalKind.{x.RefusalKind}");
                if (x.Mentioned.Length > 0) init.Add($"Mentioned = {strings(x.Mentioned)}");
                if (x.Scheduled) init.Add("Scheduled = true");
                if (x.Query is not null) init.Add($"Query = {literal(x.Query)}");
                if (x.Conflicting.Length > 0) init.Add($"Conflicting = {strings(x.Conflicting)}");
                if (x.NotConflicting.Length > 0) init.Add($"NotConflicting = {strings(x.NotConflicting)}");
                return $"new({Ns}.SpecificationOutcomeKind.{x.Kind}){initializer(init)}";
            });
            members.Add($"Outcomes = new {Ns}.SpecificationOutcomeDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        return members.Count == 0 ? $"new {Ns}.SpecificationBody()" : $"new {Ns}.SpecificationBody{initializer(members)}";
    }

    private static string initializer(List<string> members)
        => members.Count == 0 ? "" : $" {{ {string.Join(", ", members)} }}";

    private static string values(Values values)
        => "new global::System.Collections.Generic.Dictionary<string, string> { "
           + string.Join(", ", values.Pairs.Select(x => $"[{literal(x.Key)}] = {literal(x.Value)}")) + " }";

    private static string strings(ImmutableArray<string> items)
        => $"new string[] {{ {string.Join(", ", items.Select(literal))} }}";

    private static string literal(string text)
        => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
}
