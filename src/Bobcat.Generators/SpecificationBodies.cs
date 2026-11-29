using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#862: a projected specification's steps lowered to JasperFx's <c>SpecificationBody</c> — the givens, the
/// one act and the outcomes, in the kinds Bobcat's scenario model has (<c>CuratedScenario.Model</c>, bobcat#846) —
/// so the generated manifest and the Event Model source carry the example a spec states, the Specified rung of
/// what an import's <c>LinksToSpecification(identity, body)</c> declares.
/// </summary>
/// <remarks>
/// <para>
/// <b>The same walk as <see cref="ProjectedRoles"/>, read for what each step says rather than which types it
/// names.</b> A call with an <c>ArrangedEvent</c> role is a given, on the stream its <c>Aggregate</c> (or
/// <c>Context</c>) role names; the LAST act — a <c>Command</c> role, a trigger, <c>[EventModelAct]</c>, or a clock /
/// scheduled step — is the act, with its trigger read off the same <see cref="ProjectedRoles.Reading"/> the Event
/// Model uses; an <c>Event</c> role is an emitted event, a <c>ReadModel</c> role (with no read trigger) a read-model
/// outcome, a <c>Message</c> role a caused message. The steps the vocabulary states with no attribute — a tenant, the
/// clock, time passing, the scheduled run, a refusal, nothing emitted, a boundary — are matched by their
/// WolverineFx.Bobcat names, the same bounded softening <c>SpecificationManifest.inferCommand</c> already makes.
/// </para>
/// <para>
/// <b>Values are literal text, or nothing.</b> <c>Specify&lt;T&gt;().With(x =&gt; x.Member, "v")</c>, <c>new T("v", 2)</c>
/// (by parameter name) and an object or anonymous initializer give a member its text where the argument is a
/// constant: strings as written, numbers and booleans invariant, an enum by member name, <c>null</c> as <c>NULL</c>.
/// A variable, a <c>Guid.NewGuid()</c>, a nested partial object give nothing, never a guess.
/// </para>
/// <para>
/// <b>An act that cannot be lowered leaves the body null.</b> A <c>WhenActing</c>, a <c>WhenTracked</c>, a project
/// helper whose act cannot be read: the body is the example, and an example whose act is unknown says less than
/// no body. Assertions the body has no kind for (<c>ThenHandled</c>, a saga step) are simply not in it.
/// </para>
/// </remarks>
internal static class SpecificationBodies
{
    public const string BodyTypeName = "JasperFx.Events.EventModeling.SpecificationBody";
    private const string Ns = "global::JasperFx.Events.EventModeling";
    private const string Dictionary = "global::System.Collections.Generic.Dictionary<string, string>";

    // ---- the steps that carry no Event Model attribute, by their WolverineFx.Bobcat names ----

    private static readonly HashSet<string> NamedSteps = new(StringComparer.Ordinal)
    {
        "ForTenant", "GivenTheDateIs", "GivenTheTimeIs", "WhenTimePasses", "WhenTheClockAdvancesBy",
        "WhenScheduledMessagesAreExecuted", "ThenRefusedWith", "ThenRefusedWithProblem", "ThenNotFound", "ThenNoEvents",
        "ThenNothingEmitted", "ThenTheConsistencyBoundaryIs", "ThenAConcurrentEventWouldConflict",
        "ThenAConcurrentEventWouldNotConflict",
    };

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    // ---- the lowered body ----

    private sealed class Element
    {
        public string Type = "";
        public List<KeyValuePair<string, string>> Values = new();
    }

    private sealed class Given
    {
        public string Event = "";
        public string? Stream;
        public List<KeyValuePair<string, string>> Values = new();
    }

    private sealed class Context
    {
        public string ReadModel = "";
        public List<KeyValuePair<string, string>> Values = new();
    }

    private sealed class Act
    {
        public string Kind = "";
        public string? Subject;
        public string? Method;
        public string? Route;
        public string? By;
        public List<KeyValuePair<string, string>> Values = new();
    }

    private sealed class Outcome
    {
        public string Kind = "";
        public string? Subject;
        public string? Stream;
        public string? Shape;
        public string? Match;
        public string? Reason;
        public string? RefusalKind;
        public bool Scheduled;
        public string? Query;
        public List<KeyValuePair<string, string>> Values = new();
        public List<string> Mentioned = new();
        public List<string> Conflicting = new();
        public List<string> NotConflicting = new();
    }

    private sealed class ActCall
    {
        public string Name = "";
        public Element? Command;
        public Act? Named;
    }

    private sealed class Lowered
    {
        public readonly List<Given> Givens = new();
        public readonly List<Context> Context = new();
        public string? Clock;
        public string? Tenant;
        public ActCall? LastAct;
        public readonly List<Outcome> Outcomes = new();
        public bool Unlowerable;

        public bool SaysNothing => Givens.Count == 0 && Context.Count == 0 && Clock is null && Tenant is null
                                   && LastAct is null && Outcomes.Count == 0;
    }

    /// <summary>
    /// The C# expression constructing the body <paramref name="method"/>'s steps state, <c>global::</c>-qualified
    /// for generated code; null when the test states nothing the body can carry, or its act cannot be lowered.
    /// <paramref name="roles"/> is the test's reading after any bound command was adopted: the act and its trigger
    /// are taken from it, so the body and the slice cannot disagree about what the act is.
    /// </summary>
    public static string? Lower(MethodDeclarationSyntax method, SemanticModel model, ProjectedRoles.Reading roles, CancellationToken ct)
    {
        SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null) return null;

        var compilation = model.Compilation;
        var couldAct = ProjectedRoles.NamesThatCouldAct(compilation, ct);
        var lowered = new Lowered();

        foreach (var invocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (StepCallCandidates.NameOf(invocation) is not { } name) continue;
            if (!couldAct.Contains(name) && !NamedSteps.Contains(name)) continue;
            // A call in a lambda or a local function may run once, many times or never: not a step the test makes
            if (ProjectedRoles.IsDeferred(invocation, body)) continue;
            if (model.GetOperation(invocation, ct) is not IInvocationOperation operation) continue;

            read(operation, invocation, name, lowered, compilation);
        }

        var act = resolveAct(lowered, roles);
        if (lowered.Unlowerable || (roles.HasAct && act is null)) return null;
        if (lowered.SaysNothing && act is null) return null;

        return emit(lowered, act);
    }

    // ---- reading one call ----

    private static void read(IInvocationOperation operation, InvocationExpressionSyntax invocation, string name, Lowered lowered, Compilation compilation)
    {
        var target = operation.TargetMethod;
        var (carrier, roleAttributes) = ProjectedRoles.AttributesOf(target, ProjectedRoles.RoleAttributeName);

        // The role-less steps first: ThenTheConsistencyBoundaryIs<TModel> also carries an Aggregate role
        if (NamedSteps.Contains(name))
        {
            readNamed(operation, invocation, name, lowered, compilation);
            return;
        }

        var declaresAct = ProjectedRoles.AttributesOf(target, ProjectedRoles.TriggerAttributeName).Carrier is not null
                          || ProjectedRoles.AttributesOf(target, ProjectedRoles.ActAttributeName).Carrier is not null;
        if (carrier is null && !declaresAct) return;

        var byRole = new Dictionary<string, List<Element>>(StringComparer.Ordinal);
        foreach (var role in roleAttributes)
        {
            if (role.ConstructorArguments.Length < 2) continue;
            if (ProjectedRoles.RoleWordOf(role.ConstructorArguments[0]) is not { } word) continue;
            if (role.ConstructorArguments[1].Value is not string from) continue;

            if (!byRole.TryGetValue(word, out var elements)) byRole[word] = elements = new List<Element>();
            elements.AddRange(elementsFrom(operation, carrier!, from, compilation));
        }

        string? one(string word) => byRole.TryGetValue(word, out var found) && found.Count > 0 ? found[0].Type : null;

        // Givens: arranged events on the stream the call names; a context stream is also a context read model
        if (byRole.TryGetValue(EventModelEmitter.Consumed, out var arranged))
        {
            var stream = one(EventModelEmitter.Aggregate) ?? one(EventModelEmitter.Context);
            foreach (var element in arranged)
                lowered.Givens.Add(new Given { Event = element.Type, Stream = stream, Values = element.Values });
        }

        if (byRole.TryGetValue(EventModelEmitter.Context, out var contexts))
        {
            foreach (var element in contexts)
                if (!lowered.Context.Any(x => x.ReadModel == element.Type)) lowered.Context.Add(new Context { ReadModel = element.Type });
        }

        if (byRole.TryGetValue(EventModelEmitter.ArrangedReadModel, out var arrangedReadModels))
        {
            // GivenReadModel<T>(document): the stored document's values are in the argument, not on the type
            var values = operation.Arguments.Where(x => x.ArgumentKind == ArgumentKind.Explicit)
                .Select(x => literalValues(x.Value)).FirstOrDefault(x => x.Count > 0) ?? new List<KeyValuePair<string, string>>();
            foreach (var element in arrangedReadModels)
                lowered.Context.Add(new Context { ReadModel = element.Type, Values = values });
        }

        // The act: the last call that is one. Its kind comes from the Reading; only the values are read here
        var isCommand = byRole.ContainsKey(EventModelEmitter.Command);
        if (isCommand || declaresAct)
        {
            lowered.LastAct = new ActCall
            {
                Name = name,
                Command = byRole.TryGetValue(EventModelEmitter.Command, out var commands) && commands.Count > 0 ? commands[0] : null,
            };

            // A read act (WhenReading<T>) asserts nothing; the read model is the act's subject, resolved later
            if (byRole.ContainsKey(EventModelEmitter.ReadModel) && ProjectedRoles.IsReadTrigger(target)) return;
        }

        // Outcomes, in source order
        if (byRole.TryGetValue(EventModelEmitter.Event, out var emitted))
        {
            var stream = one(EventModelEmitter.Aggregate);
            foreach (var element in emitted)
            {
                var outcome = new Outcome { Kind = "EventEmitted", Subject = element.Type, Stream = stream, Values = element.Values };
                // TheEvent<T>() beside ThenEvents(typeof(T)) names the same event twice; one claim, stated once
                if (element.Values.Count == 0 && lowered.Outcomes.Any(x => x.Kind == "EventEmitted" && x.Subject == outcome.Subject && x.Values.Count == 0 && x.Stream == stream))
                    continue;
                lowered.Outcomes.Add(outcome);
            }
        }

        if (byRole.TryGetValue(EventModelEmitter.ReadModel, out var readModels) && !ProjectedRoles.IsReadTrigger(target))
        {
            // ThenReadModel<T>(id, expected): the expected document's values, when an argument gives them
            var values = operation.Arguments.Where(x => x.ArgumentKind == ArgumentKind.Explicit)
                .Select(x => literalValues(x.Value)).FirstOrDefault(x => x.Count > 0) ?? new List<KeyValuePair<string, string>>();
            foreach (var element in readModels)
            {
                lowered.Outcomes.Add(new Outcome
                {
                    Kind = "ReadModel",
                    Subject = element.Type,
                    Shape = values.Count > 0 ? "Partial" : "Single",
                    Match = "Subset",
                    Values = values,
                });
            }
        }

        if (byRole.TryGetValue(EventModelEmitter.Message, out var messages))
        {
            foreach (var element in messages)
            {
                lowered.Outcomes.Add(new Outcome
                {
                    Kind = "MessageCaused",
                    Subject = element.Type,
                    Values = element.Values,
                    Scheduled = name.IndexOf("Schedul", StringComparison.Ordinal) >= 0,
                });
            }
        }
    }

    private static void readNamed(IInvocationOperation operation, InvocationExpressionSyntax invocation, string name, Lowered lowered, Compilation compilation)
    {
        // A params argument is ParamArray, not Explicit: ThenRefusedWith(reason, 50m) mentions the 50
        var explicitArguments = operation.Arguments.Where(x => x.ArgumentKind != ArgumentKind.DefaultValue).ToList();
        string? firstText() => invocation.ArgumentList.Arguments.Count > 0 ? sourceText(invocation.ArgumentList.Arguments[0].Expression) : null;
        string? firstConstant() => explicitArguments.Count > 0 ? constantText(explicitArguments[0].Value) : null;

        switch (name)
        {
            case "ForTenant":
                if (firstConstant() is { } tenant) lowered.Tenant = tenant;
                return;

            case "GivenTheDateIs":
            case "GivenTheTimeIs":
                if (firstText() is { } clock) lowered.Clock = clock;
                return;

            case "WhenTimePasses":
            case "WhenTheClockAdvancesBy":
                lowered.LastAct = new ActCall { Name = name, Named = new Act { Kind = "TimeAdvances", By = firstText() ?? "" } };
                return;

            case "WhenScheduledMessagesAreExecuted":
                lowered.LastAct = new ActCall { Name = name, Named = new Act { Kind = "ScheduledMessagesExecute" } };
                return;

            case "ThenRefusedWith":
            {
                // ThenRefusedWith<TException>(expected) refuses with the exception; ThenRefusedWith(reason, mentioning…) with prose
                var exception = operation.TargetMethod.TypeArguments.Length == 1 ? operation.TargetMethod.TypeArguments[0].Name : null;
                var reason = exception ?? firstConstant() ?? "refused";
                var mentioned = exception is null
                    ? explicitArguments.Skip(1).SelectMany(x => constantTexts(x.Value)).ToList()
                    : new List<string>();
                lowered.Outcomes.Add(new Outcome { Kind = "Refusal", Reason = reason, RefusalKind = "Refused", Mentioned = mentioned });
                return;
            }

            case "ThenRefusedWithProblem":
                lowered.Outcomes.Add(new Outcome { Kind = "Refusal", Reason = firstConstant() ?? "problem details", RefusalKind = "ProblemDetails" });
                return;

            case "ThenNotFound":
                lowered.Outcomes.Add(new Outcome { Kind = "Refusal", Reason = "not found", RefusalKind = "NotFound" });
                return;

            case "ThenNoEvents":
            case "ThenNothingEmitted":
                lowered.Outcomes.Add(new Outcome { Kind = "NothingEmitted" });
                return;

            case "ThenTheConsistencyBoundaryIs":
                lowered.Outcomes.Add(new Outcome { Kind = "BoundaryExpectation", Query = firstText() ?? "" });
                return;

            case "ThenAConcurrentEventWouldConflict":
            case "ThenAConcurrentEventWouldNotConflict":
            {
                var boundary = lowered.Outcomes.LastOrDefault(x => x.Kind == "BoundaryExpectation");
                if (boundary is null) return;

                var eventType = operation.TargetMethod.TypeArguments.Length == 1
                    ? simpleNameOrNull(operation.TargetMethod.TypeArguments[0], compilation)
                    : explicitArguments.Count > 0 ? elementsOf(explicitArguments[0].Value, compilation).FirstOrDefault()?.Type : null;
                if (eventType is null) return;

                (name == "ThenAConcurrentEventWouldConflict" ? boundary.Conflicting : boundary.NotConflicting).Add(eventType);
                return;
            }
        }
    }

    /// <summary>
    /// The act as the body states it, from the Reading's act and trigger plus the values the last act call gave;
    /// null when the test makes no act, or one whose kind cannot be known (then the body is null too).
    /// </summary>
    private static Act? resolveAct(Lowered lowered, ProjectedRoles.Reading roles)
    {
        var last = lowered.LastAct;

        // A clock move or the scheduled run is an act the Reading never sees; LastAct is the last act call in source
        // order, so when it is one of those, it is the act and an earlier command was arrangement
        if (last?.Named is { } named) return named;

        if (!roles.HasAct)
        {
            if (last is not null) lowered.Unlowerable = true;
            return null;
        }

        // Values only from the call the Reading says is the act; a wrapped helper's act has none to read
        var values = last is not null && last.Name == roles.ActMethod ? last.Command?.Values : null;

        if (roles.ReadAct is { } read)
            return new Act { Kind = "ReadModelQueried", Subject = EventModelEmitter.SimpleNameOf(read) };

        if (roles.TriggerKind == "Http")
        {
            return new Act
            {
                Kind = "HttpRequest",
                Method = roles.HttpMethod ?? "POST",
                Route = roles.TriggerRoute,
                Subject = roles.Act is { } http ? EventModelEmitter.SimpleNameOf(http) : null,
                Values = values ?? new List<KeyValuePair<string, string>>(),
            };
        }

        if (roles.Act is { } command)
        {
            var method = roles.ActMethod ?? "";
            return new Act
            {
                Kind = method.IndexOf("Publish", StringComparison.Ordinal) >= 0 ? "MessagePublished" : "MessageReceived",
                Subject = EventModelEmitter.SimpleNameOf(command),
                Values = values ?? new List<KeyValuePair<string, string>>(),
            };
        }

        // WhenActing, WhenTracked, WhenReceived(someObject): an act, but not one the body can state
        lowered.Unlowerable = true;
        return null;
    }

    // ---- elements and values ----

    /// <summary>The types <paramref name="from"/> names at this call, each with the values its argument gives.</summary>
    private static IEnumerable<Element> elementsFrom(IInvocationOperation operation, IMethodSymbol carrier, string from, Compilation compilation)
    {
        var definition = operation.TargetMethod.OriginalDefinition;
        for (var i = 0; i < definition.TypeParameters.Length; i++)
        {
            if (definition.TypeParameters[i].Name != from) continue;
            if (i < operation.TargetMethod.TypeArguments.Length
                && ProjectedRoles.TypeArgumentOrNull(operation.TargetMethod.TypeArguments[i], compilation) is { } type)
                yield return new Element { Type = EventModelEmitter.SimpleNameOf(type) };
            yield break;
        }

        foreach (var argument in operation.Arguments)
        {
            if (argument.Parameter?.Name != from) continue;
            if (argument.ArgumentKind == ArgumentKind.DefaultValue) yield break;

            foreach (var element in elementsOf(argument.Value, compilation)) yield return element;
            yield break;
        }

        for (var type = carrier.ContainingType; type is not null; type = type.ContainingType)
        {
            var parameters = type.OriginalDefinition.TypeParameters;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Name != from) continue;
                if (i < type.TypeArguments.Length && ProjectedRoles.TypeArgumentOrNull(type.TypeArguments[i], compilation) is { } supplied)
                    yield return new Element { Type = EventModelEmitter.SimpleNameOf(supplied) };
                yield break;
            }
        }
    }

    /// <summary>The application types one argument value names, with the literal values each gives.</summary>
    private static IEnumerable<Element> elementsOf(IOperation? value, Compilation compilation)
    {
        value = unwrap(value);
        if (value is null) yield break;

        switch (value)
        {
            case ITypeOfOperation typeOf:
                if (simpleNameOrNull(typeOf.TypeOperand, compilation) is { } operand) yield return new Element { Type = operand };
                yield break;

            case IArrayCreationOperation { Initializer: { } initializer }:
                foreach (var element in initializer.ElementValues)
                foreach (var found in elementsOf(element, compilation))
                    yield return found;
                yield break;

            case ICollectionExpressionOperation collection:
                foreach (var element in collection.Elements)
                foreach (var found in elementsOf(element is ISpreadOperation spread ? spread.Operand : element, compilation))
                    yield return found;
                yield break;
        }

        if (value.Type is not INamedTypeSymbol named) yield break;

        if (ProjectedRoles.IsBobcatType(named, "Specified`1") || ProjectedRoles.IsBobcatType(named, "ExpectedValue`1"))
        {
            if (simpleNameOrNull(named.TypeArguments[0], compilation) is { } specified)
                yield return new Element { Type = specified, Values = literalValues(value) };
            yield break;
        }

        if (ProjectedRoles.IsBobcatType(named, "TaggedValue"))
        {
            if (value is IInvocationOperation { Arguments.Length: > 0 } tagged)
            {
                var first = tagged.Arguments.FirstOrDefault(x => x.Parameter?.Ordinal == 0) ?? tagged.Arguments[0];
                foreach (var found in elementsOf(first.Value, compilation)) yield return found;
            }

            yield break;
        }

        if (simpleNameOrNull(named, compilation) is { } concrete)
            yield return new Element { Type = concrete, Values = literalValues(value) };
    }

    private static string? simpleNameOrNull(ITypeSymbol type, Compilation compilation)
        => ProjectedRoles.QualifiedOrNull(type, compilation) is { } qualified ? EventModelEmitter.SimpleNameOf(qualified) : null;

    /// <summary>
    /// Member → literal text for one value: a <c>Specify&lt;T&gt;().With(…)</c> chain, a <c>new T(…)</c> with its constant
    /// arguments by parameter name and its initializer, or an anonymous object's initializer. Nothing for anything else.
    /// </summary>
    private static List<KeyValuePair<string, string>> literalValues(IOperation? value)
    {
        var values = new List<KeyValuePair<string, string>>();
        value = unwrap(value);

        switch (value)
        {
            case IObjectCreationOperation creation:
                foreach (var argument in creation.Arguments)
                {
                    if (argument.ArgumentKind != ArgumentKind.Explicit || argument.Parameter is null) continue;
                    if (constantText(argument.Value) is { } text) values.Add(new KeyValuePair<string, string>(argument.Parameter.Name, text));
                }

                if (creation.Initializer is { } initializer) addAssignments(initializer.Initializers, values);
                break;

            case IAnonymousObjectCreationOperation anonymous:
                addAssignments(anonymous.Initializers, values);
                break;

            case IInvocationOperation invocation:
            {
                // Outermost call first in the tree, so each With is put before the ones already read
                var specified = new List<KeyValuePair<string, string>>();
                IOperation? current = invocation;
                while (unwrap(current) is IInvocationOperation call
                       && call.TargetMethod.ContainingType is { } owner && ProjectedRoles.IsBobcatType(owner, "Specified`1"))
                {
                    if (call.TargetMethod.Name == "With" && call.Arguments.Length >= 2
                        && pathOf(call.Arguments[0].Value) is { } path && constantText(call.Arguments[1].Value) is { } text)
                        specified.Insert(0, new KeyValuePair<string, string>(path, text));

                    current = call.Instance;
                }

                values.AddRange(specified);
                break;
            }
        }

        return values;
    }

    private static void addAssignments(IEnumerable<IOperation> initializers, List<KeyValuePair<string, string>> values)
    {
        foreach (var initializer in initializers)
        {
            if (initializer is not ISimpleAssignmentOperation { Target: IMemberReferenceOperation member } assignment) continue;
            if (constantText(assignment.Value) is { } text) values.Add(new KeyValuePair<string, string>(member.Member.Name, text));
        }
    }

    /// <summary>The member path a <c>With</c> names: <c>x =&gt; x.Address.City</c> as <c>Address.City</c>, or the string overload's path.</summary>
    private static string? pathOf(IOperation? argument)
    {
        argument = unwrap(argument);
        if (argument is not null && argument.ConstantValue.HasValue && argument.ConstantValue.Value is string path) return path;

        // A lambda converted to a delegate or to an expression tree: either way the function is what names the member
        var lambda = argument switch
        {
            IDelegateCreationOperation { Target: IAnonymousFunctionOperation target } => target,
            IAnonymousFunctionOperation function => function,
            _ => null,
        };
        if (lambda is null) return null;

        IOperation? body = lambda.Body;
        if (body is IBlockOperation block)
        {
            var returns = block.Operations.OfType<IReturnOperation>().ToList();
            if (returns.Count != 1) return null;
            body = returns[0].ReturnedValue;
        }

        var segments = new List<string>();
        var current = unwrap(body);
        while (current is IMemberReferenceOperation member)
        {
            segments.Insert(0, member.Member.Name);
            current = unwrap(member.Instance);
        }

        return segments.Count > 0 && current is IParameterReferenceOperation ? string.Join(".", segments) : null;
    }

    private static IOperation? unwrap(IOperation? value)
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

    /// <summary>Every constant among the elements of a <c>params</c> argument, or the one constant it is.</summary>
    private static IEnumerable<string> constantTexts(IOperation? value)
    {
        value = unwrap(value);
        switch (value)
        {
            case IArrayCreationOperation { Initializer: { } initializer }:
                foreach (var element in initializer.ElementValues)
                    if (constantText(element) is { } text) yield return text;
                yield break;

            case ICollectionExpressionOperation collection:
                foreach (var element in collection.Elements)
                    if (constantText(element) is { } text) yield return text;
                yield break;

            default:
                if (constantText(value) is { } one) yield return one;
                yield break;
        }
    }

    /// <summary>A constant as cell text: a string as written, a number or boolean invariant, an enum by member name, null as <c>NULL</c>; null for anything else.</summary>
    private static string? constantText(IOperation? value)
    {
        value = unwrap(value);
        if (value is null || !value.ConstantValue.HasValue) return null;

        var constant = value.ConstantValue.Value;
        if (constant is null) return "NULL";

        if (value.Type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
        {
            return enumType.GetMembers().OfType<IFieldSymbol>()
                       .FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, constant))?.Name
                   ?? Convert.ToString(constant, CultureInfo.InvariantCulture);
        }

        return constant switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => constant.ToString(),
        };
    }

    /// <summary>An argument as the test wrote it, on one line.</summary>
    private static string sourceText(ExpressionSyntax expression) => Whitespace.Replace(expression.ToString(), " ").Trim();

    // ---- emitting the expression ----

    private static string emit(Lowered lowered, Act? act)
    {
        var members = new List<string>();

        if (lowered.Givens.Count > 0)
        {
            var items = lowered.Givens.Select(g =>
            {
                var init = new List<string>();
                if (g.Values.Count > 0) init.Add($"Values = {dictionary(g.Values)}");
                if (g.Stream is not null) init.Add($"Stream = {literal(g.Stream)}");
                return $"new({literal(g.Event)}){initializer(init)}";
            });
            members.Add($"GivenEvents = new {Ns}.GivenEventDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        if (lowered.Context.Count > 0)
        {
            var items = lowered.Context.Select(c =>
            {
                var init = new List<string>();
                if (c.Values.Count > 0) init.Add($"Values = {dictionary(c.Values)}");
                return $"new({literal(c.ReadModel)}){initializer(init)}";
            });
            members.Add($"Context = new {Ns}.ContextReadModelDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        if (lowered.Clock is not null) members.Add($"Clock = {literal(lowered.Clock)}");
        if (lowered.Tenant is not null) members.Add($"Tenant = {literal(lowered.Tenant)}");

        if (act is not null)
        {
            var init = new List<string>();
            if (act.Subject is not null) init.Add($"Subject = {literal(act.Subject)}");
            if (act.Values.Count > 0) init.Add($"Values = {dictionary(act.Values)}");
            if (act.Method is not null) init.Add($"Method = {literal(act.Method)}");
            if (act.Route is not null) init.Add($"Route = {literal(act.Route)}");
            if (act.By is not null) init.Add($"By = {literal(act.By)}");
            members.Add($"Act = new {Ns}.SpecificationActDescriptor({Ns}.SpecificationActKind.{act.Kind}){initializer(init)}");
        }

        if (lowered.Outcomes.Count > 0)
        {
            var items = lowered.Outcomes.Select(o =>
            {
                var init = new List<string>();
                if (o.Subject is not null) init.Add($"Subject = {literal(o.Subject)}");
                if (o.Values.Count > 0) init.Add($"Values = {dictionary(o.Values)}");
                if (o.Stream is not null) init.Add($"Stream = {literal(o.Stream)}");
                if (o.Shape is not null) init.Add($"Shape = {Ns}.SpecificationReadModelShape.{o.Shape}");
                if (o.Match is not null) init.Add($"Match = {Ns}.SpecificationMatchMode.{o.Match}");
                if (o.Reason is not null) init.Add($"Reason = {literal(o.Reason)}");
                if (o.RefusalKind is not null) init.Add($"RefusalKind = {Ns}.SpecificationRefusalKind.{o.RefusalKind}");
                if (o.Mentioned.Count > 0) init.Add($"Mentioned = {strings(o.Mentioned)}");
                if (o.Scheduled) init.Add("Scheduled = true");
                if (o.Query is not null) init.Add($"Query = {literal(o.Query)}");
                if (o.Conflicting.Count > 0) init.Add($"Conflicting = {strings(o.Conflicting)}");
                if (o.NotConflicting.Count > 0) init.Add($"NotConflicting = {strings(o.NotConflicting)}");
                return $"new({Ns}.SpecificationOutcomeKind.{o.Kind}){initializer(init)}";
            });
            members.Add($"Outcomes = new {Ns}.SpecificationOutcomeDescriptor[] {{ {string.Join(", ", items)} }}");
        }

        return members.Count == 0 ? $"new {Ns}.SpecificationBody()" : $"new {Ns}.SpecificationBody{initializer(members)}";
    }

    private static string initializer(List<string> members) => members.Count == 0 ? "" : $" {{ {string.Join(", ", members)} }}";

    private static string dictionary(List<KeyValuePair<string, string>> values)
        => $"new {Dictionary} {{ {string.Join(", ", values.Select(x => $"[{literal(x.Key)}] = {literal(x.Value)}"))} }}";

    private static string strings(List<string> values) => $"new string[] {{ {string.Join(", ", values.Select(literal))} }}";

    private static string literal(string text)
    {
        var sb = new StringBuilder(text.Length + 2);
        sb.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default: sb.Append(c); break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }
}
