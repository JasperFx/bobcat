using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// Issue #110: a call to a <c>[BobcatStep]</c> helper reports itself as a step, live, without the
/// test or the helper being edited.
/// </summary>
/// <remarks>
/// <para>
/// <b>Interceptors, and three constraints the feature imposes rather than the design choosing.</b>
/// The interceptor's receiver parameter must be the method's DECLARING type — naming the calling
/// class is a signature mismatch. It must be an extension method, so it lives in a top-level
/// static class and cannot be tucked inside a partial of the test class. And therefore the helper
/// must be internal or public: an extension method cannot reach a protected member. That last one
/// is the whole adoption cost on an existing suite, and it is one word per helper.
/// </para>
/// <para>
/// <b>Why the generated wrapper awaits nothing.</b> It hands back whatever the helper returned and
/// ends the step when that completes, so the step's duration is the helper's real duration rather
/// than the time taken to hand back a Task.
/// </para>
/// </remarks>
internal static class StepInterceptors
{
    internal sealed class InterceptedCall
    {
        public string InterceptsLocation = "";
        /// <summary>The declaring type as display text (diagnostics, the planned step's name). Never emitted as a type.</summary>
        public string DeclaringType = "";

        /// <summary>
        /// The declaring type as the interceptor writes it: <c>global::</c>-qualified all the way down, type
        /// arguments included (bobcat#923). Generated code lives in the <c>Bobcat</c> namespace, so an unqualified
        /// <c>CritterStack.X</c> binds to <c>Bobcat.CritterStack</c>.
        /// </summary>
        public string DeclaringTypeSyntax = "";
        public string MethodName = "";

        /// <summary>
        /// <c>&lt;…&gt;</c> for a generic step, empty otherwise. Always explicit: a type parameter that
        /// appears in no parameter cannot be inferred from the interceptor's own arguments (CS0411).
        /// </summary>
        public string TypeArguments = "";
        public string ReturnType = "";
        public string Keyword = "";
        public string StepText = "";

        /// <summary>
        /// The step text as the attribute declares it, placeholders unresolved. What a PREVIEW shows
        /// — at preview time no argument has been evaluated, and a preview that filled the
        /// placeholders in would be describing a run that never happened.
        /// </summary>
        public string Template = "";
        public bool ReturnsTask;
        public bool ReturnsVoid;

        /// <summary>
        /// The helper answers <c>bool</c> (or <c>Task&lt;bool&gt;</c>) — a Storyteller Fact, whose
        /// answer IS the step's verdict.
        /// </summary>
        /// <remarks>
        /// Unconditional: a C# call site cannot supply an expected value implicitly — the caller wrote
        /// the arguments and read the answer — so a bool-returning step called from a test is always a
        /// fact.
        /// </remarks>
        public bool ReturnsBool;

        /// <summary>
        /// A projected ASSERTION rather than a declared step — <c>x.ShouldBe(7)</c>. Emitted only when
        /// the project opted in, and gathered rather than thrown so a run of them all get evaluated.
        /// </summary>
        public bool IsProjectedAssertion;

        /// <summary>The last assertion of its run: the point the run's failures are thrown at.</summary>
        public bool FlushesRun;

        /// <summary>The method's ORIGINAL definition, whose signature an interceptor must match.</summary>
        public IMethodSymbol? Definition;

        /// <summary>The receiver expression as written — the sentence's subject and the cell's name.</summary>
        public string Subject = "";

        /// <summary>
        /// The Bobcat comparison this assertion makes, or null when it makes none Bobcat has a
        /// member for — in which case NO cell is emitted at all (issue #384).
        /// </summary>
        public string? Comparison;

        /// <summary>
        /// bobcat#992: a <c>ShouldSatisfyAllConditions</c> whose conditions are written out, one sub-step text per
        /// condition; null for any other assertion, or when the conditions are handed over as an array.
        /// </summary>
        public List<string>? Conditions;
        public List<string> ParameterTypes = new();

        /// <summary>
        /// The interceptor's own type parameters when the helper's declaring type is generic: every
        /// containing type's, outermost first, then the method's (bobcat#601). Empty otherwise.
        /// </summary>
        public List<ITypeParameterSymbol> TypeParameters = new();

        /// <summary>The parameters' own names — what a <c>{placeholder}</c> matches.</summary>
        public List<string> ParameterNames = new();

        /// <summary>
        /// The same names as C# IDENTIFIERS, keyword-escaped. A helper taking a parameter named
        /// <c>event</c> — which the Event Modeling vocabulary reaches for immediately — emitted
        /// <c>Type event</c> into the consumer's build and would not compile. The distinction is
        /// load-bearing rather than cosmetic: the placeholder is <c>{event}</c> and the expression
        /// is <c>@event</c>.
        /// </summary>
        public List<string> ParameterIdentifiers = new();

        /// <summary>What each argument is passed on with: <c>"out "</c>, <c>"ref "</c>, <c>"in "</c> or nothing.</summary>
        public List<string> ArgumentModifiers = new();

        /// <summary>
        /// Parameters whose <c>{placeholder}</c> the call site could not resolve at compile time,
        /// in template order — handed to the recorder so the RUNTIME value renders them
        /// (issue #339).
        /// </summary>
        public List<string> RuntimeArguments = new();

        /// <summary>
        /// Placeholders in the template that name no parameter at all. Nothing can ever fill one,
        /// so each is a BOBCAT027 warning rather than a silent <c>{typo}</c> on the canvas.
        /// </summary>
        public List<string> UnknownPlaceholders = new();

        /// <summary>The call site, for the diagnostic above.</summary>
        public Location? Location;

        /// <summary>
        /// 0-based index of the marker comment this call sits under, within its own test method,
        /// or -1 when it sits under none (issue #304).
        /// </summary>
        public int DeclaredIndex = -1;

        /// <summary>
        /// The marker comment the call sits under by line alone, before <see cref="EndRegions"/> ends a
        /// region at a keyworded helper of another keyword (bobcat#682). Kept apart from
        /// <see cref="DeclaredIndex"/> so the pass recomputes from the source on every run.
        /// </summary>
        public int CommentIndex = -1;

        /// <summary>
        /// The keyword in force for that comment — Given, When or Then, an <c>And</c>/<c>But</c> carrying
        /// the one before it — or "" for a bulleted (<c>*</c>) step, which claims no keyword.
        /// </summary>
        public string CommentKeyword = "";

        /// <summary>
        /// The helper is static, so its interceptor takes no receiver and calls it through its type. A
        /// receiver here is CS9144 in the consumer's build, and CS0721 when the type is a static class.
        /// </summary>
        public bool IsStatic;

        /// <summary>The helper is an extension method, so the interceptor's first parameter is <c>this</c> too.</summary>
        public bool IsExtension;

        /// <summary>
        /// The <c>{Feature}/{Scenario}</c> identity of the test this call sits in, or null when it
        /// sits somewhere that is not a projected test — a helper calling another helper, a
        /// constructor, a class no <c>[BobcatFeature]</c> marks.
        /// </summary>
        public string? Uid;

        /// <summary>1-based line of the call site, so a preview can point at the source.</summary>
        public int Line;

        /// <summary>
        /// 0-based position of this call among the <c>[BobcatStep]</c> calls in its test method,
        /// filled once every call in the assembly is known — which is why it is not decided in
        /// <see cref="Extract"/>: one call site cannot see its siblings.
        /// </summary>
        public int PlannedIndex = -1;

        /// <summary>
        /// Why the generated interceptor could not call this step (BOBCAT039), or null. The interceptor
        /// is a file-local static class, so it reaches only what the assembly can: a <c>protected</c> or
        /// <c>private</c> helper would be CS0122 in a file the consumer cannot edit.
        /// </summary>
        public string? Inaccessible;

        /// <summary>The step method's own declaration, where BOBCAT039 points; null when it is not in source.</summary>
        public Location? Declaration;

        /// <summary>
        /// The table literal handed to the helper's <c>StepTable</c> parameter, when the argument is a
        /// compile-time constant (bobcat#827): a raw string literal, or an interpolation whose holes are
        /// all constants. Carried on the planned step so a preview can show the rows. Null for a table
        /// built at run time or passed through a variable — the preview then shows the sentence only.
        /// </summary>
        public string? Table;

        /// <summary>
        /// The helper's id in the project's vocabulary (bobcat#552, <see cref="VocabularyCatalogue.IdOf"/>),
        /// carried on the planned step so a run's results can say which helper a step ran. Null for a
        /// projected assertion, which is not a helper.
        /// </summary>
        public string? HelperId;
    }

    public static InterceptedCall? Extract(SemanticModel model, InvocationExpressionSyntax invocation, CancellationToken ct)
    {
        if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method) return null;

        // Any step attribute, not just the legacy [BobcatStep]: [Given], [When], [Then], [Check] and
        // the keywordless [Step] all reach a C# call site the same way (the merge).
        var recognized = StepAttributes.On(method);

        // ...or an ordinary assertion the project asked to have projected. StepCallCandidates hands a
        // Should* call here only when the project projects assertions (bobcat#815), and the emit
        // still gates on the same property, so the two cannot disagree.
        if (recognized is null) return ExtractAssertion(model, invocation, method, ct);

        // RSEXPERIMENTAL002: GetInterceptableLocation and GetInterceptsLocationAttributeSyntax are
        // marked experimental by Roslyn, and there is no supported alternative — hand-writing the
        // encoded location is exactly what the API exists to stop people doing. Accepted knowingly
        // and confined to these two lines: if the shape changes, it changes here.
#pragma warning disable RSEXPERIMENTAL002
        var location = model.GetInterceptableLocation(invocation, ct);
#pragma warning restore RSEXPERIMENTAL002
        if (location is null) return null;

        var template = recognized.Expression.Length > 0 ? recognized.Expression : method.Name;

        // `Check` is not a word anyone writes in a sentence — it is Bobcat's name for a Then that
        // asserts on a bool. The step reads as Then.
        var keyword = recognized.Keyword == "Check" ? "Then" : recognized.Keyword;

        // `store.IsEmpty()` over an extension helper resolves to the REDUCED method, whose parameters leave
        // the receiver out. The interceptor has to match the method as declared, receiver included.
        var helper = method.GetConstructedReducedFrom() ?? method;

        // A helper declared on a GENERIC type (or nested in one) is intercepted by a generic
        // interceptor written against the helper's original definition (bobcat#601). Written against
        // the call's own symbol, a call made inside `Base<T>` named a receiver `Base<T>` with no `T`
        // in scope — CS0246 per call site, in a file the consumer cannot edit. C# passes the
        // receiver's type arguments, outermost type first, then the method's own, to an interceptor
        // whose arity is their sum, so the one generic form serves a call from inside the generic
        // type, from a generic subclass and from a closed one alike.
        var containerTypeParameters = typeParametersOf(helper.ContainingType);
        var signature = containerTypeParameters.Count == 0 ? helper : helper.OriginalDefinition;
        var typeParameters = containerTypeParameters.Count == 0
            ? new List<ITypeParameterSymbol>()
            : containerTypeParameters.Concat(signature.TypeParameters).ToList();

        // A method type parameter named like one of its type's is legal C# (a CS0693 warning) and
        // cannot be written as one interceptor's type parameter list. Not intercepting is the honest
        // degradation: the call runs as written, unrecorded, and a wrong inside it still fails the
        // scenario through SteplessWrongs.
        if (typeParameters.Select(t => t.Name).Distinct().Count() != typeParameters.Count) return null;

        var commentIndex = DeclaredIndexOf(invocation, out var commentKeyword);
        var call = new InterceptedCall
        {
#pragma warning disable RSEXPERIMENTAL002
            InterceptsLocation = location.GetInterceptsLocationAttributeSyntax(),
#pragma warning restore RSEXPERIMENTAL002
            DeclaringType = signature.ContainingType.ToDisplayString(),
            DeclaringTypeSyntax = signature.ContainingType.ToDisplayString(interceptorFormat),
            MethodName = method.Name,
            // Always explicit: a type parameter that appears in no parameter cannot be inferred from the
            // interceptor's own arguments (CS0411, bobcat#534). A generic interceptor (bobcat#601) passes the
            // method's own type parameters by name, after the container's; a non-generic one passes the
            // call's type arguments.
            TypeArguments = typeParameters.Count > 0
                ? signature.TypeParameters.Length == 0
                    ? ""
                    : "<" + string.Join(", ", signature.TypeParameters.Select(t => t.Name)) + ">"
                : helper.TypeArguments.Length == 0
                    ? ""
                    : "<" + string.Join(", ", helper.TypeArguments.Select(t => t.ToDisplayString(interceptorFormat))) + ">",
            // bobcat#923: global::-qualified, type arguments included, like every other type an interceptor writes
            ReturnType = signature.ReturnsVoid ? "void" : signature.ReturnType.ToDisplayString(interceptorFormat),
            ReturnsTask = signature.ReturnType.Name is "Task" or "ValueTask",
            ReturnsVoid = signature.ReturnsVoid,
            ReturnsBool = returnsBool(signature.ReturnType),
            TypeParameters = typeParameters,
            IsStatic = helper.IsStatic,
            IsExtension = helper.IsExtensionMethod,
            Keyword = keyword,
            DeclaredIndex = commentIndex,
            CommentIndex = commentIndex,
            CommentKeyword = commentKeyword,
            Uid = UidOf(invocation, model, ct),
            Line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
            Location = invocation.GetLocation(),
            Inaccessible = InaccessibilityOf(helper, model.Compilation),
            HelperId = VocabularyCatalogue.IdFor(helper),
            Declaration = method.Locations.FirstOrDefault(l => l.IsInSource)
        };


        foreach (var parameter in signature.Parameters)
        {
            // The modifier is part of the signature an interceptor has to match, and of the call it makes.
            var (declared, passed) = parameter.RefKind switch
            {
                RefKind.Out => ("out ", "out "),
                RefKind.Ref => ("ref ", "ref "),
                RefKind.In => ("in ", "in "),
                RefKind.RefReadOnlyParameter => ("ref readonly ", "in "),
                _ => ("", "")
            };

            call.ParameterTypes.Add(declared + parameter.Type.ToDisplayString(interceptorFormat));
            call.ParameterNames.Add(parameter.Name);
            call.ParameterIdentifiers.Add(Identifier(parameter.Name));
            call.ArgumentModifiers.Add(passed);
        }

        call.Template = template;
        call.StepText = Render(template, helper, invocation, call.RuntimeArguments, call.UnknownPlaceholders);

        // A table is always handed over, whether or not the template names it. Every other argument
        // reaches the recorder because it is a word in the sentence; a StepTable is the step's DATA,
        // which renders as a grid under the sentence and never inside it — so a template that
        // mentions it is not the trigger, having one is.
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];
            if (parameter.Type.ToDisplayString().TrimEnd('?') != "Bobcat.StepTable") continue;

            // A table written as a constant at the call site is a build fact, like the template, and
            // for a table step it is the specification (bobcat#827). Read with the same constant
            // evaluation BOBCAT032 uses, and only when the text has a header row — the one thing the
            // run-time parser would refuse. The first such parameter: a helper takes one table.
            if (call.Table is null
                && TableCallChecks.argumentFor(invocation, method, i) is { } argument
                && TableCallChecks.constantString(argument.Expression, model, ct) is { } text
                && TableColumns.ColumnsOf(text) is not null)
            {
                call.Table = text;
            }

            if (call.RuntimeArguments.Contains(parameter.Name)) continue;

            call.RuntimeArguments.Add(parameter.Name);
        }

        return call;
    }

    /// <summary>
    /// <c>"the events are published on {threads} threads"</c> with <c>PublishMultiThreaded(3)</c>
    /// becomes <c>"the events are published on 3 threads"</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A literal argument is substituted here, at compile time, because it is the same string on
    /// every run. Everything else is deferred: the parameter's name goes into
    /// <paramref name="runtimeArguments"/> and the generated interceptor hands the VALUE to
    /// <c>ScenarioRecorder.Step</c>, which renders it (issue #339).
    /// </para>
    /// <para>
    /// That is the whole of a typed store vocabulary — types, minted ids, constructed command
    /// objects — and until #339 none of it could bind: only the syntax was available here, and a
    /// step reading "published on threadCount threads" is worse than one showing the placeholder.
    /// The value is available at execution time, which is also when a step's real data is worth
    /// showing, so the choice was never between a variable NAME and a placeholder.
    /// </para>
    /// <para>
    /// <b>An <c>out</c> or <c>ref</c> parameter is not deferred.</b> Its value does not exist
    /// until the helper has run, and the step text is reported before the call.
    /// </para>
    /// </remarks>
    internal static string Render(
        string template,
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        List<string>? runtimeArguments = null,
        List<string>? unknownPlaceholders = null)
    {
        var arguments = invocation.ArgumentList.Arguments;

        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];
            var placeholder = "{" + parameter.Name + "}";
            if (!template.Contains(placeholder)) continue;

            // A literal used to be substituted right here, at compile time, because it is the same
            // string on every run. It no longer is, and the reason is rendering: a value substituted
            // here leaves no SPAN behind, and a span is how a renderer knows where in the sentence a
            // value sits — which is where Storyteller put a comparison's verdict and where Bobcat now
            // puts it too. With the shortcut in place, whether a cell rendered inside its sentence or
            // on a line underneath came down to whether the CALLER happened to write a positional
            // literal or a named argument, which is not a distinction any reader could be expected to
            // see. Deferring every value also follows #339's own argument: the value at execution time
            // is the thing worth showing, not the spelling at the call site.
            //
            // The cost is one StepArgument[] per step that used to allocate nothing. That is the
            // price of a sentence that can carry its own verdicts.
            if (parameter.RefKind is RefKind.Out or RefKind.Ref) continue;

            runtimeArguments?.Add(parameter.Name);
        }

        if (unknownPlaceholders != null)
        {
            var names = new HashSet<string>(method.Parameters.Select(x => x.Name));
            foreach (var placeholder in PlaceholdersIn(template))
            {
                if (!names.Contains(placeholder)) unknownPlaceholders.Add(placeholder);
            }
        }

        return template;
    }

    /// <summary>
    /// The argument names a template's placeholders refer to, in order. Deliberately narrow — letters,
    /// digits and underscore, not opening with a digit — so prose in a step's text cannot be mistaken for one.
    /// </summary>
    internal static IEnumerable<string> PlaceholdersIn(string template)
        // bobcat#971: {name:a}, {name:plural(is,are)} and {name?: by {name}} name an argument as {name} does
        => StepTemplateSyntax.NamesIn(template);

    /// <summary>
    /// Which marker comment of the enclosing test this call runs under (issue #304) — the last
    /// one declared at or above the call's own line, 0-based, or -1 when the call is under none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Decided here because here is the only place both facts are exact.</b> A comment is
    /// erased by the compiler and an interceptor is generated per call site, so at build time the
    /// generator knows precisely which sentence a call falls under; at runtime it would have to
    /// read a stack trace and hope. That is the difference between attribution and inference, and
    /// <c>docs/marker-steps.md</c>'s "declared is not executed" rests on it.
    /// </para>
    /// <para>
    /// <b>Scoped to the enclosing METHOD, and only if that method is a test.</b> A decorated helper
    /// called from another helper is under no narrative of its own — the comments that would be in
    /// scope belong to a different method — so it reports -1 and attaches to nothing. The same
    /// answer covers a call from a fixture, a constructor, or a class the feature attribute never
    /// marked, and the runtime bounds-checks the index against what was actually registered.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The <c>{Feature}/{Scenario}</c> identity of the projected test a call sits in, or null.
    /// </summary>
    /// <remarks>
    /// The same derivation <c>MarkerSpecNaming</c> performs at runtime, applied to the syntax rather
    /// than to reflection — so a planned step and the recorded step it turns into key on the same
    /// string with no mapping table, the rule the whole projected lane rests on.
    /// </remarks>
    internal static string? UidOf(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken ct)
    {
        var method = invocation.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (method is null || !MarkerCommentSpecs.IsTestMethod(method)) return null;

        var declaration = method.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (declaration is null) return null;

        if (!MarkerCommentSpecs.TryFeatureTitle(declaration, model, ct, out var feature)) return null;

        return MarkerSpecNaming.Identity(feature, MarkerCommentSpecs.ScenarioTitleOf(method, model, ct));
    }

    /// <summary>
    /// A statement-level Shouldly call, as a step that gathers rather than throws.
    /// </summary>
    private static InterceptedCall? ExtractAssertion(
        SemanticModel model, InvocationExpressionSyntax invocation, IMethodSymbol method,
        CancellationToken ct)
    {
        if (ProjectedAssertions.DialectFor(method) is not { } dialect) return null;

        // Never a call whose value is consumed: see ProjectedAssertions for why chaining must be left
        // alone.
        if (ProjectedAssertions.StatementOf(invocation) is not { } statement) return null;

        // bobcat#992: an assertion inside a ShouldSatisfyAllConditions condition is that condition's sub-step already
        if (SatisfyAllConditions.IsInsideCondition(invocation)) return null;

        var uid = UidOf(invocation, model, ct);
        if (uid is null) return null;

#pragma warning disable RSEXPERIMENTAL002
        var location = model.GetInterceptableLocation(invocation, ct);
#pragma warning restore RSEXPERIMENTAL002
        if (location is null) return null;

        // `x.ShouldBe(7)` resolves to the REDUCED extension method, whose Parameters omit the receiver
        // — so an interceptor built from it is one parameter short and CS9144's. ReducedFrom is the
        // declared method, receiver included, which is the signature an interceptor has to match.
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;

        // A signature this cannot reproduce exactly is left alone — no interceptor, and the
        // assertion runs as it always did. See CanReproduce for why that is the right failure.
        if (!CanReproduce(definition)) return null;

        var commentIndex = DeclaredIndexOf(invocation, out var commentKeyword);
        var call = new InterceptedCall
        {
#pragma warning disable RSEXPERIMENTAL002
            InterceptsLocation = location.GetInterceptsLocationAttributeSyntax(),
#pragma warning restore RSEXPERIMENTAL002
            DeclaringType = definition.ContainingType.ToDisplayString(),
            DeclaringTypeSyntax = definition.ContainingType.ToDisplayString(interceptorFormat),
            MethodName = definition.Name,
            ReturnType = definition.ReturnsVoid ? "void" : definition.ReturnType.ToDisplayString(interceptorFormat),
            ReturnsVoid = definition.ReturnsVoid,
            Keyword = "Then",
            IsProjectedAssertion = true,
            FlushesRun = ProjectedAssertions.IsLastOfRun(statement, model, ct),
            Definition = definition,
            Uid = uid,
            DeclaredIndex = commentIndex,
            CommentIndex = commentIndex,
            CommentKeyword = commentKeyword,
            Line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
            Location = invocation.GetLocation()
        };

        call.Subject = dialect.Subject(method, invocation);
        call.Comparison = dialect.ComparisonOf(method);
        call.Template = dialect.Sentence(method, invocation, model);

        // bobcat#992: "x satisfies all of", each condition its own sub-step
        if (SatisfyAllConditions.Read(method, invocation, call.Subject, model, ct) is { } conditions)
        {
            call.Conditions = conditions;
            call.Template = $"{call.Subject} satisfies all of";
        }

        call.StepText = call.Template;

        return call;
    }

    /// <summary>Whether the method answers <c>bool</c>, through a <c>Task</c>/<c>ValueTask</c> or not.</summary>
    private static bool returnsBool(ITypeSymbol returnType)
    {
        if (returnType is INamedTypeSymbol { Name: "Task" or "ValueTask" } awaitable
            && awaitable.TypeArguments.Length == 1)
        {
            returnType = awaitable.TypeArguments[0];
        }

        return returnType.SpecialType == SpecialType.System_Boolean;
    }

    internal static int DeclaredIndexOf(InvocationExpressionSyntax invocation) => DeclaredIndexOf(invocation, out _);

    internal static int DeclaredIndexOf(InvocationExpressionSyntax invocation, out string keyword)
    {
        keyword = "";
        var method = invocation.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (method is null || !MarkerCommentSpecs.IsTestMethod(method)) return -1;

        var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        var index = -1;
        var found = 0;
        var inForce = "";
        foreach (var step in MarkerCommentSpecs.StepsIn(method))
        {
            if (step.Line > line) break;

            // And/But carry the keyword before them; a Note claims none of its own
            if (step.Keyword is "Given" or "When" or "Then" or "") inForce = step.Keyword;
            index = found;
            keyword = inForce;
            found++;
        }

        return index;
    }

    /// <summary>
    /// End a marker comment's region at the first helper called inside it whose keyword is a different one
    /// (bobcat#682): under <c>// Given the AppHost is running</c>, a <c>[When]</c> helper is not part of the
    /// Given, and neither is anything after it, so from there on the calls render on their own rather than
    /// indented under a sentence of another keyword. A keywordless helper, a bulleted (<c>*</c>) comment and
    /// a projected assertion (a Then nobody wrote a keyword for) end nothing.
    /// </summary>
    public static void EndRegions(IReadOnlyList<InterceptedCall> calls)
    {
        foreach (var call in calls) call.DeclaredIndex = call.CommentIndex;

        foreach (var region in calls.Where(c => c.Uid != null && c.CommentIndex >= 0 && c.CommentKeyword.Length > 0)
                     .GroupBy(c => (c.Uid, c.CommentIndex)))
        {
            var ended = false;
            foreach (var call in region.OrderBy(c => c.Location?.SourceSpan.Start ?? 0))
            {
                if (!ended && !call.IsProjectedAssertion && call.Keyword is "Given" or "When" or "Then"
                    && call.Keyword != call.CommentKeyword) ended = true;

                if (ended) call.DeclaredIndex = -1;
            }
        }
    }

    /// <summary>
    /// Interceptors are opted into per namespace, so the emitted namespace is a CONSTANT rather
    /// than derived from the assembly: a project enables the feature with one predictable line,
    /// identical everywhere, instead of a name that changes per project (and that an assembly name
    /// like "marker-sample" cannot even spell as an identifier).
    /// </summary>
    internal const string Namespace = "Bobcat.Generated";

    /// <summary>
    /// Number every call by its position among the <c>[BobcatStep]</c> calls in its own test method,
    /// in source order. Must run before <see cref="Emit"/>, which writes the ordinal into the
    /// interceptor, and before <see cref="EmitPlan"/>, which writes the plan it indexes into.
    /// </summary>
    /// <remarks>
    /// Source order is by LINE, not by the order the incremental generator happened to hand the
    /// call sites over — that order is an implementation detail of Roslyn's caching and would make a
    /// scenario's plan reshuffle between builds of unchanged source.
    /// </remarks>
    public static void Number(IReadOnlyList<InterceptedCall> calls)
    {
        foreach (var scenario in calls.Where(c => c.Uid != null).GroupBy(c => c.Uid))
        {
            var index = 0;
            foreach (var call in scenario.OrderBy(c => c.Line))
            {
                call.PlannedIndex = index++;
            }
        }
    }

    /// <summary>
    /// The plan a projected test's grammar calls make up, registered for
    /// <see cref="Bobcat.PlannedSteps"/> to serve — what a preview shows, and what tells a stopped
    /// scenario which steps it never reached.
    /// </summary>
    public static string EmitPlan(IReadOnlyList<InterceptedCall> calls) => EmitPlan(calls, carriesHelper: false);

    /// <param name="carriesHelper">
    /// Whether the compilation's <c>PlannedStep</c> has <c>Helper</c> (bobcat#552) — a consumer on an
    /// earlier Bobcat runtime has the record without it, and must still compile.
    /// </param>
    public static string EmitPlan(IReadOnlyList<InterceptedCall> calls, bool carriesHelper)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine($"namespace {Namespace}");
        sb.AppendLine("{");
        sb.AppendLine("    internal static class BobcatPlannedStepRegistration");
        sb.AppendLine("    {");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Register()");
        sb.AppendLine("        {");

        // Armed here rather than when the first scenario starts, because a PREVIEW runs no
        // scenarios: `--list-tests` discovers and exits, and module initializers are the only thing
        // that has run by then. Idempotent, and a no-op unless the environment asks for it.
        sb.AppendLine("            global::Bobcat.ProjectedSpecConsole.EnableIfRequested();");
        sb.AppendLine();

        foreach (var scenario in calls.Where(c => c.Uid != null)
                     .GroupBy(c => c.Uid!)
                     .OrderBy(g => g.Key, System.StringComparer.Ordinal))
        {
            var steps = string.Join(", ", scenario.OrderBy(c => c.PlannedIndex).Select(call =>
                "new global::Bobcat.PlannedStep("
                + $"{Quote(call.Keyword)}, {Quote(call.Template)}, "
                + $"{Quote(ShortTypeName(call.DeclaringType) + "." + call.MethodName)}, "
                + (call.DeclaredIndex >= 0 ? (call.DeclaredIndex + 1).ToString() : "null")
                + $", {call.Line}"
                // The trailing optional table (bobcat#827), written only when there is one
                + (call.Table is null ? "" : $", {Quote(call.Table)}")
                + ")"
                // bobcat#552: which helper the step is, by its vocabulary id
                + (carriesHelper && call.HelperId is not null ? $" {{ Helper = {Quote(call.HelperId)} }}" : "")));

            sb.AppendLine($"            global::Bobcat.PlannedSteps.Register({Quote(scenario.Key)}, {steps});");
        }

        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>True when any call site sits in a projected test — the gate on emitting the plan.</summary>
    public static bool HasPlan(IEnumerable<InterceptedCall> calls) => calls.Any(c => c.Uid != null);

    /// <summary>The declaring type without its namespace, which is how a binding reads best.</summary>
    internal static string ShortTypeName(string fullName)
    {
        var lastDot = fullName.LastIndexOf('.');
        return lastDot >= 0 ? fullName.Substring(lastDot + 1) : fullName;
    }

    /// <summary>
    /// An interceptor for a projected assertion. Its signature has to match the ASSERTION's, not
    /// Bobcat's — type parameters, constraints, optional arguments and all — because that is what the
    /// interceptor feature requires.
    /// </summary>
    /// <remarks>
    /// The original is called STATICALLY through its declaring type rather than as an extension method.
    /// Generated code is not itself intercepted, so recursion was never possible, but the static call
    /// says so at a glance and cannot be broken by a later change to what gets intercepted.
    /// </remarks>
    private static void emitAssertion(StringBuilder sb, InterceptedCall call, int index)
    {
        var definition = call.Definition!;

        var typeParameters = definition.TypeParameters.Length == 0
            ? ""
            : "<" + string.Join(", ", definition.TypeParameters.Select(t => t.Name)) + ">";

        var parameters = definition.Parameters.Select((p, i) => parameterOf(p, i == 0)).ToList();
        var arguments = definition.Parameters.Select(p => Identifier(p.Name)).ToList();

        // The RETURN TYPE has to match too, and for a long time this always wrote `void`.
        // Shouldly's ShouldNotBeNull<T> and ShouldBeOfType<T> return T, so a statement-level call to
        // either was CS9144 in the CONSUMER's build, inside a generated file they cannot edit, over
        // an assertion that compiles perfectly without Bobcat.
        var returnType = definition.ReturnsVoid
            ? "void"
            : definition.ReturnType.ToDisplayString(interceptorFormat);

        sb.AppendLine($"        {call.InterceptsLocation}");
        sb.AppendLine($"        internal static {returnType} __BobcatAssert{index}{typeParameters}(");
        sb.AppendLine($"            {string.Join(", ", parameters)})");

        foreach (var clause in constraintsOf(definition))
        {
            sb.AppendLine($"            {clause}");
        }

        sb.AppendLine("        {");

        if (!definition.ReturnsVoid)
        {
            sb.AppendLine($"            {returnType} __result = default!;");
        }

        sb.AppendLine(
            $"            var __bobcatStep = global::Bobcat.ScenarioRecorder.Step({Quote(call.Keyword)}, "
            + $"{Quote(call.StepText)}, {call.DeclaredIndex}, {call.PlannedIndex});");
        // The receiver is the subject; the first parameter after it that is not a custom message is the
        // expectation, when there is one. Both as VALUES, so the cell is data rather than parsed prose.
        var receiver = arguments.Count > 0 ? arguments[0] : "null";
        var expectation = definition.Parameters
            .Select((p, i) => (p, i))
            .Where(x => x.i > 0 && x.p.Name is not ("customMessage" or "customMessageFunc"))
            .Select(x => Identifier(x.p.Name))
            .FirstOrDefault() ?? "null";

        var original = $"{call.DeclaringTypeSyntax}.{call.MethodName}{typeParameters}"
                       + $"({string.Join(", ", arguments)})";

        // A value-returning assertion's result is captured and handed back, so the interceptor's
        // signature matches and the call site behaves as it did.
        //
        // Returning `default!` after a GATHERED failure is safe, and it is safe for a reason that
        // already exists rather than a new one: only a STATEMENT-level call is ever intercepted
        // (ProjectedAssertions.StatementOf), so the value is discarded at the call site by
        // definition. `x.ShouldNotBeNull().Name.ShouldBe("a")` consumes the result and is not
        // intercepted at all — it throws as it always did, which is what keeps a chain from
        // dereferencing null and reporting an NRE instead of the assertion that failed.
        var invoke = definition.ReturnsVoid ? $"() => {original}" : $"() => __result = {original}";
        var flush = call.FlushesRun ? "true" : "false";

        // No comparison means NO CELL, and that is the closed enum doing its work rather than a
        // shortfall (issue #384). ShouldBeTrue, ShouldBeEquivalentTo and ShouldBeOfType have no
        // expected/actual pair that any row shape could state truthfully, so the step renders as a
        // plain line with its verdict and duration and says nothing it cannot support. The choice
        // is made HERE, by picking the overload, so the runtime never has to decide whether a cell
        // it was handed is describable.
        // bobcat#992: ShouldSatisfyAllConditions, a sub-step per condition. The conditions are the params array
        // (the last parameter); the Action<T> overload hands each one the receiver
        if (call.Conditions is { } conditions)
        {
            var texts = "new string[] { " + string.Join(", ", conditions.Select(Quote)) + " }";
            var array = Identifier(definition.Parameters[definition.Parameters.Length - 1].Name);
            sb.AppendLine(definition.IsGenericMethod
                ? $"            global::Bobcat.AssertionRun.SatisfyAll({invoke}, __bobcatStep, {flush}, {texts}, {receiver}, {array});"
                : $"            global::Bobcat.AssertionRun.SatisfyAll({invoke}, __bobcatStep, {flush}, {texts}, {array});");
        }
        else
        {
            sb.AppendLine(call.Comparison is null
                ? $"            global::Bobcat.AssertionRun.Gather({invoke}, __bobcatStep, {flush});"
                : $"            global::Bobcat.AssertionRun.Gather({invoke}, __bobcatStep, {flush}, "
                  + $"{Quote(call.Subject)}, {receiver}, {expectation}, "
                  + $"global::Bobcat.Engine.Comparison.{call.Comparison});");
        }

        if (!definition.ReturnsVoid)
        {
            sb.AppendLine("            return __result;");
        }

        sb.AppendLine("        }");
        sb.AppendLine();
    }

    /// <summary>
    /// Whether an interceptor matching <paramref name="definition"/> exactly can be written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The failure this prevents is a broken consumer build, which is the worst one available.</b>
    /// C#'s interceptor feature requires an exact signature match; anything short of it is CS9144 in
    /// a generated file the author cannot edit, over an assertion that compiles perfectly without
    /// Bobcat. The honest degradation is the one issue #384 already chose for an assertion Bobcat
    /// cannot describe — <i>produce no cell at all and let the step render as a plain line</i> — and
    /// this extends it one step: from "no comparison for this name" to "no signature that can match
    /// this call". A lost cell is a small, visible loss; a build that will not compile is not.
    /// </para>
    /// <para>
    /// <b>Why a guard and not only the fix.</b> The return type was the actual defect and is fixed
    /// (see <c>emitAssertion</c>). Without this, the next assertion whose shape cannot be reproduced
    /// re-introduces exactly the same consumer-visible break, and it would again be discovered by
    /// somebody's build rather than by this repository's tests.
    /// </para>
    /// <para>
    /// By-reference parameters and by-reference returns are the shapes that cannot be reproduced
    /// through the <c>Gather</c> lambda: a <c>ref</c>/<c>out</c> argument cannot be captured by a
    /// closure, and a <c>ref</c> return cannot be stored in a local and handed back.
    /// </para>
    /// </remarks>
    internal static bool CanReproduce(IMethodSymbol definition)
        => !definition.ReturnsByRef
           && !definition.ReturnsByRefReadonly
           && definition.Parameters.All(p => p.RefKind == RefKind.None);

    /// <summary>
    /// Fully qualified AND nullability-annotated. The plain fully-qualified form drops <c>?</c>, and an
    /// interceptor whose <c>string</c> should have been <c>string?</c> is CS9159 in the consumer's build
    /// — a warning in a file they cannot edit.
    /// </summary>
    private static readonly SymbolDisplayFormat interceptorFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>One parameter of the intercepted signature, reproduced exactly.</summary>
    private static string parameterOf(IParameterSymbol parameter, bool isReceiver)
    {
        var modifiers = isReceiver ? "this " : parameter.IsParams ? "params " : "";
        var text = $"{modifiers}{parameter.Type.ToDisplayString(interceptorFormat)} " + Identifier(parameter.Name);

        // `this T actual = default` is CS1743 — a receiver cannot carry one even when the original
        // declares it, and the call site always supplies it anyway.
        if (isReceiver || !parameter.HasExplicitDefaultValue) return text;

        return text + " = " + defaultOf(parameter);
    }

    /// <summary>
    /// An optional parameter's default, which the interceptor must repeat or the call site no longer
    /// matches.
    /// </summary>
    private static string defaultOf(IParameterSymbol parameter)
    {
        var value = parameter.ExplicitDefaultValue;
        if (value is null) return "default";

        // An ENUM default first, and this is a real bug it is fixing rather than a tidy-up.
        // ExplicitDefaultValue boxes an enum as its UNDERLYING primitive, so `value.GetType()
        // .IsPrimitive` below is true for one and the bare number was emitted — CS1750, "a value
        // of type 'int' cannot be used as a default parameter because there are no standard
        // conversions to type 'Case'", in the CONSUMER's build. Shouldly's ShouldContain,
        // ShouldStartWith and ShouldEndWith over a string all take `Case caseSensitivity =
        // Case.Sensitive`, so three more assertions were unusable for the same reason
        // ShouldNotBeNull was (issue #410). The comment on the old code said enums fell through to
        // `default`; the guard order meant they never reached it.
        //
        // Cast rather than `default`, which would be right only for a zero-valued member.
        var type = unwrapNullable(parameter.Type);
        if (type.TypeKind == TypeKind.Enum)
        {
            return $"({type.ToDisplayString(interceptorFormat)})({value})";
        }

        return value switch
        {
            bool flag => flag ? "true" : "false",
            string text => Quote(text),
            char character => "'" + character + "'",

            // A primitive as its literal. Anything else — a decimal, a struct default — as
            // `default`, which is legal for every optional parameter.
            var primitive when primitive.GetType().IsPrimitive => primitive.ToString()!.ToLowerInvariant(),
            _ => "default"
        };
    }

    /// <summary>
    /// <c>T</c> for a <c>T?</c> value type, otherwise the type itself — so a nullable enum default is
    /// recognised as the enum it is.
    /// </summary>
    private static ITypeSymbol unwrapNullable(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    /// <summary>
    /// The <c>where</c> clauses of the intercepted signature. Omitting a constraint the original
    /// declares is a build error in the consumer's own compilation, so they are reproduced rather than
    /// hoped about.
    /// </summary>
    private static IEnumerable<string> constraintsOf(IMethodSymbol definition)
        => constraintsOf(definition.TypeParameters);

    private static IEnumerable<string> constraintsOf(IEnumerable<ITypeParameterSymbol> typeParameters)
    {
        foreach (var parameter in typeParameters)
        {
            var constraints = new List<string>();

            if (parameter.HasReferenceTypeConstraint) constraints.Add("class");
            if (parameter.HasValueTypeConstraint) constraints.Add("struct");
            if (parameter.HasUnmanagedTypeConstraint) constraints.Add("unmanaged");
            if (parameter.HasNotNullConstraint) constraints.Add("notnull");

            constraints.AddRange(parameter.ConstraintTypes.Select(t => t.ToDisplayString(interceptorFormat)));

            if (parameter.HasConstructorConstraint) constraints.Add("new()");

            if (constraints.Count > 0) yield return $"where {parameter.Name} : {string.Join(", ", constraints)}";
        }
    }

    public static string Emit(IEnumerable<InterceptedCall> calls)
    {
        const string ns = Namespace;
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("namespace System.Runtime.CompilerServices");
        sb.AppendLine("{");
        sb.AppendLine("    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]");
        sb.AppendLine("    file sealed class InterceptsLocationAttribute : Attribute");
        sb.AppendLine("    {");
        sb.AppendLine("        public InterceptsLocationAttribute(int version, string data) { }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"namespace {ns}");
        sb.AppendLine("{");
        sb.AppendLine("    file static class BobcatStepInterceptors");
        sb.AppendLine("    {");

        var index = 0;
        foreach (var call in calls)
        {
            if (call.IsProjectedAssertion)
            {
                emitAssertion(sb, call, index++);
                continue;
            }

            // An instance helper's receiver is the interceptor's own first parameter; a static one has none.
            var declared = call.ParameterTypes.Select((t, i) => $"{t} {call.ParameterIdentifiers[i]}");
            var parameters = string.Join(", ", call.IsStatic
                ? declared
                : new[] { $"{call.DeclaringTypeSyntax} __bobcatReceiver" }.Concat(declared));
            var thisModifier = !call.IsStatic || call.IsExtension ? "this " : "";
            var arguments = string.Join(", ", call.ParameterIdentifiers.Select((name, i) => call.ArgumentModifiers[i] + name));
            var target = (call.IsStatic ? call.DeclaringTypeSyntax : "__bobcatReceiver")
                         + $".{call.MethodName}{call.TypeArguments}";

            var typeParameters = call.TypeParameters.Count == 0
                ? ""
                : "<" + string.Join(", ", call.TypeParameters.Select(t => t.Name)) + ">";

            sb.AppendLine($"        {call.InterceptsLocation}");
            sb.AppendLine($"        internal static {call.ReturnType} __BobcatStep{index}{typeParameters}(");
            sb.AppendLine($"            {thisModifier}{parameters})");

            foreach (var clause in constraintsOf(call.TypeParameters))
            {
                sb.AppendLine($"            {clause}");
            }

            sb.AppendLine("        {");
            // The values, not the syntax (issue #339). Only the placeholders that survived
            // compile-time substitution are passed — a step with none allocates nothing.
            var values = call.RuntimeArguments.Count == 0
                ? ""
                : ", new global::Bobcat.StepArgument[] { "
                  + string.Join(", ", call.RuntimeArguments.Select(name => $"new({Quote(name)}, {Identifier(name)})"))
                  + " }";

            sb.AppendLine($"            var __bobcatStep = global::Bobcat.ScenarioRecorder.Step({Quote(call.Keyword)}, {Quote(call.StepText)}, {call.DeclaredIndex}, {call.PlannedIndex}{values});");

            if (call.ReturnsTask && call.ReturnsBool)
            {
                // An asynchronous Fact: the answer decides the verdict, and the step ends when the
                // work ends so it still carries a real duration.
                sb.AppendLine($"            return global::Bobcat.MarkerStepRuntime.TrackFact({target}({arguments}), __bobcatStep);");
            }
            else if (call.ReturnsTask)
            {
                // End the step when the helper's work ends, not when it hands back a Task.
                sb.AppendLine($"            return global::Bobcat.MarkerStepRuntime.Track({target}({arguments}), __bobcatStep);");
            }
            else if (call.ReturnsBool)
            {
                // A synchronous Fact. The answer flows through to the caller untouched.
                emitSynchronousCall(sb,
                    $"return global::Bobcat.MarkerStepRuntime.Fact({target}({arguments}), __bobcatStep);");
            }
            else if (call.ReturnsVoid)
            {
                // `return receiver.M();` is CS0127 on a void helper, in the CONSUMER's build and in
                // a file they cannot edit. It went unnoticed until #304's end-to-end test compiled
                // the first interceptor inside this repository: every earlier check read the
                // generated text, and Marten's helpers all return Task.
                emitSynchronousCall(sb, $"{target}({arguments});");
            }
            else
            {
                emitSynchronousCall(sb, $"return {target}({arguments});");
            }

            sb.AppendLine("        }");
            sb.AppendLine();
            index++;
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// A synchronous helper call, bracketed so that an exception becomes the STEP's verdict and not
    /// only the test's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why not <c>using (step)</c>.</b> It was, and a step that threw rendered green. Disposal
    /// runs on the way out of a <c>using</c> either way, and disposal alone means "the step ended" —
    /// nothing in it says the step ended badly. The scenario was still reported red by the runner, so
    /// the only visible symptom was a specification whose failing line was the one line marked
    /// <c>✓</c>; it surfaced the first time a projected spec was rendered to a console rather than
    /// only published. The asynchronous path never had the bug because
    /// <c>MarkerStepRuntime.Track</c> has always caught and reported — this is the same two lines,
    /// inline, for the path that cannot await.
    /// </para>
    /// <para>
    /// Rethrown unchanged: whether a failed step ends the test is the test framework's decision, and
    /// swallowing here would quietly turn every projected step into a continue-on-error one.
    /// </para>
    /// </remarks>
    private static void emitSynchronousCall(StringBuilder sb, string invocation)
    {
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine($"                {invocation}");
        sb.AppendLine("            }");
        sb.AppendLine("            catch (global::System.Exception __bobcatException)");
        sb.AppendLine("            {");
        sb.AppendLine("                (__bobcatStep as global::Bobcat.IStepHandle)?.Fail(__bobcatException);");
        sb.AppendLine("                throw;");
        sb.AppendLine("            }");
        sb.AppendLine("            finally");
        sb.AppendLine("            {");
        sb.AppendLine("                __bobcatStep.Dispose();");
        sb.AppendLine("            }");
    }

    /// <summary>
    /// The type parameters in scope inside <paramref name="type"/>'s original definition — every
    /// containing type's, outermost first — which is the order C# hands type arguments to an
    /// interceptor in.
    /// </summary>
    private static List<ITypeParameterSymbol> typeParametersOf(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = type.OriginalDefinition; current != null; current = current.ContainingType)
        {
            chain.Insert(0, current);
        }

        return chain.SelectMany(t => t.TypeParameters).ToList();
    }

    /// <summary>
    /// Null when a file-local class in this assembly can call <paramref name="method"/>, else what keeps it
    /// out, in the words the author would use to fix it.
    /// </summary>
    internal static string? InaccessibilityOf(IMethodSymbol method, Compilation compilation)
    {
        if (compilation.IsSymbolAccessibleWithin(method.OriginalDefinition, compilation.Assembly)) return null;

        if (!compilation.IsSymbolAccessibleWithin(method.ContainingType, compilation.Assembly))
        {
            return $"declared on '{method.ContainingType.ToDisplayString()}', which the rest of the assembly cannot reach";
        }

        return method.DeclaredAccessibility switch
        {
            Accessibility.Private => "private",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedAndInternal => "private protected",
            _ => "not accessible from the assembly"
        };
    }

    /// <summary>The name as it can be written in generated code.</summary>
    internal static string Identifier(string name)
        => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    internal static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
}
