using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#449: one <c>SpecificationBindingDescriptor</c> per test of a <c>[BobcatFeature]</c> class — its
/// <c>{Feature}/{Scenario}</c> identity and the command it sends — so the specifications are a model
/// source of their own and an <c>EventModelDefinition</c> needs no <c>LinksToSpecification</c> to be
/// joined to them (jasperfx#995).
/// </summary>
/// <remarks>
/// <para>
/// <b>The command is what the test already says.</b> The first <c>When…</c> call whose first argument
/// is <c>Specify&lt;T&gt;()…</c> or <c>new T(…)</c> names it. A <c>[BobcatSlice]</c> on the test or its
/// class (#324) names the slice outright — <c>SliceType = typeof(…)</c>, or <c>SliceName</c> where no type
/// bears the slice's name — with the <c>Domain</c> that tells modules apart, and the join then uses
/// it instead of the inference. A method's attribute replaces its class's, as it does at run time.
/// </para>
/// <para>
/// <b>Gated on the contract.</b> Emitted only where the compilation can see JasperFx's
/// <c>SpecificationBindingDescriptor</c> and <c>SpecificationManifestAttribute</c> (jasperfx#997);
/// anywhere else there is nothing to emit against.
/// </para>
/// </remarks>
internal static class SpecificationManifest
{
    public const string GateTypeName = "JasperFx.Events.EventModeling.SpecificationBindingDescriptor";
    public const string ManifestAttributeName = "JasperFx.Events.EventModeling.SpecificationManifestAttribute";
    private const string FeatureAttribute = "Bobcat.BobcatFeatureAttribute";
    private const string RuleAttribute = "Bobcat.BobcatRuleAttribute";
    private const string SliceAttribute = "Bobcat.BobcatSliceAttribute";

    // netstandard2.0: classes with value equality rather than records, so the pipeline stays incremental
    internal sealed class Binding : IEquatable<Binding>
    {
        public Binding(string identity, string? commandType, string? sliceName, string? domain, string? @namespace)
            : this(identity, commandType, sliceName, domain, @namespace, ImmutableArray<string>.Empty)
        {
        }

        public Binding(string identity, string? commandType, string? sliceName, string? domain, string? @namespace,
            ImmutableArray<string> resolvedTypes)
            : this(identity, commandType, sliceName, domain, @namespace, resolvedTypes, null)
        {
        }

        public Binding(string identity, string? commandType, string? sliceName, string? domain, string? @namespace,
            ImmutableArray<string> resolvedTypes, SpecificationBodies.Body? body)
            : this(identity, commandType, sliceName, domain, @namespace, resolvedTypes, body, null)
        {
        }

        public Binding(string identity, string? commandType, string? sliceName, string? domain, string? @namespace,
            ImmutableArray<string> resolvedTypes, SpecificationBodies.Body? body, string? rule)
        {
            Rule = rule;
            Identity = identity;
            CommandType = commandType;
            SliceName = sliceName;
            Domain = domain;
            Namespace = @namespace;
            ResolvedTypes = resolvedTypes;
            Body = body;
        }

        public string Identity { get; }
        public string? CommandType { get; }
        public string? SliceName { get; }
        public string? Domain { get; }
        public string? Namespace { get; }

        /// <summary>
        /// Every type the test's role-stamped calls named, global::-qualified, in call order (bobcat#462) —
        /// the same list the slice's <c>SpecificationDescriptor</c> carries, and #107's join target.
        /// </summary>
        public ImmutableArray<string> ResolvedTypes { get; }

        /// <summary>
        /// What the test gives, does and expects (bobcat#861), for <c>SpecificationBindingDescriptor.Body</c>; null
        /// when the test states nothing a body could carry.
        /// </summary>
        public SpecificationBodies.Body? Body { get; }

        /// <summary>The Example Mapping rule the test claims (bobcat#575), for <c>SpecificationBindingDescriptor.Rule</c>.</summary>
        public string? Rule { get; }

        public bool Equals(Binding? other)
            => other is not null && Identity == other.Identity && CommandType == other.CommandType
               && SliceName == other.SliceName && Domain == other.Domain && Namespace == other.Namespace
               && ResolvedTypes.SequenceEqual(other.ResolvedTypes) && Equals(Body, other.Body)
               && Rule == other.Rule;

        public override bool Equals(object? obj) => Equals(obj as Binding);

        public override int GetHashCode() => Identity.GetHashCode();
    }

    internal sealed class Feature : IEquatable<Feature>
    {
        public Feature(string className, ImmutableArray<Binding> bindings)
        {
            ClassName = className;
            Bindings = bindings;
        }

        public string ClassName { get; }
        public ImmutableArray<Binding> Bindings { get; }

        public bool Equals(Feature? other)
            => other is not null && ClassName == other.ClassName && Bindings.SequenceEqual(other.Bindings);

        public override bool Equals(object? obj) => Equals(obj as Feature);

        public override int GetHashCode() => ClassName.GetHashCode();
    }

    public static bool IsCandidate(SyntaxNode node)
        => node is ClassDeclarationSyntax { AttributeLists.Count: > 0 };

    public static Feature? Extract(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        var declaration = (ClassDeclarationSyntax)ctx.Node;
        if (ctx.SemanticModel.GetDeclaredSymbol(declaration, ct) is not INamedTypeSymbol type) return null;

        var feature = attribute(type, FeatureAttribute);
        var classSlice = attribute(type, SliceAttribute);
        // bobcat#1026: a [BobcatRule] class is a feature, titled by the class around it
        var ruled = attribute(type, RuleAttribute) is not null;
        if (feature is null && classSlice is null && !ruled) return null;

        var featureTitle = ruled && feature is null
            ? FeatureClasses.Title(type)
            : MarkerSpecNaming.FeatureTitle(type.Name, feature?.ConstructorArguments.FirstOrDefault().Value as string);

        var bindings = ImmutableArray.CreateBuilder<Binding>();
        foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (!isTest(method)) continue;
            if (ctx.SemanticModel.GetDeclaredSymbol(method, ct) is not IMethodSymbol symbol) continue;

            var identity = MarkerSpecNaming.Identity(featureTitle, MarkerCommentSpecs.ScenarioTitleOf(method, ctx.SemanticModel, ct));
            // A method attribute stating only TriggeredBy (bobcat#463) says nothing about WHICH slice, so it
            // keeps the class's binding rather than replacing it with none — as the Event Model fold does
            // bobcat#861: [BobcatSpec(typeof(X))] / [BobcatTheory] carry the same slice settings under another spelling
            // (issue #403), read here as the Event Model fold reads them, so a one-attribute spec is in the manifest
            // bobcat#575: nor does one stating only a Rule
            var methodSlice = new[] { attribute(symbol, SliceAttribute), specAttribute(symbol) }
                .FirstOrDefault(x => x is not null && !onlyProse(x));
            var explicitSlice = methodSlice ?? classSlice;

            // bobcat#462: a role-stamped act names the command by contract; the name-based inference is
            // the fallback for a vocabulary that declares no roles. A test whose act is a read (bobcat#501) sends
            // no command, so an arranging When… must not be inferred as one
            var roles = ProjectedRoles.Read(method, ctx.SemanticModel, ct);
            // bobcat#681: as the Event Model fold does, an act naming no command sends the binding's type if it passes one
            if (explicitSlice is not null) roles.AdoptBoundCommand(sliceOf(explicitSlice));
            // bobcat#615: neither does a test whose last act names no command -- an earlier When… arranged state. An act
            // found through a helper declaring no role (bobcat#681) keeps the name-based inference it always had
            var command = roles.ReadAct is not null || (roles.UnstampedAct is not null && roles.WrappedAct is null)
                ? null
                : roles.Act ?? inferCommand(method, ctx.SemanticModel, ct);
            var resolved = roles.ResolvedTypes().ToImmutableArray();
            // bobcat#861: the body, read after the bound command was adopted so the act is the fold's act
            var body = SpecificationBodies.Read(method, ctx.SemanticModel, roles, MarkerCommentSpecs.IsPending(method), ct);
            var carried = body.IsEmpty ? null : body;
            // bobcat#575: the claimed rule, by the rule the Event Model fold follows (MarkerCommentSpecs.ClaimedRuleOf)
            var rule = claimedRule(symbol, type, methodSlice, classSlice);
            var binding = explicitSlice is not null
                ? fromAttribute(identity, command, explicitSlice, resolved, carried, rule)
                : new Binding(identity, command, null, null, null, resolved, carried, rule);

            if (binding.CommandType is null && binding.SliceName is null) continue;
            bindings.Add(binding);
        }

        return bindings.Count == 0 ? null : new Feature(type.ToDisplayString(), bindings.ToImmutable());
    }

    public static string Emit(IEnumerable<Feature> features) => Emit(features, carriesResolvedTypes: false);

    public static string Emit(IEnumerable<Feature> features, bool carriesResolvedTypes) => Emit(features, carriesResolvedTypes, carriesBody: false);

    /// <param name="carriesResolvedTypes">
    /// Whether the compilation's <c>SpecificationBindingDescriptor</c> has <c>ResolvedTypes</c> — a
    /// consumer on an older JasperFx has the descriptor without it, and must still compile.
    /// </param>
    /// <param name="carriesBody">
    /// Whether it has <c>Body</c> (jasperfx#1300, JasperFx 3.18) — the same degradation for the body (bobcat#861).
    /// </param>
    public static string Emit(IEnumerable<Feature> features, bool carriesResolvedTypes, bool carriesBody)
        => Emit(features, carriesResolvedTypes, carriesBody, carriesRule: false);

    /// <param name="carriesRule">
    /// Whether it has <c>Rule</c> (jasperfx#1307, JasperFx 3.19) — the claimed rule (bobcat#575). The body states the
    /// claim as its own <c>Rule</c> whatever this says, as the descriptor's does.
    /// </param>
    public static string Emit(IEnumerable<Feature> features, bool carriesResolvedTypes, bool carriesBody, bool carriesRule)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> bobcat#449: each specification and the command or slice it exercises");
        sb.AppendLine("#nullable enable");
        // bobcat#528: JasperFx's attribute, so a model command reads the manifest without referencing Bobcat
        sb.AppendLine("[assembly: global::JasperFx.Events.EventModeling.SpecificationManifest(typeof(global::Bobcat.Generated.SpecificationBindings))]");
        sb.AppendLine();
        sb.AppendLine("namespace Bobcat.Generated");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>The specifications in this assembly as JasperFx specification bindings (jasperfx#995).</summary>");
        sb.AppendLine("    internal static class SpecificationBindings");
        sb.AppendLine("    {");
        sb.AppendLine("        public static global::System.Collections.Generic.IReadOnlyList<global::JasperFx.Events.EventModeling.SpecificationBindingDescriptor> All { get; } =");
        sb.AppendLine("            new global::JasperFx.Events.EventModeling.SpecificationBindingDescriptor[]");
        sb.AppendLine("            {");
        foreach (var binding in features.OrderBy(x => x.ClassName, StringComparer.Ordinal).SelectMany(x => x.Bindings))
        {
            var init = new List<string>();
            if (binding.CommandType is not null)
                init.Add($"CommandType = global::JasperFx.Descriptors.TypeDescriptor.For(typeof({binding.CommandType}))");
            if (binding.SliceName is not null) init.Add($"SliceName = {literal(binding.SliceName)}");
            if (binding.Domain is not null) init.Add($"Domain = {literal(binding.Domain)}");
            if (binding.Namespace is not null) init.Add($"Namespace = {literal(binding.Namespace)}");
            if (carriesResolvedTypes && binding.ResolvedTypes.Length > 0)
            {
                var types = binding.ResolvedTypes.Select(x => $"global::JasperFx.Descriptors.TypeDescriptor.For(typeof({x}))");
                init.Add($"ResolvedTypes = new global::JasperFx.Descriptors.TypeDescriptor[] {{ {string.Join(", ", types)} }}");
            }

            if (carriesRule && binding.Rule is not null) init.Add($"Rule = {literal(binding.Rule)}");
            if (carriesBody && binding.Body is not null) init.Add($"Body = {SpecificationBodies.Emit(binding.Body, binding.Rule)}");

            sb.AppendLine($"                new({literal(binding.Identity)}) {{ {string.Join(", ", init)} }},");
        }

        sb.AppendLine("            };");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    // SliceType means exactly SliceName = type.Name (#324)
    private static Binding fromAttribute(string identity, string? command, AttributeData data, ImmutableArray<string> resolved,
        SpecificationBodies.Body? body, string? rule)
    {
        TypedConstant arg(string name) => data.NamedArguments.FirstOrDefault(x => x.Key == name).Value;

        return new Binding(identity, command, sliceOf(data), arg("Domain").Value as string, null, resolved, body, rule);
    }

    /// <summary>
    /// The rule a test claims (bobcat#575), read from attribute metadata: the method's own <c>Rule</c> on any of its
    /// slice or spec attributes, else the class's <c>[BobcatSlice(Rule = "…")]</c> unless the method binds another
    /// slice than the class does. The same rule as <see cref="MarkerCommentSpecs.ClaimedRuleOf"/>.
    /// </summary>
    private static string? claimedRule(IMethodSymbol method, INamedTypeSymbol type, AttributeData? methodSlice, AttributeData? classSlice)
    {
        var own = ruleOf(method.GetAttributes().Where(isSliceOrSpec));
        if (own is not null) return own;

        // bobcat#1026: [BobcatRule("…")] is the class's rule, and wins over a class-level [BobcatSlice(Rule = "…")]
        var fallback = FeatureClasses.RuleOf(type) ?? ruleOf(type.GetAttributes().Where(isSliceOrSpec));
        if (fallback is null) return null;

        var bound = methodSlice is null ? null : sliceOf(methodSlice);
        var classBound = classSlice is null ? null : sliceOf(classSlice);
        return bound is null || classBound is null || bound == classBound ? fallback : null;
    }

    private static bool isSliceOrSpec(AttributeData a)
        => a.AttributeClass?.ToDisplayString() == SliceAttribute
           || a.AttributeClass?.Name is MarkerCommentSpecs.SpecAttributeName + "Attribute" or MarkerCommentSpecs.TheoryAttributeName + "Attribute";

    private static string? ruleOf(IEnumerable<AttributeData> attributes)
        => attributes
            .Select(a => (a.NamedArguments.FirstOrDefault(x => x.Key == "Rule").Value.Value as string)?.Trim())
            .FirstOrDefault(x => x is { Length: > 0 });

    private static string? sliceOf(AttributeData data)
    {
        TypedConstant arg(string name) => data.NamedArguments.FirstOrDefault(x => x.Key == name).Value;
        // [BobcatSpec(typeof(X))]'s positional argument is its SliceType (#403)
        var positional = data.ConstructorArguments.FirstOrDefault(namesSlice).Value as INamedTypeSymbol;
        return (arg("SliceType").Value as INamedTypeSymbol ?? positional)?.Name ?? arg("SliceName").Value as string;
    }

    // bobcat#955: only a typeof(…) among the constructor arguments names a slice. Bobcat.Xunit's constructors also take the
    // [CallerFilePath] / [CallerLineNumber] pair (#403), which the compiler fills in, so even a bare [BobcatSpec] has two
    // constructor arguments. The Event Model fold reads only a written typeof(…) (MarkerCommentSpecs.sliceTags)
    private static bool namesSlice(TypedConstant argument) => argument.Kind == TypedConstantKind.Type;

    // Bobcat.Xunit's [BobcatSpec] / [BobcatTheory], matched by simple name as everywhere else in the generator: it never
    // sees the runner adapter that declares them. One that states none of the settings the fold rebinds on -- a bare
    // [BobcatSpec], or one stating only a Rule, a TriggeredBy, Pending or a Name -- binds nothing here: its class's stands
    private static AttributeData? specAttribute(ISymbol symbol)
        => symbol.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.Name is MarkerCommentSpecs.SpecAttributeName + "Attribute" or MarkerCommentSpecs.TheoryAttributeName + "Attribute"
            && (a.ConstructorArguments.Any(namesSlice)
                || a.NamedArguments.Any(x => x.Key is "SliceType" or "SliceName" or "Domain" or "Chapter" or "Pattern")));

    // A method attribute stating only prose -- TriggeredBy (bobcat#463), Rule (bobcat#575) -- names no slice
    private static bool onlyProse(AttributeData data)
        => !data.ConstructorArguments.Any(namesSlice)
           && data.NamedArguments.Length > 0 && data.NamedArguments.All(x => x.Key is "TriggeredBy" or "Rule");

    // The LAST When…(Specify<T>()…) or When…(new T(…)) in the test names the command it sends (bobcat#464).
    // A spec may arrange state by sending earlier commands -- an HTTP slice that has to WhenPosted a create
    // before the act it is about has no GivenEvents shortcut -- so "first wins" would bind it to the arrange.
    private static string? inferCommand(MethodDeclarationSyntax method, SemanticModel model, CancellationToken ct)
    {
        string? command = null;
        foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = invocation.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                GenericNameSyntax generic => generic.Identifier.ValueText,
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => null
            };

            if (name is null || !name.StartsWith("When", StringComparison.Ordinal)) continue;
            if (invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } argument) continue;

            var type = argument switch
            {
                ObjectCreationExpressionSyntax creation => model.GetTypeInfo(creation, ct).Type,
                _ => specified(argument, model, ct)
            };

            // The last When names the command; one generated code cannot write typeof(…) of — a private
            // or file-local record — names none, rather than handing the act to an earlier When
            if (type is INamedTypeSymbol named && named.TypeKind != TypeKind.Error)
                command = ProjectedRoles.IsNameable(named, model.Compilation) ? qualified(named) : null;
        }

        return command;
    }

    // Specify<T>() at the root of a .With(...)/.Check(...) chain
    private static ITypeSymbol? specified(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
    {
        var current = expression;
        while (current is InvocationExpressionSyntax invocation)
        {
            if (invocation.Expression is GenericNameSyntax { Identifier.ValueText: "Specify", TypeArgumentList.Arguments.Count: 1 } generic)
                return model.GetTypeInfo(generic.TypeArgumentList.Arguments[0], ct).Type;

            current = invocation.Expression is MemberAccessExpressionSyntax member ? member.Expression : null;
        }

        return null;
    }

    // The same reading as the Event Model fold's (bobcat#861): a [BobcatSpec] / [BobcatTheory] is a test the manifest
    // lists too, which is what lets a pending specification's status reach its binding
    private static bool isTest(MethodDeclarationSyntax method) => MarkerCommentSpecs.IsTestMethod(method);

    private static AttributeData? attribute(ISymbol symbol, string fullName)
        => symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == fullName);

    // The manifest's CommandType is global::-qualified all the way down, type arguments included (bobcat#923):
    // stripping only the outer global:: left a generic command's arguments to bind inside the generated namespace
    private static string qualified(INamedTypeSymbol type)
        => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static string literal(string text)
        => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
}
