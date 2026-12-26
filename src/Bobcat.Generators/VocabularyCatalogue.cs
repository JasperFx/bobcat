using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#552: every step helper a spec project can call — its own and those of the vocabularies it
/// references — with how often the project calls each, for <c>bobcat vocabulary</c>. Storyteller's
/// <c>dump-fixtures</c>, and the usage half of design/bdd-tools-comparison.md's C9.
/// </summary>
/// <remarks>
/// <para>
/// <b>What a helper is, from attributes and metadata.</b> A method carrying a step attribute
/// (<c>[Given]</c>/<c>[When]</c>/<c>[Then]</c>/<c>[Check]</c>/<c>[Step]</c>, or a project's own deriving
/// from one); a method stating something to the Event Model (<c>[EventModelRole]</c>,
/// <c>[EventModelTrigger]</c>, <c>[EventModelAct]</c>, <c>[EventModelOutcome]</c>); or a member of
/// WolverineFx.Bobcat's scenario types that a preview shows as a step — <see cref="VocabularyCalls"/>'s
/// rule (bobcat#625), kept so the catalogue and the preview name the same things. No method body is read.
/// </para>
/// <para>
/// <b>Usage is counted by the compiler</b>, so it needs no run: every reference to a helper in the
/// compilation, split into calls and the test methods that make them. A helper nothing references is
/// BOBCAT046, for the project's own helpers only — a shared vocabulary is there to be chosen from.
/// </para>
/// <para>
/// One pass per compilation, cached. It binds only names a helper answers to (bobcat#815).
/// </para>
/// </remarks>
internal static class VocabularyCatalogue
{
    /// <summary>The runtime type the generated registration calls; no catalogue is emitted without it.</summary>
    public const string RuntimeTypeName = "Bobcat.Runtime.SpecVocabulary";

    internal sealed class Parameter
    {
        public string Name = "";
        public string Type = "";
        public string? Modifier;
        public bool Optional;
    }

    internal sealed class Helper
    {
        public string Id = "";
        public string Kind = "step";
        public string Keyword = "";
        public string Text = "";
        public string Class = "";
        public string Method = "";
        public string Signature = "";
        public string? Returns;
        public List<Parameter> Parameters = new();
        public List<string> TypeParameters = new();
        public List<(string Role, string From)> Roles = new();
        public string? Act;
        public string? Trigger;
        public string? Outcome;

        /// <summary>Declared in the compilation itself, rather than in a referenced assembly.</summary>
        public bool FromProject;

        public string Assembly = "";
        public bool IsStatic;

        /// <summary>Call sites in the compilation.</summary>
        public int Calls;

        /// <summary>Test methods that call it directly.</summary>
        public int Specs => SpecSites.Count;

        internal readonly HashSet<SyntaxNode> SpecSites = new();

        /// <summary>Every use, a call or not: a method group, a <c>nameof</c>, its name in a string.</summary>
        public int References;

        /// <summary>The method's identifier, for BOBCAT046; null for a referenced helper.</summary>
        public Location? Declaration;

        /// <summary>A test method, or one a runtime may reach without a reference this compilation can see.</summary>
        public bool ReachedSomeOtherWay;

        /// <summary>The step as a reader says it: <c>Given an order for {customer}</c>.</summary>
        public override string ToString() => Keyword.Length > 0 ? Keyword + " " + Text : Text;
    }

    internal sealed class Catalogue
    {
        public List<Helper> Helpers = new();

        /// <summary>How many test methods the compilation declares: what makes it a spec project.</summary>
        public int TestMethods;
    }

    private static readonly ConditionalWeakTable<Compilation, Catalogue> catalogues = new();

    public static Catalogue Read(Compilation compilation, CancellationToken ct)
    {
        if (catalogues.TryGetValue(compilation, out var known)) return known;

        var catalogue = read(compilation, ct);
        return catalogues.GetValue(compilation, _ => catalogue);
    }

    /// <summary>
    /// The project's own helpers that nothing in it references (BOBCAT046). Empty for a compilation with
    /// no test methods: a shared vocabulary's helpers are called from the projects that reference it.
    /// </summary>
    public static IEnumerable<Helper> Unused(Catalogue catalogue)
        => catalogue.TestMethods == 0
            ? Enumerable.Empty<Helper>()
            : catalogue.Helpers.Where(x => x.FromProject && x.References == 0 && !x.ReachedSomeOtherWay && x.Declaration != null);

    private static Catalogue read(Compilation compilation, CancellationToken ct)
    {
        var catalogue = new Catalogue();
        var bySymbol = new Dictionary<IMethodSymbol, Helper>(SymbolEqualityComparer.Default);

        void add(IMethodSymbol method, bool fromProject, Location? declaration, bool isTest)
        {
            if (method.MethodKind != MethodKind.Ordinary) return;
            var definition = method.OriginalDefinition;
            if (bySymbol.ContainsKey(definition)) return;
            if (!qualifies(definition)) return;

            // An override is the helper it overrides, listed once, where it was first declared
            if (!SymbolEqualityComparer.Default.Equals(Canonical(definition), definition)) return;

            var helper = describe(definition);
            helper.FromProject = fromProject;
            helper.Declaration = declaration;
            helper.ReachedSomeOtherWay = isTest || definition.IsAbstract || definition.ExplicitInterfaceImplementations.Length > 0
                                         || implementsAnInterfaceMember(definition) || carriesAnotherLibrarysAttribute(definition);
            bySymbol[definition] = helper;
            catalogue.Helpers.Add(helper);
        }

        // Every name a helper could answer to, known before a single symbol is: the pass that finds the
        // project's helpers also keeps the handful of names worth binding afterwards, so the trees are
        // walked once
        var stepNames = StepCallCandidates.StepNamesIn(compilation, ct);
        bool couldNameAHelper(string text) => stepNames.Contains(text) || VocabularyCalls.KeywordOf(text) != null;

        var uses = new List<SyntaxNode>();

        // 1. The project's own, found by syntax first so that only a method that could be a helper is bound
        foreach (var tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (var node in tree.GetRoot(ct).DescendantNodes())
            {
                if (node is SimpleNameSyntax name)
                {
                    if (couldNameAHelper(name.Identifier.ValueText)) uses.Add(name);
                    continue;
                }

                if (node is LiteralExpressionSyntax literal)
                {
                    if (literal.IsKind(SyntaxKind.StringLiteralExpression) && couldNameAHelper(literal.Token.ValueText)) uses.Add(literal);
                    continue;
                }

                if (node is not MethodDeclarationSyntax method) continue;
                ct.ThrowIfCancellationRequested();

                var isTest = MarkerCommentSpecs.IsTestMethod(method);
                if (isTest) catalogue.TestMethods++;

                var mightBeHelper = method.AttributeLists.Count > 0
                                    || (VocabularyCalls.KeywordOf(method.Identifier.ValueText) != null
                                        && method.Parent is TypeDeclarationSyntax { BaseList: not null });
                if (!mightBeHelper) continue;

                model ??= compilation.GetSemanticModel(tree);
                if (model.GetDeclaredSymbol(method, ct) is IMethodSymbol symbol)
                    add(symbol, fromProject: true, method.Identifier.GetLocation(), isTest);
            }
        }

        // 2. The shared vocabularies: only assemblies that can see a step or Event Model attribute
        foreach (var assembly in StepCallCandidates.AssembliesThatCouldDeclareSteps(compilation))
        {
            ct.ThrowIfCancellationRequested();

            // Bobcat's own API (AnyHistory, bobcat#983) says how it reads for the review, but it is in every
            // project alike: not a vocabulary somebody chose, and it would open every listing
            if (assembly.Name == "Bobcat") continue;

            foreach (var method in methodsIn(assembly.GlobalNamespace))
            {
                // By name first, so that attributes are only decoded for a method that could be a helper
                if (!couldNameAHelper(method.Name)) continue;
                if (callableFrom(method, compilation)) add(method, fromProject: false, null, isTest: false);
            }
        }

        countUses(compilation, uses, bySymbol, ct);

        catalogue.Helpers = catalogue.Helpers
            .OrderBy(x => x.FromProject ? 0 : 1)
            .ThenBy(x => x.Class, StringComparer.Ordinal)
            .ThenBy(x => keywordOrder(x.Keyword))
            .ThenBy(x => x.Text, StringComparer.Ordinal)
            .ThenBy(x => x.Id, StringComparer.Ordinal)
            .ToList();

        return catalogue;
    }

    private static void countUses(
        Compilation compilation, List<SyntaxNode> uses, Dictionary<IMethodSymbol, Helper> bySymbol, CancellationToken ct)
    {
        if (bySymbol.Count == 0) return;

        var byName = bySymbol.Values.GroupBy(x => x.Method).ToDictionary(g => g.Key, g => g.ToList());
        var models = new Dictionary<SyntaxTree, SemanticModel>();

        foreach (var node in uses)
        {
            // A helper named in a string is reached by name at run time, the way TableRunner.Run
            // reaches a row method: never a call, always a use
            if (node is LiteralExpressionSyntax literal)
            {
                if (byName.TryGetValue(literal.Token.ValueText, out var named))
                    foreach (var helper in named) helper.References++;
                continue;
            }

            var name = (SimpleNameSyntax)node;
            if (!byName.ContainsKey(name.Identifier.ValueText)) continue;
            ct.ThrowIfCancellationRequested();

            if (!models.TryGetValue(node.SyntaxTree, out var model))
            {
                model = compilation.GetSemanticModel(node.SyntaxTree);
                models[node.SyntaxTree] = model;
            }

            StepCallCandidates.Binding(compilation);
            var info = model.GetSymbolInfo(name, ct);

            if (info.Symbol is IMethodSymbol called)
            {
                if (helperFor(called, bySymbol) is not { } helper) continue;
                if (isOwnBody(name, called, model, ct)) continue;

                helper.References++;
                if (!isCallee(name)) continue;

                helper.Calls++;
                if (name.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } enclosing && MarkerCommentSpecs.IsTestMethod(enclosing))
                    helper.SpecSites.Add(enclosing);
            }
            else
            {
                // A method group the compiler could not settle on one overload of — nameof(Helper),
                // mostly. Every overload it might mean is in use.
                foreach (var candidate in info.CandidateSymbols.OfType<IMethodSymbol>())
                {
                    if (helperFor(candidate, bySymbol) is { } helper) helper.References++;
                }
            }
        }
    }

    private static Helper? helperFor(IMethodSymbol called, Dictionary<IMethodSymbol, Helper> bySymbol)
        => Canonical(called) is { } canonical && bySymbol.TryGetValue(canonical, out var helper) ? helper : null;

    // A helper calling itself is not a use of it
    private static bool isOwnBody(SimpleNameSyntax name, IMethodSymbol called, SemanticModel model, CancellationToken ct)
    {
        if (name.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } enclosing) return false;
        if (enclosing.Identifier.ValueText != called.Name) return false;

        return model.GetDeclaredSymbol(enclosing, ct) is IMethodSymbol declared
               && SymbolEqualityComparer.Default.Equals(declared.OriginalDefinition, (called.ReducedFrom ?? called).OriginalDefinition);
    }

    private static bool isCallee(SimpleNameSyntax name)
    {
        SyntaxNode expression = name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding when binding.Name == name => binding,
            _ => name
        };

        return expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression;
    }

    /// <summary>
    /// The declaration a call to <paramref name="method"/> is a call to, for the catalogue: the first
    /// declaration in its override chain that is a helper, as an original definition. Null when none is.
    /// </summary>
    internal static IMethodSymbol? Canonical(IMethodSymbol method)
    {
        IMethodSymbol? found = null;
        for (var current = (method.ReducedFrom ?? method).OriginalDefinition; current is not null; current = current.OverriddenMethod?.OriginalDefinition)
        {
            if (qualifies(current)) found = current;
        }

        return found;
    }

    /// <summary>The id a call to <paramref name="method"/> has in the catalogue, or null when it is not a helper.</summary>
    internal static string? IdFor(IMethodSymbol method) => Canonical(method) is { } canonical ? IdOf(canonical) : null;

    private static readonly SymbolDisplayFormat idFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat signatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
                          | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
                              | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat typeFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
                              | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat shortTypeFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
                              | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>A helper's id: its full signature, <c>Shipping.OrderSteps.AnOrderFor(string, int)</c>.</summary>
    internal static string IdOf(IMethodSymbol definition) => definition.OriginalDefinition.ToDisplayString(idFormat);

    private static readonly string[] eventModelAttributes =
    [
        ProjectedRoles.RoleAttributeName, ProjectedRoles.TriggerAttributeName, ProjectedRoles.ActAttributeName,
        SpecificationBodies.OutcomeAttributeName
    ];

    // On the declaration itself: an override inherits its helper from the declaration that says so
    private static bool qualifies(IMethodSymbol definition)
    {
        if (definition.MethodKind != MethodKind.Ordinary) return false;
        if (StepAttributes.On(definition) != null) return true;

        foreach (var attribute in definition.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() is { } name && Array.IndexOf(eventModelAttributes, name) >= 0) return true;

            // bobcat#973: a vocabulary method that records its own sentence declares how it reads with [StepText]
            if (attribute.AttributeClass?.ToDisplayString() == StepAttributes.StepTextAttributeName) return true;
        }

        return VocabularyCalls.KeywordOf(definition.Name) != null && VocabularyCalls.IsOnVocabularyType(definition);
    }

    private static Helper describe(IMethodSymbol definition)
    {
        var step = StepAttributes.On(definition);

        var helper = new Helper
        {
            Id = IdOf(definition),
            Class = definition.ContainingType.ToDisplayString(typeFormat),
            Method = definition.Name,
            Signature = definition.ToDisplayString(signatureFormat),
            Returns = definition.ReturnsVoid ? null : definition.ReturnType.ToDisplayString(shortTypeFormat),
            Assembly = definition.ContainingAssembly?.Name ?? "",
            IsStatic = definition.IsStatic,
            TypeParameters = definition.TypeParameters.Select(x => x.Name).ToList()
        };

        foreach (var parameter in definition.Parameters)
        {
            helper.Parameters.Add(new Parameter
            {
                Name = parameter.Name,
                Type = parameter.Type.ToDisplayString(typeFormat),
                Modifier = parameter.IsParams ? "params" : parameter.RefKind switch
                {
                    RefKind.Ref => "ref",
                    RefKind.Out => "out",
                    RefKind.In => "in",
                    _ => null
                },
                Optional = parameter.HasExplicitDefaultValue
            });
        }

        foreach (var role in attributes(definition, ProjectedRoles.RoleAttributeName))
        {
            if (role.ConstructorArguments.Length < 2) continue;
            if (ProjectedRoles.EnumMemberName(role.ConstructorArguments[0]) is not { } name) continue;
            helper.Roles.Add((name, role.ConstructorArguments[1].Value as string ?? ""));
        }

        if (attributes(definition, ProjectedRoles.ActAttributeName).FirstOrDefault() is { } act)
        {
            helper.Act = act.ConstructorArguments.Length > 0 && ProjectedRoles.EnumMemberName(act.ConstructorArguments[0]) is { } kind
                ? kind
                : "Act";
        }

        if (attributes(definition, ProjectedRoles.TriggerAttributeName).FirstOrDefault() is { } trigger
            && trigger.ConstructorArguments.Length > 0
            && ProjectedRoles.EnumMemberName(trigger.ConstructorArguments[0]) is { } triggerKind)
        {
            var verb = trigger.NamedArguments.FirstOrDefault(x => x.Key == "HttpMethod").Value.Value as string;
            helper.Trigger = string.IsNullOrEmpty(verb) ? triggerKind : triggerKind + " " + verb;
        }

        if (attributes(definition, SpecificationBodies.OutcomeAttributeName).FirstOrDefault() is { } outcome
            && outcome.ConstructorArguments.Length > 0)
        {
            helper.Outcome = ProjectedRoles.EnumMemberName(outcome.ConstructorArguments[0]);
        }

        if (step != null)
        {
            // What the interceptor records: `Check` is Bobcat's name for a Then that asserts on a bool,
            // and a step attribute with no expression reads as the method's name
            helper.Kind = "step";
            helper.Keyword = step.Keyword == "Check" ? "Then" : step.Keyword;
            helper.Text = step.Expression.Length > 0 ? step.Expression : definition.Name;
        }
        else
        {
            // The keyword a preview shows for a call to it (bobcat#625); a helper named otherwise takes the
            // one its Event Model attributes imply, or none
            var named = VocabularyCalls.KeywordOf(definition.Name);
            helper.Kind = "vocabulary";
            helper.Keyword = named ?? impliedKeyword(helper);
            helper.Text = MarkerSpecNaming.PascalCaseToTitle(definition.Name.Substring(named?.Length ?? 0)).ToLowerInvariant();
        }

        return helper;
    }

    private static string impliedKeyword(Helper helper)
    {
        if (helper.Act != null || helper.Trigger != null || helper.Roles.Any(x => x.Role == "Command")) return "When";
        if (helper.Outcome != null || helper.Roles.Any(x => x.Role is "Event" or "ReadModel" or "Message")) return "Then";
        if (helper.Roles.Any(x => x.Role is "ArrangedEvent" or "ArrangedReadModel" or "Context")) return "Given";
        return "";
    }

    private static IEnumerable<AttributeData> attributes(IMethodSymbol definition, string fullName)
        => definition.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == fullName);

    // A runner's hook ([Before(Test)], [SetUp], [TestInitialize]) is called by the runner, and nothing here can
    // tell a hook from any other attribute that is not Bobcat's, so any of them keeps a helper out of BOBCAT046
    private static bool carriesAnotherLibrarysAttribute(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            if (StepAttributes.Recognize(attribute) != null) continue;

            var home = attribute.AttributeClass?.ContainingNamespace?.ToDisplayString() ?? "";
            if (home != "Bobcat" && !home.StartsWith("Bobcat.", StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static bool implementsAnInterfaceMember(IMethodSymbol method)
    {
        var type = method.ContainingType;
        if (type is null || type.AllInterfaces.Length == 0) return false;

        foreach (var contract in type.AllInterfaces)
        {
            foreach (var member in contract.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), method)) return true;
            }
        }

        return false;
    }

    private static IEnumerable<IMethodSymbol> methodsIn(INamespaceOrTypeSymbol container)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is IMethodSymbol method)
            {
                yield return method;
            }
            else if (member is INamespaceOrTypeSymbol nested)
            {
                foreach (var inner in methodsIn(nested)) yield return inner;
            }
        }
    }

    // A referenced helper the project could write a call to: public, protected (a spec derives from the
    // vocabulary's base class), or internal to an assembly that lets this one in
    private static bool callableFrom(IMethodSymbol method, Compilation compilation)
    {
        for (ISymbol? symbol = method; symbol is IMethodSymbol or INamedTypeSymbol; symbol = symbol.ContainingType)
        {
            switch (symbol.DeclaredAccessibility)
            {
                case Accessibility.Public:
                case Accessibility.Protected:
                case Accessibility.ProtectedOrInternal:
                    continue;
                case Accessibility.Internal:
                case Accessibility.ProtectedAndInternal:
                    if (symbol.ContainingAssembly?.GivesAccessTo(compilation.Assembly) == true) continue;
                    return false;
                default:
                    return false;
            }
        }

        return true;
    }

    private static int keywordOrder(string keyword) => keyword switch
    {
        "Given" => 0,
        "When" => 1,
        "Then" => 2,
        _ => 3
    };

    /// <summary>The catalogue as the JSON document <c>Bobcat.Runtime.SpecVocabulary</c> reads.</summary>
    public static string Json(Catalogue catalogue, string suite)
    {
        var sb = new StringBuilder();
        sb.Append("{\"suite\":").Append(json(suite)).Append(",\"helpers\":[");

        var first = true;
        foreach (var helper in catalogue.Helpers)
        {
            if (!first) sb.Append(',');
            first = false;

            sb.Append("{\"id\":").Append(json(helper.Id))
                .Append(",\"keyword\":").Append(json(helper.Keyword))
                .Append(",\"text\":").Append(json(helper.Text))
                .Append(",\"class\":").Append(json(helper.Class))
                .Append(",\"method\":").Append(json(helper.Method))
                .Append(",\"kind\":").Append(json(helper.Kind))
                .Append(",\"signature\":").Append(json(helper.Signature));

            if (helper.Returns != null) sb.Append(",\"returns\":").Append(json(helper.Returns));

            sb.Append(",\"parameters\":[");
            for (var i = 0; i < helper.Parameters.Count; i++)
            {
                var parameter = helper.Parameters[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"name\":").Append(json(parameter.Name)).Append(",\"type\":").Append(json(parameter.Type));
                if (parameter.Modifier != null) sb.Append(",\"modifier\":").Append(json(parameter.Modifier));
                if (parameter.Optional) sb.Append(",\"optional\":true");
                sb.Append('}');
            }

            sb.Append(']');

            if (helper.TypeParameters.Count > 0)
                sb.Append(",\"typeParameters\":[").Append(string.Join(",", helper.TypeParameters.Select(json))).Append(']');

            if (helper.Roles.Count > 0)
            {
                sb.Append(",\"roles\":[")
                    .Append(string.Join(",", helper.Roles.Select(x => "{\"role\":" + json(x.Role) + ",\"from\":" + json(x.From) + "}")))
                    .Append(']');
            }

            if (helper.Act != null) sb.Append(",\"act\":").Append(json(helper.Act));
            if (helper.Trigger != null) sb.Append(",\"trigger\":").Append(json(helper.Trigger));
            if (helper.Outcome != null) sb.Append(",\"outcome\":").Append(json(helper.Outcome));

            sb.Append(",\"source\":").Append(json(helper.FromProject ? "project" : "reference"))
                .Append(",\"assembly\":").Append(json(helper.Assembly));
            if (helper.IsStatic) sb.Append(",\"static\":true");

            sb.Append(",\"calls\":").Append(helper.Calls.ToString(CultureInfo.InvariantCulture))
                .Append(",\"specs\":").Append(helper.Specs.ToString(CultureInfo.InvariantCulture))
                .Append('}');
        }

        sb.Append("]}");
        return sb.ToString();
    }

    private static string json(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ' || c == (char)0x85 || c == (char)0x2028 || c == (char)0x2029) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// The registration that writes the catalogue when a listing asks for it. The document sits behind a
    /// lambda, so a process nobody asked never loads the string.
    /// </summary>
    public static string Emit(string document)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> bobcat#552: the step helpers this project can call, for `bobcat vocabulary`");
        sb.AppendLine("#nullable enable");
        sb.AppendLine($"namespace {StepInterceptors.Namespace}");
        sb.AppendLine("{");
        sb.AppendLine("    internal static class BobcatVocabularyRegistration");
        sb.AppendLine("    {");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Register()");
        sb.AppendLine("        {");
        sb.AppendLine("            global::Bobcat.Runtime.SpecVocabulary.WriteIfRequested(");
        sb.AppendLine("                typeof(BobcatVocabularyRegistration).Assembly,");
        sb.AppendLine($"                static () => {StepInterceptors.Quote(document)});");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
