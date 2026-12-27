namespace Bobcat.Review;

/// <summary>
/// bobcat#987: the specifications of a feature that start from the same Given, with that Given stated once
/// and each specification's own steps under it. A way to read them and nothing else: every branch is still a
/// test of its own, with its own identity, that arranges for itself when it runs.
/// </summary>
public sealed class SpecReviewTree
{
    /// <summary>The Given steps every branch below starts with. Empty when nothing is shared.</summary>
    public IReadOnlyList<SpecReviewStep> Shared { get; private init; } = [];

    /// <summary>The branches, in the order the specifications were given.</summary>
    public IReadOnlyList<SpecReviewTree> Branches { get; private init; } = [];

    /// <summary>The specification this is, when it is one rather than a place where several branch.</summary>
    public SpecReviewSpec? Spec { get; private init; }

    /// <summary>What <see cref="Spec"/> goes on to do after the steps shared above it.</summary>
    public IReadOnlyList<SpecReviewStep> Steps { get; private init; } = [];

    /// <summary>
    /// <paramref name="specs"/> as trees. One that shares its first Given with no other is a tree of its own,
    /// in the place it had; a group takes the place of its first member.
    /// </summary>
    public static IReadOnlyList<SpecReviewTree> Of(IEnumerable<SpecReviewSpec> specs)
        => branch(specs.Select(spec => new Candidate(spec, blocksOf(spec.Steps))).ToList(), 0);

    private sealed record Candidate(SpecReviewSpec Spec, List<List<SpecReviewStep>> Blocks)
    {
        public string? GivenAt(int depth) => depth < Blocks.Count ? keyOf(Blocks[depth]) : null;

        public SpecReviewTree From(int depth)
            => new() { Spec = Spec, Steps = Blocks.Skip(depth).SelectMany(x => x).ToList() };
    }

    private static List<SpecReviewTree> branch(IReadOnlyList<Candidate> candidates, int depth)
    {
        // A candidate with nothing to share is a group of its own, so it keeps its place among the others
        var groups = candidates.GroupBy(x => x.GivenAt(depth) ?? "\0" + x.Spec.Id + "\0" + x.Spec.Line);

        return groups.Select(group =>
        {
            var members = group.ToList();
            if (members.Count == 1) return members[0].From(depth);

            var end = depth;
            while (members[0].GivenAt(end) is { } key && members.All(x => x.GivenAt(end) == key)) end++;

            // Two of one identity (a duplicate, BOBCAT036) can share a key and still have no Given in common
            if (end == depth) return new SpecReviewTree { Branches = members.Select(x => x.From(depth)).ToList() };

            return new SpecReviewTree
            {
                Shared = members[0].Blocks.Skip(depth).Take(end - depth).SelectMany(x => x).ToList(),
                Branches = branch(members, end)
            };
        }).ToList();
    }

    // A step and the deeper ones under it are shared together or not at all
    private static List<List<SpecReviewStep>> blocksOf(IEnumerable<SpecReviewStep> steps)
    {
        var blocks = new List<List<SpecReviewStep>>();
        foreach (var step in steps)
        {
            if (blocks.Count == 0 || step.Depth <= blocks[^1][0].Depth) blocks.Add([]);
            blocks[^1].Add(step);
        }

        return blocks;
    }

    /// <summary>
    /// What makes two Givens the same: every word and value in them, and every argument the words leave out.
    /// Null for a step that isn't a Given, and for one holding an expression the generator couldn't read,
    /// because two tests may spell it alike and mean different values.
    /// </summary>
    private static string? keyOf(List<SpecReviewStep> block)
    {
        if (block[0].Kind != "Given" || !block.All(isReadable)) return null;

        return string.Join("\u001e", block.Select(step => string.Join("\u001f",
            new[] { (step.Depth - block[0].Depth).ToString(), step.Kind, step.Text, step.Table, step.Grid is null ? "" : SpecReviews.ToJson(step.Grid) }
                .Concat((step.Unstated ?? []).Select(x => x.Name + "\u001d" + x.Value)))));
    }

    private static bool isReadable(SpecReviewStep step)
        => step.Unreadable.Count == 0 && (step.Unstated ?? []).All(x => x.Value is not null);
}
