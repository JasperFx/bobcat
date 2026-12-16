using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Bobcat.EventModel;

/// <summary>
/// bobcat#964. Rewrites generated code so that a type a nearer namespace would shadow is named <c>global::</c>-qualified.
/// The chapter <c>Checkout</c>'s definition, in <c>Shop.Checkout</c>, that says <c>.Against&lt;Cart&gt;()</c> while the
/// chapter <c>Cart</c> is the namespace <c>Shop.Cart</c> would otherwise bind <c>Cart</c> to that namespace (CS0118), and
/// so would a definition in <c>Shop</c> naming the command <c>AddItem</c> beside the chapter <c>AddItem</c>. Every other
/// name, and a file with none, is left exactly as it was written: code in the type's own namespace finds the type first.
/// </summary>
/// <remarks>
/// The same rule as Wolverine 7.2's writers (wolverine#6666, #6669), implemented here because Bobcat does not
/// reference Wolverine. <see cref="CSharpModelWriter"/> qualifies every file it writes, and <see cref="ImportMerge"/>
/// qualifies what it inserts into an existing definition.
/// </remarks>
internal sealed class ShadowedTypeNames
{
    private readonly IReadOnlyDictionary<string, string> _types;
    private readonly IReadOnlyList<string> _namespaces;

    /// <param name="types">The types the code may name, by simple name, with the namespace each is declared in.</param>
    /// <param name="namespaces">Every namespace the compilation has, as far as the writer knows them.</param>
    public ShadowedTypeNames(IReadOnlyDictionary<string, string> types, IEnumerable<string> namespaces)
    {
        _types = types;
        _namespaces = namespaces.Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// What an import qualifies by: every type <paramref name="layout"/> places, the strong-typed identifiers in
    /// <paramref name="rootNamespace"/>, and every namespace and top-level type <paramref name="files"/> declare.
    /// </summary>
    public static ShadowedTypeNames For(ModelLayout layout, string rootNamespace, IEnumerable<string> identities, IEnumerable<GeneratedFile> files)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        var namespaces = new List<string> { rootNamespace };
        namespaces.AddRange(layout.Namespaces);

        foreach (var type in layout.Types) types.TryAdd(type, layout.NamespaceOf(type));
        foreach (var identity in identities) types.TryAdd(identity, rootNamespace);

        foreach (var file in files)
        {
            var root = CSharpSyntaxTree.ParseText(file.Content, ImportMerge.Parse).GetCompilationUnitRoot();
            namespaces.AddRange(NamespacesIn(root));
            foreach (var type in ImportMerge.TopLevelTypes(root)) types.TryAdd(type.Identifier.ValueText, ImportMerge.NamespaceOf(type));
        }

        return new ShadowedTypeNames(types, namespaces);
    }

    /// <summary>
    /// What a re-import qualifies the statements it adds by: every type the project declares under one name only, and
    /// every namespace it declares, plus those of the fresh definition (<paramref name="generated"/>).
    /// </summary>
    public static ShadowedTypeNames For(SourceIndex index, CompilationUnitSyntax generated)
    {
        var types = index.Types
            .Select(x => (Name: x.Identifier.ValueText, Namespace: ImportMerge.NamespaceOf(x)))
            .Concat(ImportMerge.TopLevelTypes(generated).Select(x => (Name: x.Identifier.ValueText, Namespace: ImportMerge.NamespaceOf(x))))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => (x.Key, Namespaces: x.Select(t => t.Namespace).Distinct(StringComparer.Ordinal).ToList()))
            // A name declared in two namespaces is ambiguous to us as well: leave it as written
            .Where(x => x.Namespaces.Count == 1)
            .ToDictionary(x => x.Key, x => x.Namespaces[0], StringComparer.Ordinal);

        return new ShadowedTypeNames(types, index.Namespaces.Concat(NamespacesIn(generated)));
    }

    /// <summary>Every namespace a file declares, nested ones by their full name.</summary>
    internal static IEnumerable<string> NamespacesIn(SyntaxNode root)
        => root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Select(scopeOf);

    /// <summary><paramref name="code"/>, with every shadowed type name qualified; the same string when nothing is.</summary>
    public string Qualify(string code) => Qualify(code, null);

    /// <summary>
    /// <paramref name="code"/>, with every shadowed type name inside <paramref name="within"/> qualified (every one in the
    /// file when null); the same string when nothing is.
    /// </summary>
    public string Qualify(string code, IReadOnlyList<TextSpan>? within)
    {
        if (within is { Count: 0 }) return code;

        // Cheap first: a file that mentions no type a namespace could shadow is not parsed at all
        if (!_types.Keys.Any(x => code.Contains(x, StringComparison.Ordinal))) return code;

        var root = CSharpSyntaxTree.ParseText(code, ImportMerge.Parse).GetRoot();

        // A local, parameter or member that happens to have the type's name is never qualified
        var declared = root.DescendantNodes().SelectMany(declaredNames).ToHashSet(StringComparer.Ordinal);

        var shadowed = root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(x => within is null || within.Any(s => s.Contains(x.Span)))
            .Where(x => _types.ContainsKey(x.Identifier.ValueText) && !declared.Contains(x.Identifier.ValueText) && isTypeReference(x))
            .Where(x => isShadowed(x.Identifier.ValueText, scopeOf(x)))
            .ToList();
        if (shadowed.Count == 0) return code;

        return root.ReplaceNodes(shadowed, (original, _) =>
                SyntaxFactory.ParseName(GlobalName(original.Identifier.ValueText, _types[original.Identifier.ValueText]))
                    .WithTriviaFrom(original))
            .ToFullString();
    }

    /// <summary>
    /// Whether the bare name <paramref name="name"/>, written in code inside namespace <paramref name="scope"/>, would bind
    /// to a namespace rather than to a type: C# looks a simple name up in the enclosing namespaces, innermost first, before
    /// any using directive, and a namespace of that name inside one of them is found first (CS0118). That is any segment
    /// of <paramref name="scope"/> itself, or any of <paramref name="namespaces"/> directly inside an enclosing one.
    /// </summary>
    /// <param name="name">The type's simple name.</param>
    /// <param name="scope">The namespace the code is in; null or empty for the global namespace.</param>
    /// <param name="namespaces">The other namespaces the compilation has, as far as the writer knows them.</param>
    public static bool NamesANamespace(string name, string? scope, IEnumerable<string> namespaces)
    {
        if (string.IsNullOrEmpty(name)) return false;

        scope ??= "";
        var known = namespaces.Append(scope).Where(x => x.Length > 0).ToList();

        // A namespace exists when it, or one inside it, is known
        bool exists(string ns) => known.Any(x => x == ns || x.StartsWith(ns + ".", StringComparison.Ordinal));

        var enclosing = scope;
        while (true)
        {
            if (exists(enclosing.Length == 0 ? name : enclosing + "." + name)) return true;
            if (enclosing.Length == 0) return false;

            var dot = enclosing.LastIndexOf('.');
            enclosing = dot < 0 ? "" : enclosing[..dot];
        }
    }

    /// <summary><paramref name="name"/> in <paramref name="ns"/>, written so no namespace can shadow it: <c>global::Shop.Cart.Cart</c>.</summary>
    public static string GlobalName(string name, string? ns)
        => string.IsNullOrEmpty(ns) ? $"global::{name}" : $"global::{ns}.{name}";

    // Code in the namespace the type is declared in -- the chapter Cart's own definition, beside the aggregate Cart --
    // finds the type before any namespace further out; only a namespace found nearer than that shadows it
    private bool isShadowed(string name, string scope)
    {
        var declaredIn = _types[name];
        if (scope == declaredIn) return false;
        if (declaredIn.Length > 0 && !scope.StartsWith(declaredIn + ".", StringComparison.Ordinal))
        {
            return NamesANamespace(name, scope, _namespaces);
        }

        // The type's own namespace encloses the code: only a namespace inside it, nearer the code, can shadow the type
        var nearer = declaredIn.Length == 0 ? scope : scope[(declaredIn.Length + 1)..];
        return NamesANamespace(name, nearer,
            _namespaces.Where(x => declaredIn.Length == 0 || x.StartsWith(declaredIn + ".", StringComparison.Ordinal))
                .Select(x => declaredIn.Length == 0 ? x : x[(declaredIn.Length + 1)..]));
    }

    private static string scopeOf(SyntaxNode node)
        => string.Join(".", node.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(x => x.Name.ToString()));

    private static IEnumerable<string> declaredNames(SyntaxNode node) => node switch
    {
        VariableDeclaratorSyntax x => [x.Identifier.ValueText],
        ParameterSyntax x => [x.Identifier.ValueText],
        SingleVariableDesignationSyntax x => [x.Identifier.ValueText],
        PropertyDeclarationSyntax x => [x.Identifier.ValueText],
        MethodDeclarationSyntax x => [x.Identifier.ValueText],
        _ => []
    };

    // A name in a position where a type, or a type's static member, is named -- not the member side of a.b, an
    // argument or initializer name, a using, a namespace's own name, or anything already qualified
    private static bool isTypeReference(IdentifierNameSyntax name)
    {
        if (name.Ancestors().Any(x => x is UsingDirectiveSyntax)) return false;
        if (name.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any(x => x.Name.Span.Contains(name.Span))) return false;

        return name.Parent switch
        {
            QualifiedNameSyntax x => x.Left == name,
            AliasQualifiedNameSyntax => false,
            MemberAccessExpressionSyntax x => x.Expression == name,
            MemberBindingExpressionSyntax => false,
            NameEqualsSyntax or NameColonSyntax => false,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } x => x.Left != name,
            _ => true
        };
    }
}
