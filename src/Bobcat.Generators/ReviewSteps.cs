using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#967: a projected specification's Given/When/Then read from its source, so it can be reviewed
/// <b>without running it</b>, values and all.
/// </summary>
/// <remarks>
/// <para>
/// <b>What a step is.</b> A call to a method carrying <c>[StepText]</c> (a vocabulary that records its
/// own sentence at run time declares how it reads), to a step helper (<c>[Given]</c>, <c>[BobcatStep]</c>,
/// …, its template filled in), or to a vocabulary method <see cref="VocabularyCalls"/> recognises, or any
/// other method opening with Given/When/Then that the test calls on itself, rendered from its name and its
/// arguments. A method in the project's own source that makes such calls is followed into, so its steps
/// land in the specification that called it. Marker comments are steps too, as they are at run time.
/// </para>
/// <para>
/// <b>What a value is.</b> Arguments are evaluated over the operation tree with the parameters of any
/// helper bound to what its caller passed: constants, <c>new T(…)</c>, <c>Specify&lt;T&gt;().With(…)</c>,
/// helper methods and properties in source (<see cref="MaxDepth"/> levels), <c>??</c> and <c>? :</c> when
/// the condition folds. A field, local or parameter that is not a constant is an identity, <c>#theCart</c>,
/// the name the run time gives it. <b>Anything it cannot follow renders as its source expression</b> and is
/// listed in the step's <see cref="Step.Unreadable"/>: a step is never silent and never guessed at.
/// </para>
/// </remarks>
internal static partial class ReviewSteps
{
    /// <summary>How deep helpers are followed, for values and for steps alike.</summary>
    public const int MaxDepth = 3;

    /// <summary>The run time's <c>ScenarioValues.InlineLimit</c>: past it, a list of values moves to a grid.</summary>
    public const int InlineLimit = 120;

    internal const string StepTextAttributeName = StepAttributes.StepTextAttributeName;

    internal sealed class Step
    {
        /// <summary>The keyword as the specification reads it, <c>And</c> for a repeat.</summary>
        public string Keyword = "";

        /// <summary>Given, When or Then; empty for a step that spells no keyword.</summary>
        public string Kind = "";

        public string Text = "";

        /// <summary>Where the values sit in <see cref="Text"/>.</summary>
        public readonly List<(int Start, int Length)> Values = new();

        public List<string>? GridColumns;
        public List<List<string>>? GridRows;

        /// <summary>A constant table handed to the step, as written.</summary>
        public string? Table;

        /// <summary>The source expressions this step could not follow, each left verbatim in the text.</summary>
        public readonly List<string> Unreadable = new();

        /// <summary>
        /// The arguments the call passes that its text never states (bobcat#987), as name and value: two steps can
        /// read alike and arrange different things. A null value is one the generator could not follow.
        /// </summary>
        public readonly List<(string Name, string? Value)> Unstated = new();

        /// <summary><c>template</c>, <c>step</c>, <c>inferred</c>, <c>marker</c> or <c>unreadable</c>.</summary>
        public string Origin = "";

        /// <summary>The vocabulary method as <c>Type.Method</c>; null for a marker comment.</summary>
        public string? Grammar;

        public int Line;
        public int Depth;
    }

    internal sealed class Review
    {
        public readonly List<Step> Steps = new();
        public string SourceHash = "";
        public string FilePath = "";
        public int Line;
    }

    // ---- values -------------------------------------------------------------------------------

    private abstract class V
    {
        public virtual bool IsNull => false;
    }

    private sealed class Lit(string text, bool isString) : V
    {
        public readonly string Text = text;
        public readonly bool IsString = isString;
    }

    private sealed class NullV : V
    {
        public static readonly NullV Instance = new();
        public override bool IsNull => true;
    }

    private sealed class Id(string name) : V
    {
        public readonly string Name = name;
    }

    /// <summary>A theory's own parameter: a value each example row supplies.</summary>
    private sealed class Param(string name) : V
    {
        public readonly string Name = name;
    }

    /// <summary>A fresh id nothing names, which the run time names after the member holding it.</summary>
    private sealed class NewId : V
    {
        public static readonly NewId Instance = new();
    }

    private sealed class Obj(string type) : V
    {
        public readonly string Type = type;
        public readonly List<KeyValuePair<string, V>> Members = new();

        /// <summary>The tags an arranged or expected event carries (DCB), as the run time shows them after it.</summary>
        public List<V> Tags = new();

        public Obj Copy()
        {
            var copy = new Obj(Type) { Tags = Tags.ToList() };
            copy.Members.AddRange(Members);
            return copy;
        }

        public Obj With(string member, V value)
        {
            var copy = new Obj(Type) { Tags = Tags.ToList() };
            copy.Members.AddRange(Members.Where(m => m.Key != member));
            copy.Members.Add(new KeyValuePair<string, V>(member, value));
            return copy;
        }
    }

    private sealed class ListV(List<V> items) : V
    {
        public readonly List<V> Items = items;
    }

    private sealed class TypeRef(string name) : V
    {
        public readonly string Name = name;
    }

    /// <summary>Already rendered, e.g. an <c>Expect</c> form.</summary>
    private sealed class Words(string text, List<string> unreadable) : V
    {
        public readonly string Text = text;
        public readonly List<string> Unreadable = unreadable;
    }

    private sealed class Opaque(string source) : V
    {
        public readonly string Source = source;
    }

    /// <summary>
    /// bobcat#972/#979: a date, a time or a duration read from source (<c>new DateOnly(2026, 8, 1)</c>,
    /// <c>DateOnly.Parse("2026-08-01")</c>, <c>TimeSpan.FromDays(3)</c>), rendered as the run time's
    /// <c>ScenarioValues.FormatMoment</c> renders the value: <c>2026-08-01</c>, <c>2026-08-01 09:00 UTC</c>, <c>3 days</c>.
    /// </summary>
    private sealed class Moment : V
    {
        /// <summary>DateOnly, TimeOnly, DateTime, DateTimeOffset or TimeSpan.</summary>
        public string Kind = "";

        /// <summary>The date and clock time: a DateOnly's is midnight. A DateTimeOffset's is its clock time at <see cref="Offset"/>.</summary>
        public DateTime At;

        /// <summary>A TimeOnly's time of day, a TimeSpan's length.</summary>
        public TimeSpan Span;

        public TimeSpan Offset;

        public static Moment Date(DateTime at) => new() { Kind = "DateOnly", At = at.Date };
        public static Moment Time(TimeSpan time) => new() { Kind = "TimeOnly", Span = time };
        public static Moment Duration(TimeSpan span) => new() { Kind = "TimeSpan", Span = span };
        public static Moment Stamp(DateTime at) => new() { Kind = "DateTime", At = at };
        public static Moment Offsetted(DateTime at, TimeSpan offset) => new() { Kind = "DateTimeOffset", At = DateTime.SpecifyKind(at, DateTimeKind.Unspecified), Offset = offset };

        /// <summary>Its type's default: a zero duration, midnight, 0001-01-01.</summary>
        public bool IsDefault => Kind is "TimeSpan" or "TimeOnly" ? Span == TimeSpan.Zero : At == default && Offset == TimeSpan.Zero;

        public string Text => Kind switch
        {
            "DateOnly" => day(At),
            "TimeOnly" => clock(Span),
            "TimeSpan" => duration(Span),
            "DateTime" => day(At) + " " + clock(At.TimeOfDay) + (At.Kind == DateTimeKind.Utc ? " UTC" : ""),
            _ => day(At) + " " + clock(At.TimeOfDay) + " " + offset(Offset)
        };

        private static string day(DateTime at) => at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // The run time's ScenarioValues.FormatMoment, in netstandard2.0: seconds only when not zero, a fraction only when there is one
        private static string clock(TimeSpan time)
        {
            var text = time.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + time.Minutes.ToString("00", CultureInfo.InvariantCulture);
            var fraction = time.Ticks % TimeSpan.TicksPerSecond;
            if (time.Seconds == 0 && fraction == 0) return text;

            text += ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture);
            return fraction == 0 ? text : text + "." + fraction.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
        }

        private static string offset(TimeSpan offset)
            => offset == TimeSpan.Zero
                ? "UTC"
                : (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().Hours.ToString("00", CultureInfo.InvariantCulture)
                  + ":" + offset.Duration().Minutes.ToString("00", CultureInfo.InvariantCulture);

        // The run time's ScenarioValues.FormatDuration: 3 days, 1 hour 30 minutes
        private static string duration(TimeSpan span)
        {
            if (span == TimeSpan.Zero) return "0 seconds";

            var sign = span < TimeSpan.Zero ? "-" : "";
            var magnitude = span.Duration();
            var parts = new List<string>();
            add(parts, magnitude.Days, "day");
            add(parts, magnitude.Hours, "hour");
            add(parts, magnitude.Minutes, "minute");
            add(parts, magnitude.Seconds, "second");
            add(parts, magnitude.Milliseconds, "millisecond");

            if (parts.Count == 0) return sign + magnitude.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + " milliseconds";
            return sign + string.Join(" ", parts);

            static void add(List<string> parts, int count, string unit)
            {
                if (count == 0) return;
                parts.Add(count.ToString(CultureInfo.InvariantCulture) + " " + unit + (count == 1 ? "" : "s"));
            }
        }
    }

    /// <summary>
    /// bobcat#972: a Guid written as a literal, <c>Guid.Parse("…")</c>. Held by a local, a field or a member it reads by
    /// that name, as a fresh id does; on its own, by its first eight characters, as the run time shows an unnamed Guid.
    /// </summary>
    private sealed class GuidLit(string text) : V
    {
        public readonly string Text = text;
    }

    private sealed class Ctx
    {
        public Compilation Compilation = null!;
        public CancellationToken Ct;
        public Dictionary<ISymbol, V> Env = new(SymbolEqualityComparer.Default);
        public HashSet<ISymbol> TheoryParameters = new(SymbolEqualityComparer.Default);
        public int Depth;
        public HashSet<ISymbol> Following = new(SymbolEqualityComparer.Default);

        public Ctx Inner(Dictionary<ISymbol, V> env)
            => new()
            {
                Compilation = Compilation, Ct = Ct, Env = env, TheoryParameters = TheoryParameters,
                Depth = Depth + 1, Following = Following
            };
    }

    // ---- reading a specification ---------------------------------------------------------------

    public static Review Read(MethodDeclarationSyntax method, SemanticModel model,
        IReadOnlyList<MarkerCommentSpecs.MarkedStep> markers, CancellationToken ct)
    {
        var review = new Review
        {
            SourceHash = HashOf(method),
            FilePath = method.SyntaxTree.FilePath,
            Line = method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1
        };

        var ctx = new Ctx { Compilation = model.Compilation, Ct = ct };
        if (model.GetDeclaredSymbol(method, ct) is IMethodSymbol symbol)
        {
            foreach (var parameter in symbol.Parameters) ctx.TheoryParameters.Add(parameter);
            ctx.Following.Add(symbol);
        }

        var calls = new List<Step>();
        SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is not null) walk(body, model, ctx, line: null, calls);

        // Marker comments merge by line; a call under one sits inside it, as the run time nests it.
        var markerSteps = markers.Select(m => new Step
        {
            Keyword = m.Keyword, Kind = m.Keyword, Text = m.Text, Origin = "marker", Line = m.Line
        }).ToList();

        var merged = new List<Step>();
        var nextMarker = 0;
        foreach (var call in calls)
        {
            while (nextMarker < markerSteps.Count && markerSteps[nextMarker].Line <= call.Line) merged.Add(markerSteps[nextMarker++]);
            if (nextMarker > 0) call.Depth += 1;
            merged.Add(call);
        }

        while (nextMarker < markerSteps.Count) merged.Add(markerSteps[nextMarker++]);

        Continuations(merged);
        review.Steps.AddRange(merged);
        return review;
    }

    /// <summary>
    /// The keyword each step reads with and the kind it is: a call repeating the block it is in reads
    /// <c>And</c> (the recorder's rule), and a marker comment's <c>And</c>/<c>But</c> continues the kind
    /// of the comment before it.
    /// </summary>
    internal static void Continuations(IList<Step> steps)
    {
        string? openCall = null;
        var markerKind = "";
        foreach (var step in steps)
        {
            if (step.Origin == "marker")
            {
                if (isContinuation(step.Keyword)) step.Kind = markerKind;
                else
                {
                    step.Kind = kindOf(step.Keyword);
                    markerKind = step.Kind;
                }

                continue;
            }

            if (step.Kind.Length == 0) continue;
            if (string.Equals(step.Kind, openCall, StringComparison.OrdinalIgnoreCase)) step.Keyword = "And";
            else openCall = step.Kind;
        }
    }

    private static bool isContinuation(string keyword)
        => keyword.Equals("And", StringComparison.OrdinalIgnoreCase) || keyword.Equals("But", StringComparison.OrdinalIgnoreCase);

    private static string kindOf(string keyword)
        => keyword.ToLowerInvariant() switch
        {
            "given" => "Given",
            "when" => "When",
            "then" or "check" => "Then",
            "" or "*" => "",
            _ => keyword
        };

    private static void walk(SyntaxNode body, SemanticModel model, Ctx ctx, int? line, List<Step> steps)
    {
        // In the order they finish: ThenMatches(await WhenReading(…)) acts before it asserts
        var invocations = body.DescendantNodesAndSelf()
            .OfType<InvocationExpressionSyntax>()
            .Where(x => !insideLocalFunction(x, body))
            .OrderBy(x => x.Span.End)
            .ToList();

        foreach (var invocation in invocations)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var callLine = line ?? invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

            if (model.GetOperation(invocation, ctx.Ct) is not IInvocationOperation operation)
            {
                // Bound to nothing: still a step when its name says so, shown as written
                if (StepCallCandidates.NameOf(invocation) is { } name && VocabularyCalls.KeywordOf(name) is { } keyword)
                {
                    var source = invocation.ToString();
                    var step = new Step { Kind = keyword, Keyword = keyword, Text = source, Origin = "unreadable", Line = callLine };
                    step.Unreadable.Add(source);
                    steps.Add(step);
                }

                continue;
            }

            var target = operation.TargetMethod;
            var original = (target.ReducedFrom ?? target).OriginalDefinition;

            if (stepTextOf(target) is { } stepText)
            {
                steps.Add(fromTemplate(operation, stepText.Template, stepText.Keyword ?? keywordFromName(target.Name) ?? "Then",
                    "template", ctx, callLine));
                continue;
            }

            if (StepAttributes.On(original) is { } recognized)
            {
                steps.Add(fromTemplate(operation, recognized.Expression, recognized.Keyword, "step", ctx, callLine));
                continue;
            }

            if (isInferredVocabulary(operation, original) is { } inferred)
            {
                steps.Add(fromName(operation, inferred, ctx, callLine));
                continue;
            }

            // A helper in the project's own source that makes vocabulary calls: its steps are this spec's
            if (!isContainer(original) || sourceOf(original) is not { } declaration) continue;

            var before = steps.Count;
            if (ctx.Depth < MaxDepth && !ctx.Following.Contains(original))
            {
                var inner = ctx.Inner(bind(operation, ctx));
                inner.Following.Add(original);
                var innerModel = ctx.Compilation.GetSemanticModel(declaration.SyntaxTree);
                SyntaxNode? innerBody = declaration switch
                {
                    MethodDeclarationSyntax m => (SyntaxNode?)m.Body ?? m.ExpressionBody,
                    LocalFunctionStatementSyntax f => (SyntaxNode?)f.Body ?? f.ExpressionBody,
                    _ => null
                };

                if (innerBody is not null) walk(innerBody, innerModel, inner, callLine, steps);
                inner.Following.Remove(original);
            }

            // A helper whose name says it is a step and that made none we could read (it arranges through
            // the store directly, or it is too deep to follow) is never silent: it reads by its name
            if (steps.Count == before && keywordFromName(original.Name) is { } named)
                steps.Add(fromName(operation, named, ctx, callLine));
        }
    }

    private static bool insideLocalFunction(SyntaxNode node, SyntaxNode body)
    {
        for (var parent = node.Parent; parent is not null && parent != body; parent = parent.Parent)
        {
            if (parent is LocalFunctionStatementSyntax) return true;
        }

        return false;
    }

    private sealed class StepTextInfo
    {
        public string Template = "";
        public string? Keyword;
    }

    private static StepTextInfo? stepTextOf(IMethodSymbol target)
    {
        for (var method = (target.ReducedFrom ?? target).OriginalDefinition; method is not null; method = method.OverriddenMethod?.OriginalDefinition)
        {
            foreach (var attribute in method.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != StepTextAttributeName) continue;
                if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Value is not string template) continue;

                var info = new StepTextInfo { Template = template };
                foreach (var named in attribute.NamedArguments)
                {
                    if (named.Key == "Keyword" && named.Value.Value is string keyword && keyword.Length > 0) info.Keyword = keyword;
                }

                return info;
            }
        }

        return null;
    }

    private static string? keywordFromName(string name) => VocabularyCalls.KeywordOf(name);

    /// <summary>
    /// The keyword a vocabulary call with no declared text reads with, or null when the call is not one:
    /// bobcat#625's rule, or any Given/When/Then method from a referenced assembly the test calls on itself.
    /// </summary>
    private static string? isInferredVocabulary(IInvocationOperation operation, IMethodSymbol original)
    {
        if (keywordFromName(original.Name) is not { } keyword) return null;
        if (ProjectedRoles.StatesEventModel(operation.TargetMethod) || VocabularyCalls.IsOnVocabularyType(original)) return keyword;

        // Not the project's own helper (followed instead), and on the test itself
        if (sourceOf(original) is not null) return null;
        var onItself = operation.Instance is null
            ? original.IsStatic && original.ContainingType is { } type && !isFramework(type)
            : operation.Instance is IInstanceReferenceOperation;
        return onItself ? keyword : null;
    }

    private static bool isFramework(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)
               || ns.StartsWith("Microsoft.", StringComparison.Ordinal) || ns.StartsWith("Shouldly", StringComparison.Ordinal)
               || ns.StartsWith("Xunit", StringComparison.Ordinal) || ns.StartsWith("NUnit", StringComparison.Ordinal);
    }

    private static bool isContainer(IMethodSymbol method)
    {
        if (method.ReturnsVoid) return true;
        var name = method.ReturnType.OriginalDefinition.ToDisplayString();
        return name is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask"
            or "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>";
    }

    private static SyntaxNode? sourceOf(ISymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax();
            if (syntax is MethodDeclarationSyntax { Body: not null } or MethodDeclarationSyntax { ExpressionBody: not null }
                or LocalFunctionStatementSyntax or PropertyDeclarationSyntax or VariableDeclaratorSyntax)
                return syntax;
        }

        return null;
    }

    // ---- a step from a template ----------------------------------------------------------------

    private static Step fromTemplate(IInvocationOperation operation, string template, string keyword, string origin, Ctx ctx, int line)
    {
        var method = operation.TargetMethod;
        var arguments = argumentsByName(operation, ctx);
        var typeArguments = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < method.TypeParameters.Length && i < method.TypeArguments.Length; i++)
            typeArguments[method.TypeParameters[i].Name] = typeName(method.TypeArguments[i]);

        var step = new Step
        {
            Kind = kindOf(keyword), Keyword = keyword, Origin = origin, Line = line,
            Grammar = method.ContainingType.Name + "." + method.Name
        };

        // A constant table goes under the step as it was written. The string reaches a StepTable parameter through
        // its implicit conversion, which is never a constant itself; the string it converts is (bobcat#1006)
        foreach (var argument in operation.Arguments)
        {
            var given = argument.Value is IConversionOperation conversion ? conversion.Operand : argument.Value;
            if (argument.Parameter?.Type.Name == "StepTable" && given.ConstantValue is { HasValue: true, Value: string table })
                step.Table = table;
        }

        var gridName = gridArgument(arguments.Values);
        var parts = StepTemplateSyntax.Parse(template);
        var stated = new HashSet<string>(StringComparer.Ordinal);

        // bobcat#971: the template's parts as the run time's StepText renders them, an agreement, a count and an
        // optional clause included
        string fill()
        {
            step.Values.Clear();
            var sb = new StringBuilder();
            var blocks = new List<string>();
            fillParts(parts, sb, blocks);
            return StepTemplateSyntax.WithBlocks(sb.ToString(), blocks);
        }

        void fillParts(List<StepTemplateSyntax.Part> items, StringBuilder sb, List<string> blocks)
        {
            foreach (var part in items)
            {
                switch (part)
                {
                    case StepTemplateSyntax.Text text:
                        sb.Append(text.Value);
                        break;

                    case StepTemplateSyntax.Clause clause:
                        if (typeArguments.ContainsKey(clause.Name)) fillParts(clause.Then, sb, blocks);
                        else if (arguments.TryGetValue(clause.Name, out var named)) fillParts(isPresent(named.Value) ? clause.Then : clause.Otherwise, sb, blocks);
                        else sb.Append(clause.Source);
                        break;

                    case StepTemplateSyntax.Placeholder placeholder:
                        fillPlaceholder(placeholder, sb, blocks);
                        break;
                }
            }
        }

        void fillPlaceholder(StepTemplateSyntax.Placeholder placeholder, StringBuilder sb, List<string> blocks)
        {
            var name = placeholder.Name;
            string? rendered = null;
            Argument? argument = null;
            if (typeArguments.TryGetValue(name, out var typeArgument)) rendered = typeArgument;
            else if (arguments.TryGetValue(name, out argument))
            {
                if (placeholder.Format is "count" or "times" or "plural")
                {
                    var words = countWords(placeholder, argument.Value, step.Unreadable);
                    if (placeholder.Format != "plural") step.Values.Add((sb.Length, words.Length));
                    if (placeholder.Format != "plural" && argument.Value is Lit) stated.Add(name);
                    sb.Append(words);
                    return;
                }

                stated.Add(name);
                rendered = argument.IsParams || argument.Name == gridName
                    ? renderItems(argument.Value, argument.Name == gridName, step.Unreadable)
                    : render(argument.Value, quoted: false, step.Unreadable);
            }

            if (rendered is null)
            {
                sb.Append(placeholder.Source);
                return;
            }

            // bobcat#1007: text of several lines goes under the sentence, as it does at run time
            if (argument?.Value is Lit { IsString: true })
            {
                rendered = StepTemplateSyntax.TrimLines(rendered);
                if (StepTemplateSyntax.IsBlock(rendered))
                {
                    sb.Append(StepTemplateSyntax.BlockMark);
                    blocks.Add(rendered);
                    return;
                }
            }

            if (placeholder.Format == "a") sb.Append(StepTemplateSyntax.ArticleFor(rendered)).Append(' ');
            step.Values.Add((sb.Length, rendered.Length));
            sb.Append(rendered);
        }

        step.Text = fill();
        addGrid(step, arguments.Values, gridName);
        addUnstated(step, operation, arguments, stated);

        dedupe(step.Unreadable);
        return step;
    }

    private static void addUnstated(Step step, IInvocationOperation operation, IReadOnlyDictionary<string, Argument> arguments, HashSet<string> stated)
    {
        foreach (var parameter in operation.TargetMethod.Parameters)
        {
            if (stated.Contains(parameter.Name) || !arguments.TryGetValue(parameter.Name, out var argument) || argument.IsDefault) continue;

            // Shown under the step already, or no part of what it says
            if (parameter.Type.Name == "CancellationToken" || (parameter.Type.Name == "StepTable" && step.Table is not null)) continue;

            var unreadable = new List<string>();
            var value = argument.IsParams
                ? renderItems(argument.Value, false, unreadable)
                : render(argument.Value, quoted: true, unreadable);
            step.Unstated.Add((parameter.Name, unreadable.Count > 0 ? null : value));
        }
    }

    /// <summary>A vocabulary call with no declared text: its name's words, the types it names, and its arguments.</summary>
    private static Step fromName(IInvocationOperation operation, string keyword, Ctx ctx, int line)
    {
        var method = operation.TargetMethod;
        var words = MarkerSpecNaming.PascalCaseToTitle(method.Name.Substring(keyword.Length)).ToLowerInvariant();
        var types = method.TypeArguments.Select(typeName).Where(x => x.Length > 0).ToList();
        var arguments = argumentsByName(operation, ctx).Values
            .Where(a => !a.IsDefault)
            .ToList();

        var step = new Step
        {
            Kind = kindOf(keyword), Keyword = keyword, Origin = "inferred", Line = line,
            Grammar = method.ContainingType.Name + "." + method.Name
        };

        var gridName = gridArgument(arguments);

        string compose()
        {
            step.Values.Clear();
            var sb = new StringBuilder(words);
            if (types.Count > 0) sb.Append(sb.Length > 0 ? " " : "").Append(string.Join(", ", types));

            var first = true;
            foreach (var argument in arguments)
            {
                sb.Append(first ? (sb.Length > 0 ? " " : "") : ", ");
                first = false;
                var rendered = argument.IsParams || argument.Name == gridName
                    ? renderItems(argument.Value, argument.Name == gridName, step.Unreadable)
                    : render(argument.Value, quoted: true, step.Unreadable);
                step.Values.Add((sb.Length, rendered.Length));
                sb.Append(rendered);
            }

            return sb.ToString();
        }

        step.Text = compose();
        addGrid(step, arguments, gridName);

        dedupe(step.Unreadable);
        return step;
    }

    /// <summary>
    /// Whether a value read from source has something to say, as the run time's <c>StepText.IsPresent</c> decides it
    /// (bobcat#971): not null, not <c>false</c>, not zero, not empty, not a default date. A value the review cannot see
    /// into (an identity, a theory's parameter, an expression) is taken as present, so its clause shows.
    /// </summary>
    private static bool isPresent(V value)
        => value switch
        {
            NullV => false,
            Lit { IsString: true } text => text.Text.Length > 0,
            Lit { IsString: false, Text: "false" } => false,
            Lit { IsString: false } number when decimal.TryParse(number.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var n) => n != 0,
            ListV list => list.Items.Count > 0,
            Moment moment => !moment.IsDefault,
            _ => true
        };

    /// <summary>How many a value read from source holds, as the run time's <c>StepText.CountOf</c>; null when the review cannot tell.</summary>
    private static long? countOf(V value)
        => value switch
        {
            NullV => 0,
            ListV list => list.Items.Count,
            Lit { IsString: false } number when long.TryParse(number.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            Lit or Obj or Moment or GuidLit or NewId or TypeRef => 1,
            _ => null
        };

    // A count's words; one the review cannot tell reads as written: "is/are", or the value and "times"
    private static string countWords(StepTemplateSyntax.Placeholder placeholder, V value, List<string> unreadable)
    {
        if (countOf(value) is { } count) return StepTemplateSyntax.CountWords(placeholder, count) ?? "";

        return placeholder.Format switch
        {
            "plural" => placeholder.One + "/" + placeholder.Many,
            "times" => render(value, quoted: false, unreadable) + " times",
            _ => render(value, quoted: false, unreadable)
        };
    }

    /// <summary>
    /// The list argument whose values move to a grid: the first list of objects that reads longer than the
    /// run time's inline limit, measured as WolverineFx.Bobcat's <c>describe</c> measures it, on the values alone.
    /// </summary>
    private static string? gridArgument(IEnumerable<Argument> arguments)
    {
        foreach (var argument in arguments)
        {
            // bobcat#979: one object too long for the line (a command with five members) moves to a grid too, as the
            // run time moves it to a table; its type stays in the sentence
            if (argument.Value is Obj { Members.Count: > 1 } single && !isStrongTypedId(single))
            {
                if (render(single, quoted: true, new List<string>()).Length > InlineLimit) return argument.Name;
                continue;
            }

            if (argument.Value is not ListV list || !list.Items.Any(x => x is Obj)) continue;
            if (renderItems(list, namesOnly: false, new List<string>()).Length > InlineLimit) return argument.Name;
        }

        return null;
    }

    private static bool isStrongTypedId(Obj obj) => obj.Members.Count == 1 && obj.Members[0].Key == "Value";

    private static void addGrid(Step step, IEnumerable<Argument> arguments, string? gridName)
    {
        if (gridName is null) return;
        var argument = arguments.First(a => a.Name == gridName);
        if (gridOf(new[] { (argument.Name, argument.Value) }) is not { } grid) return;

        step.GridColumns = grid.Columns;
        step.GridRows = grid.Rows;
        foreach (var unreadable in grid.Unreadable)
        {
            if (!step.Unreadable.Contains(unreadable)) step.Unreadable.Add(unreadable);
        }
    }

    private static void dedupe(List<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        values.RemoveAll(x => !seen.Add(x));
    }

    private sealed class Argument
    {
        public string Name = "";
        public V Value = NullV.Instance;
        public bool IsParams;
        public bool IsDefault;
    }

    private static Dictionary<string, Argument> argumentsByName(IInvocationOperation operation, Ctx ctx)
    {
        var result = new Dictionary<string, Argument>(StringComparer.Ordinal);
        foreach (var argument in operation.Arguments.OrderBy(a => a.Parameter?.Ordinal ?? 0))
        {
            if (argument.Parameter is not { } parameter) continue;
            var isParams = argument.ArgumentKind == ArgumentKind.ParamArray;
            result[parameter.Name] = new Argument
            {
                Name = parameter.Name,
                Value = isParams ? flatten(eval(argument.Value, ctx)) : eval(argument.Value, ctx),
                IsParams = isParams,
                IsDefault = argument.ArgumentKind == ArgumentKind.DefaultValue
                            || isParams && argument.Value is IArrayCreationOperation { Initializer.ElementValues.Length: 0 }
            };
        }

        return result;
    }

    // A list of tables' rows spread into its items, as the vocabulary's flatten does
    private static V flatten(V value)
        => value is ListV list && list.Items.Any(x => x is ListV)
            ? new ListV(list.Items.SelectMany(x => x is ListV inner ? inner.Items : new List<V> { x }).ToList())
            : value;

    private sealed class Grid
    {
        public List<string> Columns = new();
        public List<List<string>> Rows = new();
        public List<string> Unreadable = new();
    }

    // The first list of objects among the arguments, one row per object: its type and its members
    private static Grid? gridOf(IEnumerable<(string Name, V Value)> lists)
    {
        foreach (var (name, given) in lists)
        {
            var value = given is Obj single ? new ListV(new List<V> { single }) : given;
            if (value is not ListV list || list.Items.Count == 0 || !list.Items.Any(x => x is Obj)) continue;

            var grid = new Grid { Columns = { singular(name), "values" } };
            foreach (var item in list.Items)
            {
                grid.Rows.Add(item is Obj obj
                    ? new List<string> { obj.Type, membersOf(obj, grid.Unreadable) }
                    : new List<string> { render(item, quoted: true, grid.Unreadable), "" });
            }

            return grid;
        }

        return null;
    }

    private static string singular(string name)
        => name.Length > 3 && name.EndsWith("s", StringComparison.Ordinal) && !name.EndsWith("ss", StringComparison.Ordinal)
            ? name.Substring(0, name.Length - 1)
            : name;

    // ---- evaluation ----------------------------------------------------------------------------

    private static V eval(IOperation? operation, Ctx ctx)
    {
        if (operation is null) return NullV.Instance;
        ctx.Ct.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IConversionOperation conversion: return eval(conversion.Operand, ctx);
            case IParenthesizedOperation parenthesized: return eval(parenthesized.Operand, ctx);
            case IAwaitOperation awaited: return eval(awaited.Operation, ctx);
            case IArgumentOperation argument: return eval(argument.Value, ctx);
        }

        // An argument a helper was handed wins over its own constant default
        if (operation is IParameterReferenceOperation parameterReference)
        {
            if (ctx.Env.TryGetValue(parameterReference.Parameter, out var bound)) return bound;
            if (ctx.TheoryParameters.Contains(parameterReference.Parameter)) return new Param(parameterReference.Parameter.Name);
            return new Id(parameterReference.Parameter.Name);
        }

        if (operation.ConstantValue.HasValue) return constant(operation.ConstantValue.Value, operation.Type);

        switch (operation)
        {
            case ILiteralOperation: return NullV.Instance;
            case IDefaultValueOperation: return operation.Type is { IsValueType: true } valueType ? constant(defaultOf(valueType), valueType) : NullV.Instance;
            case ITypeOfOperation typeOf: return new TypeRef(typeName(typeOf.TypeOperand));
            case ILocalReferenceOperation local: return evalLocal(local.Local, ctx);
            case IFieldReferenceOperation field: return evalField(field, ctx);
            case IPropertyReferenceOperation property: return evalProperty(property, ctx);
            case IObjectCreationOperation creation: return evalCreation(creation, ctx);
            case IArrayCreationOperation array:
                return array.Initializer is { } initializer
                    ? new ListV(initializer.ElementValues.Select(x => eval(x, ctx)).ToList())
                    : new ListV(new List<V>());
            case IInvocationOperation invocation: return evalInvocation(invocation, ctx);
            case ICoalesceOperation coalesce:
            {
                var value = eval(coalesce.Value, ctx);
                if (value.IsNull) return eval(coalesce.WhenNull, ctx);
                return value is Opaque ? opaque(operation) : value;
            }
            case IConditionalOperation conditional:
            {
                var condition = truth(conditional.Condition, ctx);
                if (condition is null) return opaque(operation);
                return condition.Value ? eval(conditional.WhenTrue, ctx) : eval(conditional.WhenFalse, ctx);
            }
            case IInterpolatedStringOperation interpolated:
            {
                var sb = new StringBuilder();
                var unreadable = new List<string>();
                foreach (var part in interpolated.Parts)
                {
                    if (part is IInterpolatedStringTextOperation text) sb.Append(text.Text.ConstantValue.Value as string);
                    else if (part is IInterpolationOperation hole) sb.Append(render(eval(hole.Expression, ctx), quoted: false, unreadable));
                }

                return unreadable.Count == 0 ? new Lit(sb.ToString(), isString: true) : opaque(operation);
            }
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } add when add.Type?.SpecialType == SpecialType.System_String:
            {
                var unreadable = new List<string>();
                var text = render(eval(add.LeftOperand, ctx), false, unreadable) + render(eval(add.RightOperand, ctx), false, unreadable);
                return unreadable.Count == 0 ? new Lit(text, isString: true) : opaque(operation);
            }
        }

        if (operation.Kind.ToString() == "CollectionExpression")
        {
            var items = new List<V>();
            foreach (var element in operation.ChildOperations)
            {
                if (element.Kind.ToString() == "Spread")
                {
                    var spread = eval(element.ChildOperations.FirstOrDefault(), ctx);
                    if (spread is ListV inner) items.AddRange(inner.Items);
                    else items.Add(spread);
                }
                else items.Add(eval(element, ctx));
            }

            return new ListV(items);
        }

        return opaque(operation);
    }

    private static Opaque opaque(IOperation operation) => new(collapse(operation.Syntax.ToString()));

    private static string collapse(string source)
    {
        var sb = new StringBuilder(source.Length);
        var space = false;
        foreach (var c in source)
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c);
        }

        return sb.ToString();
    }

    private static object? defaultOf(ITypeSymbol type)
        => type.SpecialType switch
        {
            SpecialType.System_Boolean => false,
            SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Int16 or SpecialType.System_Byte
                or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single => 0,
            _ => null
        };

    private static V constant(object? value, ITypeSymbol? type)
    {
        if (value is null) return NullV.Instance;

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
        {
            foreach (var member in enumType.GetMembers().OfType<IFieldSymbol>())
            {
                if (member.HasConstantValue && Equals(member.ConstantValue, value)) return new Lit(member.Name, isString: false);
            }
        }

        return value switch
        {
            string s => new Lit(s, isString: true),
            bool b => new Lit(b ? "true" : "false", isString: false),
            char c => new Lit(c.ToString(), isString: true),
            IFormattable f => new Lit(f.ToString(null, CultureInfo.InvariantCulture), isString: false),
            _ => new Lit(value.ToString() ?? "", isString: false)
        };
    }

    private static bool? truth(IOperation condition, Ctx ctx)
    {
        if (condition.ConstantValue is { HasValue: true, Value: bool constantTruth }) return constantTruth;

        switch (condition)
        {
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                return truth(not.Operand, ctx) is { } inner ? !inner : null;
            case IBinaryOperation binary:
            {
                if (binary.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr)
                {
                    var left = truth(binary.LeftOperand, ctx);
                    var right = truth(binary.RightOperand, ctx);
                    if (left is null || right is null) return null;
                    return binary.OperatorKind == BinaryOperatorKind.ConditionalAnd ? left.Value && right.Value : left.Value || right.Value;
                }

                var l = eval(binary.LeftOperand, ctx);
                var r = eval(binary.RightOperand, ctx);
                if (binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
                {
                    bool? equal = (l, r) switch
                    {
                        (NullV, NullV) => true,
                        (NullV, Lit or Obj or ListV or Id or NewId) or (Lit or Obj or ListV or Id or NewId, NullV) => false,
                        (Lit a, Lit b) => a.Text == b.Text && a.IsString == b.IsString,
                        (Moment a, Moment b) => a.Kind == b.Kind && a.Text == b.Text,
                        (GuidLit a, GuidLit b) => string.Equals(a.Text, b.Text, StringComparison.OrdinalIgnoreCase),
                        _ => null
                    };

                    return equal is null ? null : binary.OperatorKind == BinaryOperatorKind.Equals ? equal : !equal;
                }

                if (l is Lit { IsString: false } ln && r is Lit { IsString: false } rn
                    && decimal.TryParse(ln.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var a2)
                    && decimal.TryParse(rn.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var b2))
                {
                    return binary.OperatorKind switch
                    {
                        BinaryOperatorKind.LessThan => a2 < b2,
                        BinaryOperatorKind.LessThanOrEqual => a2 <= b2,
                        BinaryOperatorKind.GreaterThan => a2 > b2,
                        BinaryOperatorKind.GreaterThanOrEqual => a2 >= b2,
                        _ => null
                    };
                }

                return null;
            }
        }

        return null;
    }

    private static V evalLocal(ILocalSymbol local, Ctx ctx)
    {
        if (ctx.Env.TryGetValue(local, out var bound)) return bound;
        if (local.IsConst && local.HasConstantValue) return constant(local.ConstantValue, local.Type);

        foreach (var reference in local.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(ctx.Ct) is not VariableDeclaratorSyntax { Initializer.Value: { } initializer } declarator) continue;
            if (isReassigned(local, declarator)) break;

            var model = ctx.Compilation.GetSemanticModel(declarator.SyntaxTree);
            var value = eval(model.GetOperation(initializer, ctx.Ct), ctx);
            return named(value, local.Name);
        }

        return new Id(local.Name);
    }

    // A value with no name of its own (a fresh id, an act's result, anything unreadable) reads as the name it was given
    private static V named(V value, string name)
        => value is NewId or Opaque or Words or GuidLit ? new Id(name) : value;

    private static bool isReassigned(ILocalSymbol local, VariableDeclaratorSyntax declarator)
    {
        var scope = declarator.FirstAncestorOrSelf<BlockSyntax>() as SyntaxNode ?? declarator.SyntaxTree.GetRoot();
        foreach (var assignment in scope.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is IdentifierNameSyntax identifier && identifier.Identifier.Text == local.Name) return true;
        }

        return false;
    }

    private static V evalField(IFieldReferenceOperation reference, Ctx ctx)
    {
        var field = reference.Field;
        if (field.HasConstantValue) return constant(field.ConstantValue, field.Type);
        if (field.ContainingType?.TypeKind == TypeKind.Enum) return new Lit(field.Name, isString: false);

        // bobcat#979: TimeSpan.Zero is a duration like any other, the offset of new DateTimeOffset(…, TimeSpan.Zero)
        if (field.IsStatic && field.ContainingType?.ToDisplayString() == "System.TimeSpan" && field.Name == "Zero")
            return Moment.Duration(TimeSpan.Zero);

        // Guid.Empty and friends: a well-known value, named as written
        if (field.IsStatic && field.ContainingType?.SpecialType == SpecialType.None && sourceOf(field) is null)
            return new Lit(field.ContainingType.Name + "." + field.Name, isString: false);

        if (field.IsReadOnly && sourceOf(field) is VariableDeclaratorSyntax { Initializer.Value: { } initializer } declarator
            && ctx.Depth < MaxDepth + 1)
        {
            var model = ctx.Compilation.GetSemanticModel(declarator.SyntaxTree);
            return named(eval(model.GetOperation(initializer, ctx.Ct), ctx), field.Name);
        }

        return new Id(field.Name);
    }

    private static V evalProperty(IPropertyReferenceOperation reference, Ctx ctx)
    {
        var property = reference.Property;

        // A member of a value already read: theOrder.Id
        if (reference.Instance is { } instance && instance is not IInstanceReferenceOperation)
        {
            var receiver = eval(instance, ctx);
            switch (receiver)
            {
                case Obj obj when obj.Members.FirstOrDefault(m => m.Key == property.Name) is { Key: not null } member:
                    return member.Value;
                case ListV list when property.Name is "Length" or "Count":
                    return new Lit(list.Items.Count.ToString(CultureInfo.InvariantCulture), isString: false);
                case Id id:
                    return new Id(id.Name + "." + property.Name);
                default:
                    return opaque(reference);
            }
        }

        // The clock (DateTime.UtcNow, DateTimeOffset.Now, DateTime.Today): a reviewer reads it as written, and the run
        // shows the time it was. Any other static property of another assembly is a value of the run, shown as written
        if (property.IsStatic && sourceOf(property) is null)
        {
            return property.ContainingType?.ToDisplayString() is "System.DateTime" or "System.DateTimeOffset"
                   && property.Name is "Now" or "UtcNow" or "Today"
                ? new Lit(property.ContainingType.Name + "." + property.Name, isString: false)
                : opaque(reference);
        }

        if (ctx.Depth < MaxDepth && sourceOf(property) is PropertyDeclarationSyntax declaration && !ctx.Following.Contains(property))
        {
            var expression = declaration.ExpressionBody?.Expression
                             ?? declaration.Initializer?.Value
                             ?? returnedBy(declaration.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword)));
            var getter = declaration.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.IsKind(SyntaxKind.GetKeyword))?.ExpressionBody?.Expression;
            expression ??= getter;
            if (expression is not null)
            {
                var model = ctx.Compilation.GetSemanticModel(declaration.SyntaxTree);
                var inner = ctx.Inner(new Dictionary<ISymbol, V>(SymbolEqualityComparer.Default));
                inner.Following.Add(property);
                var value = eval(model.GetOperation(expression, ctx.Ct), inner);
                inner.Following.Remove(property);
                return named(value, property.Name);
            }
        }

        return new Id(property.Name);
    }

    private static ExpressionSyntax? returnedBy(AccessorDeclarationSyntax? accessor)
        => accessor?.Body?.Statements.Count == 1 && accessor.Body.Statements[0] is ReturnStatementSyntax { Expression: { } returned }
            ? returned
            : null;

    private static V evalCreation(IObjectCreationOperation creation, Ctx ctx)
    {
        var type = creation.Type;
        if (type is null) return opaque(creation);

        // new List<T> { a, b }, new[] style collections
        if (creation.Initializer is { } collection && collection.Initializers.All(x => x is IInvocationOperation)
            && collection.Initializers.Length > 0 && isCollection(type))
        {
            return new ListV(collection.Initializers.Cast<IInvocationOperation>()
                .Select(x => x.Arguments.Length == 1 ? eval(x.Arguments[0].Value, ctx) : opaque(x)).ToList());
        }

        if (isCollection(type) && creation.Arguments.Length == 0) return new ListV(new List<V>());

        // bobcat#979: new DateOnly(2026, 8, 1) is the date it makes, not DateOnly(Year: 2026, Month: 8, Day: 1)
        if (creation.Initializer is null && Moments.Construct(type.ToDisplayString(), creation.Arguments, ctx) is { } moment)
            return moment;

        var obj = new Obj(typeName(type));
        foreach (var argument in creation.Arguments.OrderBy(a => a.Parameter?.Ordinal ?? 0))
        {
            if (argument.Parameter is not { } parameter) continue;
            obj.Members.Add(new KeyValuePair<string, V>(memberNamed(type, parameter.Name), eval(argument.Value, ctx)));
        }

        if (creation.Initializer is { } initializer)
        {
            foreach (var assignment in initializer.Initializers.OfType<ISimpleAssignmentOperation>())
            {
                var member = assignment.Target switch
                {
                    IPropertyReferenceOperation p => p.Property.Name,
                    IFieldReferenceOperation f => f.Field.Name,
                    _ => null
                };

                if (member is null) continue;
                obj = obj.With(member, eval(assignment.Value, ctx));
            }
        }

        return obj;
    }

    private static bool isCollection(ITypeSymbol type)
        => type.SpecialType != SpecialType.System_String
           && type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>")
           && !type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>");

    private static string memberNamed(ITypeSymbol type, string parameter)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol or IFieldSymbol && !member.IsStatic && !member.IsImplicitlyDeclared
                    && string.Equals(member.Name, parameter, StringComparison.OrdinalIgnoreCase))
                    return member.Name;
            }
        }

        return parameter.Length > 0 ? char.ToUpperInvariant(parameter[0]) + parameter.Substring(1) : parameter;
    }

    private static V evalInvocation(IInvocationOperation invocation, Ctx ctx)
    {
        var method = invocation.TargetMethod;
        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        var container = original.ContainingType?.ToDisplayString() ?? "";

        // Specify<T>() opens a partial object; Specified<T>.With adds to it
        if (method.Name == "Specify" && method.TypeArguments.Length == 1 && method.Parameters.Length == 0)
            return new Obj(typeName(method.TypeArguments[0]));

        if (method.Name == "With" && original.ContainingType?.Name == "Specified" && invocation.Arguments.Length >= 2)
        {
            var receiver = eval(invocation.Instance, ctx);
            if (receiver is not Obj obj) return receiver is Opaque ? opaque(invocation) : receiver;

            var path = pathOf(invocation.Arguments[0].Value);
            if (path is null) return opaque(invocation);
            return obj.With(path, eval(invocation.Arguments[1].Value, ctx));
        }

        if (container == "System.Guid" && method.Name is "NewGuid" or "CreateVersion7") return NewId.Instance;

        // bobcat#972: DateOnly.Parse("2026-08-01"), TimeSpan.FromDays(3), checkIn.AddDays(2) are the values they make
        if (Moments.Invoke(container, invocation, ctx) is { } made) return made;

        if (container == "Bobcat.Expect") return expectation(invocation, ctx);

        // DCB: Specify<T>()….Tagged(tags) on a partial, or Tagged(value, tags) on its own, read "… tagged [tags]"
        if (method.Name == "Tagged")
        {
            static List<V> spread(IEnumerable<IArgumentOperation> arguments, Ctx c)
                => arguments.Select(a => eval(a.Value, c)).SelectMany(x => x is ListV l ? l.Items : new List<V> { x }).ToList();

            if (original.ContainingType?.Name == "Specified" && invocation.Instance is not null)
            {
                if (eval(invocation.Instance, ctx) is not Obj partial) return opaque(invocation);
                var copy = partial.Copy();
                copy.Tags.AddRange(spread(invocation.Arguments, ctx));
                return copy;
            }

            if (invocation.Arguments.Length >= 2)
            {
                var value = eval(invocation.Arguments[0].Value, ctx);
                var tags = spread(invocation.Arguments.Skip(1), ctx);
                if (value is Obj tagged)
                {
                    var copy = tagged.Copy();
                    copy.Tags.AddRange(tags);
                    return copy;
                }

                var unreadable = new List<string>();
                return new Words(render(value, true, unreadable) + " tagged " + tagsOf(tags, unreadable), unreadable);
            }
        }

        // Sum / Count over a list already read: CartEvents.Submitted's total over the products it was handed
        if (container == "System.Linq.Enumerable" && method.Name is "Sum" or "Count" && invocation.Arguments.Length is 1 or 2
            && eval(invocation.Arguments[0].Value, ctx) is ListV items)
        {
            if (method.Name == "Count" && invocation.Arguments.Length == 1)
                return new Lit(items.Items.Count.ToString(CultureInfo.InvariantCulture), isString: false);

            if (method.Name == "Sum" && invocation.Arguments.Length == 2 && pathOf(invocation.Arguments[1].Value) is { } member)
            {
                var total = 0m;
                foreach (var item in items.Items)
                {
                    if (item is not Obj obj || obj.Members.FirstOrDefault(m => m.Key == member).Value is not Lit { IsString: false } number
                        || !decimal.TryParse(number.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
                        return opaque(invocation);
                    total += value;
                }

                return new Lit(total.ToString(CultureInfo.InvariantCulture), isString: false);
            }
        }

        // .ToList() / .ToArray() over a list is the list
        if (method.Name is "ToList" or "ToArray" && invocation.Arguments.Length <= 1)
        {
            var source = eval(invocation.Instance ?? invocation.Arguments.FirstOrDefault()?.Value, ctx);
            if (source is ListV) return source;
        }

        // A helper in source: followed with its arguments bound
        if (ctx.Depth < MaxDepth && !ctx.Following.Contains(original) && sourceOf(original) is { } declaration)
        {
            var env = bind(invocation, ctx);
            var inner = ctx.Inner(env);
            inner.Following.Add(original);
            var model = ctx.Compilation.GetSemanticModel(declaration.SyntaxTree);
            var value = declaration switch
            {
                MethodDeclarationSyntax { ExpressionBody.Expression: { } expression } => eval(model.GetOperation(expression, ctx.Ct), inner),
                MethodDeclarationSyntax { Body: { } block } => evalBlock(block, model, inner),
                LocalFunctionStatementSyntax { ExpressionBody.Expression: { } expression } => eval(model.GetOperation(expression, ctx.Ct), inner),
                LocalFunctionStatementSyntax { Body: { } block } => evalBlock(block, model, inner),
                _ => null
            };

            inner.Following.Remove(original);
            if (value is not null && value is not Opaque) return value;
        }

        return opaque(invocation);
    }

    // The arguments a call hands its method, keyed by the method's parameters. IOperation presents an
    // extension call unreduced, its receiver the first argument, so one loop covers both.
    private static Dictionary<ISymbol, V> bind(IInvocationOperation invocation, Ctx ctx)
    {
        var env = new Dictionary<ISymbol, V>(SymbolEqualityComparer.Default);
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter is not { } parameter) continue;
            var value = eval(argument.Value, ctx);
            env[parameter] = value;
            env[parameter.OriginalDefinition] = value;
        }

        return env;
    }

    // A block body: local declarations, guard returns and a final return, nothing that loops
    private static V? evalBlock(BlockSyntax block, SemanticModel model, Ctx ctx)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case LocalDeclarationStatementSyntax declaration:
                    foreach (var variable in declaration.Declaration.Variables)
                    {
                        if (model.GetDeclaredSymbol(variable, ctx.Ct) is not ILocalSymbol local) continue;
                        ctx.Env[local] = variable.Initializer is { } init
                            ? eval(model.GetOperation(init.Value, ctx.Ct), ctx)
                            : new Id(local.Name);
                    }

                    break;
                case ReturnStatementSyntax { Expression: { } returned }:
                    return eval(model.GetOperation(returned, ctx.Ct), ctx);
                case IfStatementSyntax { Else: null, Statement: ReturnStatementSyntax { Expression: { } early } } guard:
                {
                    var condition = model.GetOperation(guard.Condition, ctx.Ct) is { } op ? truth(op, ctx) : null;
                    if (condition is null) return null;
                    if (condition.Value) return eval(model.GetOperation(early, ctx.Ct), ctx);
                    break;
                }
                default:
                    return null;
            }
        }

        return null;
    }

    // x => x.Address.City, as a lambda or an expression tree alike: read off the syntax; or a constant path
    private static string? pathOf(IOperation operation)
    {
        if (operation.ConstantValue is { HasValue: true, Value: string constantPath }) return constantPath;
        if (operation.Syntax is not LambdaExpressionSyntax { ExpressionBody: { } body }) return null;

        var segments = new List<string>();
        var current = body;
        while (current is MemberAccessExpressionSyntax access)
        {
            segments.Insert(0, access.Name.Identifier.Text);
            current = access.Expression;
        }

        return segments.Count > 0 && current is IdentifierNameSyntax ? string.Join(".", segments) : null;
    }

    private static V expectation(IInvocationOperation invocation, Ctx ctx)
    {
        var items = invocation.Arguments
            .Select(a => eval(a.Value, ctx))
            .SelectMany(x => x is ListV l ? l.Items : new List<V> { x })
            .ToList();
        var unreadable = new List<string>();
        string list() => "[" + string.Join(", ", items.Select(x => render(x, true, unreadable))) + "]";

        var text = invocation.TargetMethod.Name switch
        {
            "Value" when items.Count == 1 => render(items[0], true, unreadable),
            "Exactly" => list(),
            "InAnyOrder" => list() + " in any order",
            "Containing" => "containing " + list(),
            "NoneOf" => "none of " + list(),
            "NoItems" => "no items",
            _ => null
        };

        return text is null ? opaque(invocation) : new Words(text, unreadable);
    }

    // ---- rendering -----------------------------------------------------------------------------

    private static string render(V value, bool quoted, List<string> unreadable)
    {
        switch (value)
        {
            case NullV: return "null";
            case Lit lit: return lit.IsString && quoted ? "\"" + lit.Text + "\"" : lit.Text;
            case Id id: return "#" + id.Name;
            case Param p: return "<" + p.Name + ">";
            case NewId: return "#new";
            case Moment moment: return moment.Text;
            case GuidLit guid: return guid.Text.Length > 8 ? guid.Text.Substring(0, 8) + "…" : guid.Text;
            case TypeRef t: return t.Name;
            case Words w:
                unreadable.AddRange(w.Unreadable);
                return w.Text;
            case Opaque o:
                unreadable.Add(o.Source);
                return o.Source;
            case ListV list: return "[" + string.Join(", ", list.Items.Select(x => render(x, true, unreadable))) + "]";
            case Obj obj:
            {
                // A strong-typed id reads as what it wraps, RoomNumber(101), as the run time names it
                var text = obj.Members.Count == 0
                    ? obj.Type
                    : obj.Members.Count == 1 && obj.Members[0].Key == "Value"
                        ? obj.Type + "(" + render(obj.Members[0].Value, true, unreadable) + ")"
                        : obj.Type + "(" + string.Join(", ", obj.Members.Select(m => m.Key + ": " + memberValue(m, unreadable))) + ")";
                return obj.Tags.Count == 0 ? text : text + " tagged " + tagsOf(obj.Tags, unreadable);
            }
        }

        return "";
    }

    private static string tagsOf(IEnumerable<V> tags, List<string> unreadable)
        => "[" + string.Join(", ", tags.Select(t => render(t, true, unreadable))) + "]";

    private static string memberValue(KeyValuePair<string, V> member, List<string> unreadable)
        => member.Value is NewId or GuidLit ? "#" + idName(member.Key) : render(member.Value, true, unreadable);

    // A grid's values column: the members, and the tags after them
    private static string membersOf(Obj obj, List<string> unreadable)
    {
        var members = string.Join(", ", obj.Members.Select(m => m.Key + ": " + memberValue(m, unreadable)));
        return obj.Tags.Count == 0 ? members : (members.Length > 0 ? members + " " : "") + "tagged " + tagsOf(obj.Tags, unreadable);
    }

    // A fresh id is named after the member holding it, as the run time names it: ItemId → #Item
    private static string idName(string member)
    {
        var last = member.Substring(member.LastIndexOf('.') + 1);
        return last.Length > 2 && last.EndsWith("Id", StringComparison.Ordinal) ? last.Substring(0, last.Length - 2) : last;
    }

    // A params list reads as its items; namesOnly is the sentence above a grid
    private static string renderItems(V value, bool namesOnly, List<string> unreadable)
    {
        if (namesOnly && value is Obj single) return single.Type;
        if (value is not ListV list) return render(value, quoted: true, unreadable);
        if (list.Items.Count == 0) return "nothing";
        return string.Join(", ", list.Items.Select(x => namesOnly && x is Obj obj ? obj.Type : render(x, true, unreadable)));
    }

    private static string typeName(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsGenericType: true } named && named.ContainingNamespace?.ToDisplayString() is "Bobcat" or "Bobcat.CritterStack"
            && named.TypeArguments.Length == 1)
            return typeName(named.TypeArguments[0]);

        return type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }

    // ---- BOBCAT047 ------------------------------------------------------------------------------

    internal static bool IsStepTextCandidate(SyntaxNode node)
        => node is MethodDeclarationSyntax { AttributeLists.Count: > 0 } method
           && method.AttributeLists.SelectMany(x => x.Attributes).Any(a => a.Name.ToString() is var name
               && (name.EndsWith("StepText", StringComparison.Ordinal) || name.EndsWith("StepTextAttribute", StringComparison.Ordinal)));

    /// <summary>Each placeholder of a method's <c>[StepText]</c> that names nothing it has.</summary>
    internal static List<(Location Where, string Method, string Placeholder, string Parameters)>? CheckStepText(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol((MethodDeclarationSyntax)ctx.Node, ct) is not IMethodSymbol method) return null;

        List<(Location, string, string, string)>? findings = null;
        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != StepTextAttributeName) continue;
            if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Value is not string template) continue;

            var names = new HashSet<string>(method.Parameters.Select(x => x.Name).Concat(method.TypeParameters.Select(x => x.Name)), StringComparer.Ordinal);
            foreach (var placeholder in StepInterceptors.PlaceholdersIn(template).Distinct())
            {
                if (names.Contains(placeholder)) continue;

                var parameters = names.Count == 0 ? " (it takes none)" : " (it takes " + string.Join(", ", names) + ")";
                findings ??= new();
                findings.Add((attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? Location.None, method.Name, placeholder, parameters));
            }
        }

        return findings;
    }

    // ---- identity of the source ----------------------------------------------------------------

    /// <summary>
    /// A hash of the method's source, whitespace-insensitive, so a reformat is not a change but an edited
    /// value, step or comment is. The last run's steps are "current" only while it matches.
    /// </summary>
    internal static string HashOf(SyntaxNode method)
    {
        var text = method.ToString();
        ulong hash = 14695981039346656037;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            hash ^= c;
            hash *= 1099511628211;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
