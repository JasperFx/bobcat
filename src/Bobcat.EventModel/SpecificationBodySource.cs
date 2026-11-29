using System.Text;
using Bobcat.EventModel.Emlang;
using Bobcat.EventModel.Scenarios;
using JasperFx.Events.EventModeling;

namespace Bobcat.EventModel;

/// <summary>
/// A <see cref="SpecificationBody"/> as the C# the import writes into a definition's
/// <c>.LinksToSpecification(identity, body)</c> (bobcat#862): built with JasperFx's factories, one member per line,
/// collection initializers for the lists and <c>new Dictionary&lt;string, string&gt; { ["Field"] = "value" }</c> for the
/// values, every empty member left out, so the generated definition reads as the example does.
/// </summary>
/// <remarks>
/// Strings are written with backticks for double quotes, as everything <see cref="CSharpModelWriter"/> hands its
/// <c>SourceWriter</c> is; a literal backtick in a value becomes a single quote (<see cref="CSharpModelWriter"/>'s rule).
/// Each line is relative to the <c>.LinksToSpecification</c> line: the writer's indentation puts the whole call under
/// its slice opener, and the continuation lines carry their own extra indentation.
/// </remarks>
internal static class SpecificationBodySource
{
    private const string Indent = "    ";

    /// <summary>
    /// The name a body gives a type the import stubbed: the board's label as the stub's identifier
    /// (<c>User Registered</c> → <c>UserRegistered</c>), or the label itself when it sanitizes to nothing.
    /// </summary>
    internal static string StubName(string label)
    {
        var name = CSharpModelWriter.Identifiers.Sanitize(EmlangImport.PascalName(label));
        return name.Length > 0 ? name : label;
    }

    /// <summary>The body for a bound scenario, named as the stubs beside it are; null when the scenario has no model or it says nothing.</summary>
    internal static SpecificationBody? For(CuratedScenario scenario)
    {
        if (scenario.Model is not { } model) return null;

        var body = SpecificationBodies.From(model, StubName);
        return body.IsEmpty && body.Status == SpecificationStatus.Normal && body.Rule is null && body.Note is null ? null : body;
    }

    /// <summary>Whether writing <paramref name="body"/> uses <c>Dictionary&lt;,&gt;</c>, so the file needs <c>using System.Collections.Generic;</c>.</summary>
    internal static bool NeedsCollections(SpecificationBody body)
        => body.GivenEvents.Any(x => x.Values.Count > 0 || x.Tags.Count > 0)
           || body.Context.Any(x => x.Values.Count > 0 || x.Rows is { Count: > 0 })
           || (body.Act is { } act && (act.Values.Count > 0 || act.RouteValues.Count > 0))
           || body.Outcomes.Any(x => x.Values.Count > 0 || x.Tags.Count > 0 || x.Rows.Count > 0);

    /// <summary>
    /// The <c>.LinksToSpecification(…)</c> call for <paramref name="identity"/> carrying <paramref name="body"/>, as
    /// lines joined with <c>\n</c>; the first line is the call's opening and the last its closing parenthesis.
    /// </summary>
    internal static string LinkCall(string identity, SpecificationBody body)
    {
        var lines = new List<string>
        {
            $".LinksToSpecification({quote(identity)}, new SpecificationBody",
            "{"
        };

        if (body.Status != SpecificationStatus.Normal) lines.Add($"{Indent}Status = SpecificationStatus.{body.Status},");
        if (body.Rule is { } rule) lines.Add($"{Indent}Rule = {quote(rule)},");
        if (body.Note is { } note) lines.Add($"{Indent}Note = {quote(note)},");
        if (body.GivenEvents.Count > 0) lines.AddRange(list("GivenEvents", body.GivenEvents.Select(given)));
        if (body.Context.Count > 0) lines.AddRange(list("Context", body.Context.Select(context)));
        if (body.Clock is { } clock) lines.Add($"{Indent}Clock = {quote(clock)},");
        if (body.Tenant is { } tenant) lines.Add($"{Indent}Tenant = {quote(tenant)},");
        if (body.Actor is { } actor) lines.Add($"{Indent}Actor = {quote(actor)},");
        if (body.Act is { } act) lines.Add($"{Indent}Act = {Act(act)},");
        if (body.Outcomes.Count > 0) lines.AddRange(list("Outcomes", body.Outcomes.Select(Outcome)));

        lines.Add("})");
        return string.Join("\n", lines);
    }

    // One element inline; several, one per line, so a reader sees the example's steps as a list
    private static IEnumerable<string> list(string member, IEnumerable<string> elements)
    {
        var items = elements.ToList();
        if (items.Count == 1)
        {
            yield return $"{Indent}{member} = [{items[0]}],";
            yield break;
        }

        yield return $"{Indent}{member} =";
        yield return $"{Indent}[";
        foreach (var item in items) yield return $"{Indent}{Indent}{item},";
        yield return $"{Indent}],";
    }

    private static string given(GivenEventDescriptor given)
    {
        var members = new List<string>();
        if (given.Values.Count > 0) members.Add($"Values = {dictionary(given.Values)}");
        if (given.Stream is { } stream) members.Add($"Stream = {quote(stream)}");
        if (given.Tags.Count > 0) members.Add($"Tags = {dictionary(given.Tags)}");
        return $"new GivenEventDescriptor({quote(given.Event)}){initializer(members)}";
    }

    private static string context(ContextReadModelDescriptor context)
    {
        var members = new List<string>();
        if (context.Values.Count > 0) members.Add($"Values = {dictionary(context.Values)}");
        if (context.Rows is { } rows) members.Add($"Rows = {rowList(rows)}");
        return $"new ContextReadModelDescriptor({quote(context.ReadModel)}){initializer(members)}";
    }

    /// <summary>The factory call for one act.</summary>
    internal static string Act(SpecificationActDescriptor act)
    {
        const string type = "SpecificationActDescriptor";
        switch (act.Kind)
        {
            case SpecificationActKind.MessageReceived:
            case SpecificationActKind.MessagePublished:
            case SpecificationActKind.ForeignEventReceived:
            case SpecificationActKind.ReadModelQueried:
                return $"{type}.{act.Kind}({arguments(quote(act.Subject ?? ""), act.Values.Count > 0 ? dictionary(act.Values) : null)})";

            case SpecificationActKind.HttpRequest:
            {
                var args = new List<string> { quote(act.Method ?? ""), quote(act.Route ?? "") };
                if (act.Subject is { } body) args.Add(quote(body));
                if (act.Values.Count > 0) args.Add($"values: {dictionary(act.Values)}");
                if (act.RouteValues.Count > 0) args.Add($"routeValues: {dictionary(act.RouteValues)}");
                return $"{type}.HttpRequest({string.Join(", ", args)})";
            }

            case SpecificationActKind.TimeAdvances:
                return $"{type}.TimeAdvances({quote(act.By ?? "")})";

            case SpecificationActKind.ScheduledMessagesExecute:
                return $"{type}.ScheduledMessagesExecute()";

            default:
                throw new NotSupportedException($"No factory is written for act kind {act.Kind}");
        }
    }

    /// <summary>The factory call for one outcome, with a <c>with</c> for the members the factory does not take.</summary>
    internal static string Outcome(SpecificationOutcomeDescriptor outcome)
    {
        const string type = "SpecificationOutcomeDescriptor";
        switch (outcome.Kind)
        {
            case SpecificationOutcomeKind.EventEmitted:
            {
                var members = new List<string>();
                if (outcome.Stream is { } stream) members.Add($"Stream = {quote(stream)}");
                if (outcome.Tags.Count > 0) members.Add($"Tags = {dictionary(outcome.Tags)}");
                if (outcome.IgnoredMembers.Count > 0) members.Add($"IgnoredMembers = {strings(outcome.IgnoredMembers)}");
                return $"{type}.EventEmitted({arguments(quote(outcome.Subject ?? ""), outcome.Values.Count > 0 ? dictionary(outcome.Values) : null)}){with(members)}";
            }

            case SpecificationOutcomeKind.ReadModel:
            {
                var args = new List<string>
                {
                    quote(outcome.Subject ?? ""),
                    $"SpecificationReadModelShape.{outcome.Shape ?? SpecificationReadModelShape.Single}",
                    $"SpecificationMatchMode.{outcome.Match ?? SpecificationMatchMode.Subset}"
                };
                if (outcome.Values.Count > 0) args.Add(dictionary(outcome.Values));

                var members = new List<string>();
                if (outcome.Rows.Count > 0) members.Add($"Rows = {rowList(outcome.Rows)}");
                if (outcome.Id is { } id) members.Add($"Id = {quote(id)}");
                return $"{type}.ReadModel({string.Join(", ", args)}){with(members)}";
            }

            case SpecificationOutcomeKind.Refusal:
            {
                var args = new List<string> { quote(outcome.Reason ?? "") };
                var kind = outcome.RefusalKind ?? SpecificationRefusalKind.Refused;
                if (kind != SpecificationRefusalKind.Refused || outcome.Mentioned.Count > 0) args.Add($"SpecificationRefusalKind.{kind}");
                if (outcome.Mentioned.Count > 0) args.Add(strings(outcome.Mentioned));
                return $"{type}.Refusal({string.Join(", ", args)})";
            }

            case SpecificationOutcomeKind.MessageCaused:
            {
                var args = new List<string> { quote(outcome.Subject ?? "") };
                if (outcome.Values.Count > 0) args.Add(dictionary(outcome.Values));
                if (outcome.Scheduled) args.Add("scheduled: true");
                return $"{type}.MessageCaused({string.Join(", ", args)})";
            }

            case SpecificationOutcomeKind.BoundaryExpectation:
            {
                var args = new List<string> { quote(outcome.Query ?? "") };
                if (outcome.Conflicting.Count > 0) args.Add(strings(outcome.Conflicting));
                if (outcome.NotConflicting.Count > 0) args.Add($"notConflicting: {strings(outcome.NotConflicting)}");
                return $"{type}.BoundaryExpectation({string.Join(", ", args)})";
            }

            case SpecificationOutcomeKind.NothingEmitted:
                return $"{type}.NothingEmitted()";

            default:
                throw new NotSupportedException($"No factory is written for outcome kind {outcome.Kind}");
        }
    }

    private static string arguments(string first, string? second) => second is null ? first : $"{first}, {second}";

    private static string initializer(List<string> members) => members.Count == 0 ? "" : $" {{ {string.Join(", ", members)} }}";

    private static string with(List<string> members) => members.Count == 0 ? "" : $" with {{ {string.Join(", ", members)} }}";

    private static string dictionary(IReadOnlyDictionary<string, string> values)
        => "new Dictionary<string, string> { " + string.Join(", ", values.Select(x => $"[{quote(x.Key)}] = {quote(x.Value)}")) + " }";

    private static string rowList(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
        => "[" + string.Join(", ", rows.Select(dictionary)) + "]";

    private static string strings(IReadOnlyList<string> values) => "[" + string.Join(", ", values.Select(quote)) + "]";

    // The SourceWriter turns backticks into double quotes; CSharpModelWriter's escape keeps a value on one line
    private static string quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('`');
        sb.Append(value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "'").Replace("\r", "").Replace("\n", " "));
        sb.Append('`');
        return sb.ToString();
    }
}
