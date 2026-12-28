using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#992: Shouldly's <c>x.ShouldSatisfyAllConditions(...)</c>, projected as the step "x satisfies all of" with
/// one sub-step per condition, each titled as a projected assertion of its own would be.
/// </summary>
/// <remarks>
/// <para>
/// A condition written <c>() =&gt; order.Total.ShouldBe(30m)</c> reads "order.Total should be 30m", the sentence the
/// same call gets as a statement. In the <c>Action&lt;T&gt;</c> overload, <c>o =&gt; o.Total.ShouldBe(30m)</c>, the
/// lambda's parameter is the receiver, so the sentence is written with the receiver's name: "order.Total should be
/// 30m". A condition that is not one Shouldly call reads as its source on one line.
/// </para>
/// <para>
/// <b>Only conditions written out at the call.</b> An array handed over whole (<c>ShouldSatisfyAllConditions(checks)</c>)
/// has no texts to read, so the call stays the one plain projected step it was before.
/// </para>
/// </remarks>
internal static class SatisfyAllConditions
{
    internal const string MethodName = "ShouldSatisfyAllConditions";

    /// <summary>The sub-step texts, one per condition, or null when this is not such a call or they can't be read.</summary>
    public static List<string>? Read(IMethodSymbol method, InvocationExpressionSyntax invocation, string subject,
        SemanticModel model, CancellationToken ct)
    {
        if (method.Name != MethodName) return null;

        var definition = method.ReducedFrom ?? method;
        if (definition.Parameters.Length == 0 || !definition.Parameters[definition.Parameters.Length - 1].IsParams) return null;

        // The reduced method's parameters line up with the written arguments, the receiver excluded
        var parameters = method.Parameters;
        var conditions = new List<ExpressionSyntax>();
        var written = invocation.ArgumentList.Arguments;
        for (var i = 0; i < written.Count; i++)
        {
            var argument = written[i];
            var parameter = argument.NameColon is { } named
                ? parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.ValueText)
                : i < parameters.Length ? parameters[i] : parameters.LastOrDefault();
            if (parameter is null) return null;
            if (parameter.Name is "customMessage" or "customMessageFunc") continue;
            if (!parameter.IsParams) return null;

            // The array itself, not its elements
            if (model.GetTypeInfo(argument.Expression, ct).Type is IArrayTypeSymbol) return null;
            conditions.Add(argument.Expression);
        }

        if (conditions.Count == 0) return null;

        return conditions.Select(x => textOf(x, subject, model, ct)).ToList();
    }

    /// <summary>Whether the call is written inside a condition of a <c>ShouldSatisfyAllConditions</c> call.</summary>
    public static bool IsInsideCondition(InvocationExpressionSyntax invocation)
    {
        foreach (var ancestor in invocation.Ancestors())
        {
            if (ancestor is MemberDeclarationSyntax) return false;
            if (ancestor is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax outer }
                && outer.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: MethodName })
            {
                return true;
            }
        }

        return false;
    }

    private static string textOf(ExpressionSyntax condition, string subject, SemanticModel model, CancellationToken ct)
    {
        var (parameter, body) = condition switch
        {
            SimpleLambdaExpressionSyntax simple => (simple.Parameter.Identifier.ValueText, (CSharpSyntaxNode)simple.Body),
            ParenthesizedLambdaExpressionSyntax parenthesized => (
                parenthesized.ParameterList.Parameters.FirstOrDefault()?.Identifier.ValueText,
                (CSharpSyntaxNode)parenthesized.Body),
            _ => (null, (CSharpSyntaxNode)condition)
        };

        // { x.ShouldBe(1); } reads as the one statement it holds
        if (body is BlockSyntax { Statements.Count: 1 } block && block.Statements[0] is ExpressionStatementSyntax only)
            body = only.Expression;

        var text = body is InvocationExpressionSyntax call
                   && model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol assertion
                   && ProjectedAssertions.DialectFor(assertion) is { } dialect
            ? dialect.Sentence(assertion, call, model)
            : ArgumentText.OneLine(body);

        return parameter is null ? text : withSubject(text, parameter, subject);
    }

    // o.Total should be 30m → order.Total should be 30m, for a condition handed the receiver
    private static string withSubject(string text, string parameter, string subject)
    {
        if (text == parameter) return subject;
        if (text.Length > parameter.Length && text.StartsWith(parameter) && text[parameter.Length] is '.' or ' ' or '?' or '[')
            return subject + text.Substring(parameter.Length);

        return text;
    }
}
