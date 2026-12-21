using System.Text.RegularExpressions;
using Bobcat.Resilience;

namespace Bobcat.Supervisor;

/// <summary>
/// Reads JUnit tags as the supervisor's traits (bobcat#982), so a JVM test opts into the same retry,
/// isolation and recycle policy as an xUnit test's <c>[Trait]</c>.
/// </summary>
/// <remarks>
/// <para>
/// JUnit tags are names with no value, and they may not contain whitespace, a comma or
/// <c>( ) &amp; | !</c>, so the value rides in the name:
/// </para>
/// <list type="table">
/// <item><term><c>@Tag("retry-2")</c> or <c>@Tag("retry=2")</c></term><description><c>Retry=2</c>: up to two attempts, the retry alone in a fresh JVM</description></item>
/// <item><term><c>@Tag("retry-warm")</c></term><description><c>RetryWarm=true</c>: retry in the same JVM</description></item>
/// <item><term><c>@Tag("isolated")</c></term><description><c>Isolated=true</c>: run alone in a JVM of its own</description></item>
/// <item><term><c>@Tag("recycle-on-retry=rabbit+kafka")</c></term><description><c>RecycleOnRetry=rabbit,kafka</c></description></item>
/// </list>
/// <para>
/// Names are read without regard to case. A tag on the class applies to every test in it, as JUnit
/// itself reports it. The run-wide ceiling stays the supervisor's: <c>RetryBudget</c> still caps
/// whatever a tag asks for, exactly as it caps a trait. Every tag also travels whole, comma-separated,
/// in the <see cref="TagsTrait"/> trait, so a <c>Supervisor.TestFilter</c> can select on any of them.
/// </para>
/// </remarks>
public static partial class JUnitPlatformTags
{
    /// <summary>The trait carrying every JUnit tag of a test, comma-separated.</summary>
    public const string TagsTrait = "Tags";

    [GeneratedRegex(@"^retry[-=](\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex retryTag();

    [GeneratedRegex(@"^recycle-on-retry=(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex recycleTag();

    /// <summary>The traits a test with these JUnit tags carries.</summary>
    public static IReadOnlyDictionary<string, string> TraitsFor(IEnumerable<string> tags)
    {
        var traits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var all = tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
        if (all.Count == 0) return traits;

        traits[TagsTrait] = string.Join(',', all);

        foreach (var tag in all)
        {
            if (retryTag().Match(tag) is { Success: true } retry)
            {
                traits[ResilienceTags.Retry] = retry.Groups[1].Value;
            }
            else if (tag.Equals("retry-warm", StringComparison.OrdinalIgnoreCase))
            {
                traits[ResilienceTags.RetryWarm] = "true";
            }
            else if (tag.Equals("isolated", StringComparison.OrdinalIgnoreCase))
            {
                traits[ResilienceTags.Isolated] = "true";
            }
            else if (recycleTag().Match(tag) is { Success: true } recycle)
            {
                traits[ResilienceTags.RecycleOnRetry] = recycle.Groups[1].Value.Replace('+', ',');
            }
        }

        return traits;
    }
}
