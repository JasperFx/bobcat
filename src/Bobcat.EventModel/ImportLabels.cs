using Bobcat.EventModel.Emlang;
using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.EventModel;

/// <summary>
/// bobcat#935: what the code already calls the things a board names, so an import of a board drawn in the domain's
/// language lands on the code's existing types instead of inventing new ones from the card titles. The labels are
/// the <c>[EventModelLabel]</c> attributes of the types, members, positional record parameters and enum members the
/// import's output directory already declares (read from source with Roslyn, through <see cref="SourceIndex"/>), and
/// the labels of an assembled model where the caller has one (<see cref="With(EventModelDescriptor)"/>).
/// </summary>
/// <remarks>
/// <para>
/// Every reader asks this before it infers a name with <see cref="EmlangImport.PascalName"/> or
/// <see cref="CSharpModelWriter.Identifiers.Sanitize"/>: <see cref="EmlangImport"/> for an emlang board and an
/// eventmodelers.ai export (<see cref="EventModelersJsonReader"/> reads both to the same <see cref="EmlangBoard"/>),
/// <see cref="Dcb.DcbPlaygroundReader"/> and <see cref="Esdm.EsdmReader"/>. The matching is JasperFx's
/// <see cref="EventModelLabelLookup"/>; the outcomes it calls out (<see cref="EventModelTitleCallouts"/>) become
/// <see cref="ImportCallout"/>s under the same codes.
/// </para>
/// <para>
/// <b>Without labels nothing changes.</b> When nothing the lookup knows carries a label, <see cref="HasLabels"/> is
/// false and every reader skips the lookup altogether, so an import into code without labels reads and writes
/// exactly what it did before.
/// </para>
/// </remarks>
public sealed class ImportLabels
{
    // (type, member) -> the simple name of the member's declared type, so a board value can be read as an enum member
    private readonly Dictionary<(string Type, string Member), string> _memberTypes = new();

    /// <summary>No labels: every reader infers names as it always has.</summary>
    public static ImportLabels None => new();

    /// <summary>The lookup the titles are resolved against.</summary>
    public EventModelLabelLookup Lookup { get; } = new();

    /// <summary>Whether anything the import knows carries a label. When false, no title is resolved and nothing is called out.</summary>
    public bool HasLabels => Lookup.HasLabels;

    /// <summary>The labels of the C# under <paramref name="directory"/> (<c>bin</c>, <c>obj</c> and dot-folders skipped).</summary>
    public static ImportLabels Scan(string directory) => From(SourceIndex.Scan(directory));

    /// <summary>The labels of every type an index holds, read from source.</summary>
    public static ImportLabels From(SourceIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        var labels = new ImportLabels();
        foreach (var type in index.Types) labels.addDeclaration(type);
        return labels;
    }

    /// <summary>The labels of C# source text, as <see cref="From(SourceIndex)"/> reads a file.</summary>
    public static ImportLabels FromSource(string csharp)
    {
        var labels = new ImportLabels();
        var root = CSharpSyntaxTree.ParseText(csharp, ImportMerge.Parse).GetCompilationUnitRoot();
        foreach (var type in ImportMerge.TopLevelTypes(root)) labels.addDeclaration(type);
        return labels;
    }

    /// <summary>The labels of an assembled model: every type it stores, the fields of its shapes and their enums' members.</summary>
    public static ImportLabels From(EventModelDescriptor model) => new ImportLabels().With(model);

    /// <summary>Add the labels of an assembled model, where the caller has one, to what the source gave.</summary>
    public ImportLabels With(EventModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Lookup.Add(model);
        foreach (var shape in model.Shapes)
        {
            foreach (var field in shape.Fields) _memberTypes.TryAdd((shape.Type.Name, field.Name), field.Type.Name);
        }

        return this;
    }

    // ---- resolving ----------------------------------------------------------------------------------

    /// <summary>
    /// The code type a card titled <paramref name="title"/> stands for, or null when the import infers the name as
    /// before. A title the lookup calls out (no label matches it, or several do) is added to <paramref name="callouts"/>
    /// once, naming the type <paramref name="infer"/> makes of it.
    /// </summary>
    public string? Type(string title, Func<string, string> infer, ICollection<ImportCallout> callouts)
    {
        if (!HasLabels || string.IsNullOrWhiteSpace(title)) return null;

        var match = Lookup.ResolveType(title);
        if (match.CalloutCode is { } code) add(callouts, new ImportCallout("", code, [], match.Callout!, null) { Type = infer(title) });
        return match.Type?.Name;
    }

    /// <summary>
    /// The member of <paramref name="type"/> a field titled <paramref name="title"/> stands for, or null when the import
    /// infers the name as before. Only a type the code declares has members to resolve against.
    /// </summary>
    public string? Field(string type, string title, Func<string, string> infer, ICollection<ImportCallout> callouts)
    {
        if (!HasLabels || string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(title)) return null;

        var match = Lookup.ResolveField(type, title);
        if (match.CalloutCode is { } code)
        {
            add(callouts, new ImportCallout("", code, [], match.Callout!, null) { Type = type, Field = infer(title) });
        }

        return match.Member;
    }

    /// <summary>
    /// The enum member a value written on the board for <paramref name="type"/>.<paramref name="member"/> stands for,
    /// or null when the member is no enum the code labels, or the value is no member of it. A comma-separated value
    /// (a <c>[Flags]</c> combination) is resolved one part at a time, and only when every part resolves.
    /// </summary>
    public string? Value(string type, string member, string value, ICollection<ImportCallout> callouts)
    {
        if (!HasLabels || string.IsNullOrWhiteSpace(value)) return null;
        if (!_memberTypes.TryGetValue((type, member), out var enumType)) return null;

        var match = Lookup.ResolveMember(enumType, value);
        if (match.IsResolved) return match.Member;

        if (value.Contains(','))
        {
            var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(x => Lookup.ResolveMember(enumType, x))
                .ToList();
            if (parts.Count > 0 && parts.All(x => x.IsResolved)) return string.Join(", ", parts.Select(x => x.Member));
        }

        if (match.CalloutCode is { } code)
        {
            add(callouts, new ImportCallout("", code, [], match.Callout!, null) { Type = enumType, Field = value });
        }

        return null;
    }

    /// <summary>The report line a title callout reads as.</summary>
    public static string ReportLine(ImportCallout callout) => $"⚠ [{callout.Code}] {callout.Message}";

    /// <summary>Whether <paramref name="code"/> is one of the codes a title resolution calls out.</summary>
    public static bool IsTitleCallout(string code) => code is EventModelTitleCallouts.NoLabel or EventModelTitleCallouts.Ambiguous;

    private static void add(ICollection<ImportCallout> callouts, ImportCallout callout)
    {
        if (callouts.Any(x => x.Code == callout.Code && x.Type == callout.Type && x.Field == callout.Field && x.Message == callout.Message)) return;
        callouts.Add(callout);
    }

    // ---- reading source ------------------------------------------------------------------------------

    private void addDeclaration(BaseTypeDeclarationSyntax declaration)
    {
        var name = declaration.Identifier.ValueText;
        if (name.Length == 0) return;

        var fullName = fullNameOf(declaration);
        var label = labelOf(declaration.AttributeLists);

        switch (declaration)
        {
            case EnumDeclarationSyntax @enum:
                // An enum is a field's type, not a card, unless it carries a label of its own
                if (label is not null) Lookup.AddType(name, label, fullName);
                foreach (var member in @enum.Members)
                {
                    Lookup.AddMember(name, member.Identifier.ValueText, labelOf(member.AttributeLists));
                }

                break;

            case TypeDeclarationSyntax type:
                Lookup.AddType(name, label, fullName);

                // A positional record's parameters are its properties; a label on one counts for the property
                if (type is RecordDeclarationSyntax { ParameterList: { } parameters })
                {
                    foreach (var parameter in parameters.Parameters)
                    {
                        addMember(name, parameter.Identifier.ValueText, labelOf(parameter.AttributeLists), parameter.Type);
                    }
                }

                foreach (var member in type.Members)
                {
                    switch (member)
                    {
                        case PropertyDeclarationSyntax property when isInstanceMember(property.Modifiers):
                            addMember(name, property.Identifier.ValueText, labelOf(property.AttributeLists), property.Type);
                            break;

                        case FieldDeclarationSyntax field when isInstanceMember(field.Modifiers):
                            foreach (var variable in field.Declaration.Variables)
                            {
                                addMember(name, variable.Identifier.ValueText, labelOf(field.AttributeLists), field.Declaration.Type);
                            }

                            break;

                        case BaseTypeDeclarationSyntax nested:
                            addDeclaration(nested);
                            break;
                    }
                }

                break;
        }
    }

    private void addMember(string type, string member, string? label, TypeSyntax? memberType)
    {
        if (member.Length == 0) return;

        // A member declared twice (a positional parameter and a property of its name) keeps both labels' say
        Lookup.AddField(type, member, label);
        if (simpleName(memberType) is { } typeName) _memberTypes.TryAdd((type, member), typeName);
    }

    private static bool isInstanceMember(SyntaxTokenList modifiers)
        => modifiers.Any(SyntaxKind.PublicKeyword) && !modifiers.Any(SyntaxKind.StaticKeyword) && !modifiers.Any(SyntaxKind.ConstKeyword);

    /// <summary>
    /// The label an attribute list gives: any attribute named <c>EventModelLabel</c>, taking its constructor argument
    /// named <c>label</c>, else its <c>Label</c> property, else its single string argument. Blank text is no label.
    /// </summary>
    private static string? labelOf(SyntaxList<AttributeListSyntax> lists)
    {
        foreach (var attribute in lists.SelectMany(x => x.Attributes))
        {
            var attributeName = attribute.Name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => "",
            };
            if (attributeName is not ("EventModelLabel" or "EventModelLabelAttribute")) continue;

            var arguments = attribute.ArgumentList?.Arguments ?? default;
            var chosen = arguments.FirstOrDefault(x => x.NameColon?.Name.Identifier.ValueText == "label")
                         ?? arguments.FirstOrDefault(x => x.NameEquals?.Name.Identifier.ValueText == "Label");

            if (chosen is null)
            {
                var strings = arguments.Where(x => x.NameColon is null && x.NameEquals is null && literal(x) is not null).ToList();
                if (strings.Count == 1) chosen = strings[0];
            }

            if (chosen is not null && literal(chosen) is { } text && !string.IsNullOrWhiteSpace(text)) return text.Trim();
        }

        return null;
    }

    private static string? literal(AttributeArgumentSyntax argument)
        => argument.Expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
            ? literal.Token.ValueText
            : null;

    /// <summary>The simple name of a member's type: <c>Status</c> for <c>Status?</c>, <c>Domain.Status</c>, <c>Status[]</c> or <c>List&lt;Status&gt;</c>.</summary>
    private static string? simpleName(TypeSyntax? type) => type switch
    {
        NullableTypeSyntax nullable => simpleName(nullable.ElementType),
        ArrayTypeSyntax array => simpleName(array.ElementType),
        QualifiedNameSyntax qualified => simpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => simpleName(alias.Name),
        GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic => simpleName(generic.TypeArgumentList.Arguments[0]),
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        _ => null,
    };

    private static string fullNameOf(BaseTypeDeclarationSyntax declaration)
    {
        var parts = new List<string> { declaration.Identifier.ValueText };
        foreach (var ancestor in declaration.Ancestors())
        {
            switch (ancestor)
            {
                case BaseTypeDeclarationSyntax outer:
                    parts.Insert(0, outer.Identifier.ValueText);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    parts.Insert(0, ns.Name.ToString());
                    break;
            }
        }

        return string.Join('.', parts);
    }
}
