using System.Reflection;

namespace Bobcat.Monitoring;

/// <summary>
/// Publishes a spec assembly's half of the Event Model to the console the run is already
/// attached to — issue #294, the missing producer behind CritterWatch#1212.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> The two halves of an Event Model are compiled into different
/// assemblies: Wolverine's <c>event-model</c> export runs against the HOST and carries slices
/// with no <c>Specifications</c>, while the generator's <c>BobcatEventModelSource</c> carries
/// the <c>Specifications</c> — the spec identities a run outcome joins onto — and is invisible
/// to the host, because the reference points the other way. Issue #268 taught the console to
/// merge per source so the two can coexist, but <em>nothing published the spec half</em>: on a
/// real application the merged model existed only if a human pushed it by hand, and a consumer
/// like CritterWatch saw every slice as "no specification bound". The runner is the one process
/// that holds the generated source and already talks to the console, so it is the one that
/// should push.
/// </para>
/// <para>
/// <b>Who calls it now.</b> The Gherkin runner did, from the moment it attached to a console, once
/// per run. That lane is gone (bobcat#471), and since bobcat#488 the projected lane's run bracket
/// does the same thing from <see cref="MarkerStepRun"/>: once per bracket, which is once per
/// <c>dotnet test</c> process, or once per run request in a warm xUnit host.
/// </para>
/// <para>
/// <b>The same invariant <see cref="MonitorPublisher"/> lives under: a test run is never slowed
/// or failed by the monitor.</b> Nothing here runs unless a console already answered
/// <c>/api/ping</c>; the whole exchange is bounded by <see cref="Ceiling"/> and abandoned when it
/// expires; every failure — transport, timeout, a refusing console, a spec assembly whose
/// generated source will not load — is swallowed. The only thing that ever reaches the run is a
/// line of text, and only for the one case a human has to act on (see the model-name rule below).
/// </para>
/// <para>
/// <b>The source name is the spec assembly's, sanitized.</b> A re-run must REPLACE its own
/// contribution rather than accumulate, which is exactly what #268's per-source wire gives for a
/// stable name. It cannot be the assembly name verbatim: the console turns a source into the file
/// name <c>event-model.{source}.json</c> and refuses any source containing '.', so
/// <c>BankAccountES.Tests</c> would come back as a 400 every single run. Dots (and anything else
/// a file name will not take) become '-'.
/// </para>
/// <para>
/// <b>The model-name rule, and why a mismatch refuses to publish.</b> <c>GET /api/event-model</c>
/// merges only the sources carrying the CURRENT model name, and the current name is whatever was
/// pushed last. So a spec assembly pushing <c>BankAccountES.Tests</c> at a console already
/// serving <c>BankAccountES</c> would not join the host's half — it would HIDE it, and silently,
/// trading one broken picture for another. Issue #294 names this as the thing nothing checks;
/// this checks it. When the console already serves a differently-named model we publish nothing
/// and say why, because the fix belongs to the author, not to us: one line in the spec assembly
/// (<c>[assembly: EventModelName("…")]</c>, issue #172) when the halves are one application, or
/// pointing the run at its own console when the one answering serves another (bobcat#621).
/// </para>
/// <para>
/// <b>Narrowed for a console that lists its models (bobcat#799).</b> Such a console keeps every model
/// reachable by name, so publishing a half of another model hides nothing; it is withheld there only
/// when its name looks like a misspelling of the current one. See <see cref="Withholds"/>.
/// </para>
/// <para>
/// <b>It never touches a descriptor (bobcat#744).</b> Core references no JasperFx, so the spec assembly
/// serializes its own half: the generator emits a <see cref="SpecEventModels.Register"/> call whose JSON
/// producer describes the generated source, stamps its provenance and serializes it with the web defaults
/// and PascalCase enum names. This class decides only whether, and under which source name, to send it.
/// </para>
/// <para>
/// <b>What is deliberately NOT here: the host half.</b> A runner cannot export the host's chains
/// without referencing Wolverine, which Bobcat's core will not do, and the host half already has
/// a producer — <c>event-model --url</c>, wrapped by <c>bobcat watch-event-model</c>. This closes
/// the half that had none.
/// </para>
/// </remarks>
internal static class SpecEventModelPublisher
{
    /// <summary>The route both halves of the Event Model wire are published on (issue #268).</summary>
    internal const string Route = "/api/event-model";

    /// <summary>The console's listing of every model it holds (bobcat#799).</summary>
    internal const string ListingRoute = "/api/event-models";

    /// <summary>
    /// The hard ceiling on the whole exchange — one GET plus one PUT per spec assembly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only ever spent when a console answered the ping a moment earlier — which is to say only when
    /// someone is watching one, which is exactly when they want the model to be there.
    /// </para>
    /// <para>
    /// <b>Ten seconds, not two (bobcat#949).</b> It was two while the exchange held up the run's first
    /// scenario, and the half was serialized inside it. On a starved CI runner the serialization (a
    /// cold JIT of the generated source and System.Text.Json, about 100ms on an idle laptop) and two
    /// round trips to a console that was itself in a busy process overran it, and the half was dropped
    /// from a run that had attached: <c>a_one_shot_run_sends_its_half_exactly_once</c> saw ingest
    /// batches and no push. The run bracket now runs the exchange beside the scenarios and waits for
    /// it only at the close (<see cref="MarkerStepRun"/>), and the halves are serialized before the
    /// clock starts, so the ceiling bounds only a console that has wedged since the ping.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Publish the Event Model half of every spec assembly contributing to this run. Returns the
    /// source names actually published, which is what the tests assert on; callers ignore it.
    /// </summary>
    /// <param name="publisher">A publisher whose console has already answered the ping.</param>
    /// <param name="assemblies">
    /// The assemblies the run's features were compiled into. The descriptor is a compile-time
    /// fact about the WHOLE assembly, so a filtered run still publishes the whole half — a
    /// <c>--tag</c> narrows what executes, never what the model declares.
    /// </param>
    /// <param name="notify">
    /// Where the one actionable message goes; null to say nothing. The projected run bracket sends
    /// it to standard error, since the test platform owns standard output.
    /// </param>
    internal static Task<IReadOnlyList<string>> PublishAll(
        MonitorPublisher publisher, IEnumerable<Assembly> assemblies, Action<string>? notify = null)
        => PublishAll(publisher, Discover(assemblies), notify);

    /// <summary>
    /// The same publish to every monitor target the run is attached to (bobcat#530). Returns the
    /// source names published to at least one target, deduplicated.
    /// </summary>
    /// <remarks>
    /// <b>Per target, deliberately, and not a broadcast of one answer.</b> The model-name rule is a
    /// question about a particular console — <c>GET /api/event-model</c> merges only the sources
    /// naming the name <i>that</i> console currently serves — so each target is asked its own
    /// question and gets its own decision. A console serving the right model still receives the half
    /// when a second console is serving another one, and the notice names which console refused it.
    /// The invariant is unchanged and now holds per target: nothing here can slow or fail a run, and
    /// a target that has gone away is a dropped push.
    /// </remarks>
    internal static async Task<IReadOnlyList<string>> PublishAll(
        MonitorTargets targets, IReadOnlyList<Half> halves, Action<string>? notify = null)
    {
        // Serialized once, whichever console it is sent to, and before any ceiling starts (bobcat#949).
        halves = Serialized(halves);
        if (halves.Count == 0) return [];

        // One checkout, read once, whichever console it is sent to (bobcat#532).
        var provenance = CheckoutProvenance.Discover(Directory.GetCurrentDirectory());

        // Concurrently, so the whole exchange stays inside ONE Ceiling however many targets there
        // are: sequentially, two wedged consoles would have cost a run two of them. Each target
        // collects its own notices and they are replayed below, which keeps `notify` a
        // single-threaded callback — it is a caller's delegate writing to standard error.
        var runs = targets.Publishers
            .Select(async publisher =>
            {
                var notices = new List<string>();
                var published = await PublishAll(publisher, halves, notices.Add, provenance);
                return (published, notices);
            })
            .ToArray();

        var results = await Task.WhenAll(runs);

        var sources = new List<string>();

        foreach (var (published, notices) in results)
        {
            foreach (var source in published)
            {
                if (!sources.Contains(source)) sources.Add(source);
            }

            foreach (var notice in notices) notify?.Invoke(notice);
        }

        return sources;
    }

    /// <summary>
    /// The same publish over halves already discovered — the seam the policy tests drive, so the
    /// model-name rule and the rejection path can be exercised without a spec assembly whose
    /// generated source happens to say the right thing.
    /// </summary>
    /// <param name="provenance">
    /// Where the halves were produced (bobcat#532). Null reads the working directory's checkout,
    /// which is the same checkout the run reports as its repository.
    /// </param>
    internal static async Task<IReadOnlyList<string>> PublishAll(
        MonitorPublisher publisher, IReadOnlyList<Half> halves, Action<string>? notify = null,
        CheckoutProvenance? provenance = null)
    {
        // Local work is done before the clock starts: the ceiling is for a console that has wedged
        // since the ping, and a cold serialization on a starved machine is not one (bobcat#949).
        halves = Serialized(halves);
        if (halves.Count == 0) return [];

        provenance ??= CheckoutProvenance.Discover(Directory.GetCurrentDirectory());

        var published = new List<string>();

        using var cts = new CancellationTokenSource(Ceiling);

        // Read the console's current model name ONCE. Every half in this run is asked the same
        // question, and asking per assembly would also read back a name our own first push had
        // just set.
        var current = await publisher.CurrentEventModelName(cts.Token);

        // ...and, only when that name is not the half's, which models it holds (bobcat#799). A console
        // that lists them keeps every model reachable by name, so a half naming another model no
        // longer hides anything.
        var held = halves.Any(h => current is not null && !string.Equals(current, h.ModelName, StringComparison.Ordinal))
            ? await publisher.EventModelNames(cts.Token)
            : null;

        foreach (var half in halves)
        {
            if (current is not null && !string.Equals(current, half.ModelName, StringComparison.Ordinal)
                && Withholds(current, half.ModelName, held))
            {
                notify?.Invoke(MismatchNotice(half, current, publisher.Url));
                continue;
            }

            var json = half.Json();

            var push = await publisher.PublishEventModel(half.Source, json, cts.Token, provenance);

            if (push.Published)
            {
                published.Add(half.Source);

                // An empty console has no name to collide with, so the first half through the
                // door names the model — and every half after it in THIS run is then held to the
                // same rule the console would hold it to on the next one. Without this, a run
                // spanning two differently-named spec assemblies would end with the second having
                // hidden the first.
                current ??= half.ModelName;
            }
            else if (push.Refusal is not null)
            {
                notify?.Invoke($"Bobcat could not publish the Event Model half of '{half.Assembly}': {push.Refusal}");
            }
        }

        return published;
    }

    /// <summary>
    /// Whether a half naming <paramref name="modelName"/> is withheld from a console currently serving
    /// the differently-named <paramref name="current"/>.
    /// </summary>
    /// <param name="held">
    /// The models the console lists (<c>GET /api/event-models</c>), or null for a console that lists
    /// none — every console before bobcat#799.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>A console that does not list its models: always withheld</b>, the #294 rule unchanged. Its
    /// bare read merges only the current model, so publishing would hide the other half.
    /// </para>
    /// <para>
    /// <b>A console that does (bobcat#799) keeps every model reachable by name</b>, so the half hides
    /// nothing, and the reason for the rule is gone. It is published when the console already holds a
    /// model of the half's name (it joins it), and when the two names share no word — another
    /// application's model on a shared console, which is exactly what used to keep the half off the
    /// canvas: a model pushed a fortnight earlier from another repository refused every spec run of the
    /// one being worked on, and the notice went to standard error, which <c>dotnet test</c> does not
    /// show.
    /// </para>
    /// <para>
    /// <b>Still withheld: a name that shares a word with the current one and is new to the console</b>
    /// (<c>BankAccountES.Tests</c> beside <c>BankAccountES</c>). That is the misspelt half
    /// <c>[assembly: EventModelName]</c> exists for, and publishing it would only start a second model
    /// that never joins the first.
    /// </para>
    /// </remarks>
    internal static bool Withholds(string current, string modelName, IReadOnlyList<string>? held)
    {
        if (held is null) return true;
        if (held.Contains(modelName, StringComparer.Ordinal)) return false;

        return NamesShareAWord(current, modelName);
    }

    /// <summary>
    /// What a run is told when a half is withheld because the console serves another model.
    /// </summary>
    /// <remarks>
    /// <b>Two fixes, because a mismatch has two causes (bobcat#621).</b> Either the halves belong
    /// to one application and are spelled differently (<c>BankAccountES</c> beside
    /// <c>BankAccountES.Tests</c>) — rename with <c>[assembly: EventModelName]</c> — or the console on
    /// the port is another application's, which a shared machine makes routine. Offering only the
    /// rename told the author to name their model after an unrelated application, and an agent does
    /// that literally. When the names share no word the foreign console is the likely cause and is
    /// named first; it also says the run's events went there, which the rename would not fix.
    /// </remarks>
    internal static string MismatchNotice(Half half, string current, string url)
    {
        var lead =
            $"Bobcat did not publish the Event Model half of '{half.Assembly}': the console "
            + $"at {url} is serving a model named '{current}' and the half is "
            + $"named '{half.ModelName}'. "
            + $"{Route} merges only the sources naming the CURRENT model, so publishing this one "
            + "would hide the other half rather than join it. ";

        var otherApplication =
            $"If that console serves another application, do not rename your model: point "
            + $"{MonitorPublisher.UrlVariable} at your own console, or set {MonitorPublisher.KillSwitchVariable}=0 "
            + "to publish nothing (this run's events went to that console too).";

        var sameApplication =
            "If the two halves belong to one application, name them alike with "
            + $"[assembly: EventModelName(\"{current}\")] on {half.Assembly}.";

        return NamesShareAWord(current, half.ModelName)
            ? lead + sameApplication + " " + otherApplication
            : lead + otherApplication + " " + sameApplication;
    }

    /// <summary>
    /// Whether two model names look like the same application: they share a word, read off
    /// PascalCase and separators, ignoring case and the words every project name carries.
    /// </summary>
    internal static bool NamesShareAWord(string left, string right)
    {
        var words = wordsOf(left);
        return wordsOf(right).Any(words.Contains);
    }

    private static readonly HashSet<string> genericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "tests", "test", "specs", "spec", "specifications", "service", "services", "api", "app", "web", "host"
    };

    private static HashSet<string> wordsOf(string name)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = new System.Text.StringBuilder();

        void flush()
        {
            if (current.Length > 0 && !genericWords.Contains(current.ToString())) words.Add(current.ToString());
            current.Clear();
        }

        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsLetterOrDigit(c))
            {
                flush();
                continue;
            }

            // A new word starts at an upper-case letter after a lower-case one (CqrsMinimal), or at
            // the last capital of an acronym before a lower-case letter (ESTests -> ES, Tests).
            if (char.IsUpper(c) && current.Length > 0
                && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
            {
                flush();
            }

            current.Append(c);
        }

        flush();
        return words;
    }

    /// <summary>
    /// One spec assembly's contribution: the model it names, the source name to push it as, and the JSON
    /// to push, produced only when it is about to be sent.
    /// </summary>
    internal sealed record Half(string Assembly, string Source, string ModelName, Func<string> Json);

    /// <summary>
    /// Each half with its JSON produced now and held, so sending it costs no serialization. A half that
    /// will not describe itself is left out: it is not a reason to disturb a run.
    /// </summary>
    internal static IReadOnlyList<Half> Serialized(IReadOnlyList<Half> halves)
    {
        var serialized = new List<Half>(halves.Count);

        foreach (var half in halves)
        {
            try
            {
                var json = half.Json();
                serialized.Add(half with { Json = () => json });
            }
            catch
            {
                // Skipped, as an unpublishable half always was.
            }
        }

        return serialized;
    }

    /// <summary>
    /// The registered Event Model half (<see cref="SpecEventModels"/>) of each assembly that has one. An
    /// assembly whose specs declare no slices registers nothing (the generator emits the source and its
    /// registration only when <c>slices.Count > 0</c>), and an unnamed half is skipped — pushing one would
    /// claim the console's current model name for a document saying nothing.
    /// </summary>
    internal static IReadOnlyList<Half> Discover(IEnumerable<Assembly> assemblies)
    {
        var halves = new List<Half>();
        var seen = new HashSet<Assembly>();

        foreach (var assembly in assemblies)
        {
            if (!seen.Add(assembly)) continue;

            var registration = registered(assembly);
            if (registration is null || string.IsNullOrWhiteSpace(registration.ModelName)) continue;

            halves.Add(new Half(registration.Source, SourceNameFor(registration.Source), registration.ModelName,
                registration.Json));
        }

        return halves;
    }

    /// <summary>
    /// The assembly's registered half, or null when it has none — or when finding it failed, because a spec
    /// assembly that will not give up its model is not a reason to disturb a run.
    /// </summary>
    private static SpecEventModels.Registration? registered(Assembly assembly)
    {
        try
        {
            return SpecEventModels.For(assembly);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A source name the console will accept for this assembly: letters, digits, '-' and '_'.
    /// </summary>
    /// <remarks>
    /// <c>EventModelStore.TryStore</c> refuses anything else, '.' included, because the source
    /// becomes the <c>event-model.{source}.json</c> file name. Assembly names are dotted almost
    /// by definition, so without this every push from a real spec assembly is a 400 — and a
    /// silent one, since a failed push never reaches the run.
    /// </remarks>
    internal static string SourceNameFor(string assemblyName)
    {
        var chars = assemblyName
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')
            .ToArray();

        var source = new string(chars).Trim('-');
        return source.Length == 0 ? "specs" : source;
    }
}
