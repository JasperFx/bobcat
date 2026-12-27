using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// Issues #197 and #198: clearing the board deliberately, and the policy that means you rarely
/// have to. Both are ejection — the NDJSON archive stays on disk under the separate age policy
/// (<see cref="ArchiveRetentionTests"/>) — which is what makes an automatic eviction, and a
/// one-click "take all 43", reasonable controls at all.
/// </summary>
public class RunRetentionTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-runs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static MonitorEvent[] run(Guid runId, string suite, DateTimeOffset startedAt, string repo = "/repo") =>
    [
        new RunStarted(runId, suite, repo, "main", "in-process", startedAt, 1),
        new ScenarioFinished(runId, "Calc/adds", "CleanPass", 1, 20, null),
        new RunFinished(runId, 0, 1, 0, 0, 0, startedAt.AddMinutes(1))
    ];

    private static MonitorEvent[] liveRun(Guid runId, string suite, DateTimeOffset startedAt) =>
    [
        new RunStarted(runId, suite, "/repo", "main", "supervised", startedAt, 100)
    ];

    private static DateTimeOffset at(int minute) => new(2026, 9, 1, 10, minute, 0, TimeSpan.Zero);

    /// <summary>Retention disabled, so a test writes the board it means to test.</summary>
    private MonitorRunRegistry registry(int retainedRuns = 0, Repositories.IRepositoryIdentity? identity = null)
        => new(_dataPath, TimeSpan.Zero, retainedRuns, identity);

    /// <summary>
    /// What the git remote says about a checkout path, as a table: the paths of one repository's
    /// worktrees all resolve to its slug, and a path the table does not know is not a checkout on
    /// this box (null, "unattributed").
    /// </summary>
    private sealed class KnownCheckouts(params (string Path, string Slug)[] checkouts) : Repositories.IRepositoryIdentity
    {
        public string? SlugFor(string? path)
            => checkouts.FirstOrDefault(c => c.Path == path) is { Slug: { } slug } ? slug : null;
    }

    // ---- #646: a page open on an evicted run ------------------------------------------

    [Fact]
    public void a_run_the_board_evicted_is_known_as_ejected_with_its_archive_rather_than_unknown()
    {
        using var monitor = registry(retainedRuns: 1);
        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        monitor.Record(run(older, "Demo", at(0)));
        monitor.WhereIs(older).State.ShouldBe(RunWhereabouts.OnBoard);

        monitor.Record(run(newer, "Demo", at(1)));
        monitor.SweepRetainedRuns();

        var evicted = RunEndpoints.Whereabouts(older, monitor);
        evicted.State.ShouldBe(RunWhereabouts.Ejected);
        evicted.Archive.ShouldBe(monitor.EjectedFileFor(older));
        evicted.RetainedRuns.ShouldBe(1);

        monitor.WhereIs(newer).State.ShouldBe(RunWhereabouts.OnBoard);
        monitor.WhereIs(Guid.NewGuid()).ShouldBe(new RunWhereabouts(RunWhereabouts.Unknown, null, 1));
    }

    // ---- #197: bulk eject -------------------------------------------------------------

    [Fact]
    public void eject_all_takes_every_finished_run_and_leaves_the_archives_on_disk()
    {
        using var monitor = registry();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var (id, index) in ids.Select((id, i) => (id, i))) monitor.Record(run(id, "Demo", at(index)));

        monitor.RemoveWhere(_ => true).Count.ShouldBe(3);
        monitor.All().ShouldBeEmpty();

        foreach (var id in ids)
        {
            File.Exists(monitor.ArchiveFileFor(id)).ShouldBeFalse();
            File.Exists(monitor.EjectedFileFor(id)).ShouldBeTrue("eject is not delete — the archive moves, it does not go");
        }
    }

    [Fact]
    public void a_live_run_is_never_taken_by_a_bulk_eject_however_broad_the_filter()
    {
        // Not caution — it does not work: the publisher's next event recreates the entry, so
        // ejecting a live run buys a card that reappears and a count that lied.
        using var monitor = registry();
        var live = Guid.NewGuid();
        var done = Guid.NewGuid();
        monitor.Record(liveRun(live, "Gate", at(0)));
        monitor.Record(run(done, "Demo", at(1)));

        monitor.RemoveWhere(_ => true).ShouldBe([done]);
        monitor.All().ShouldHaveSingleItem().RunId.ShouldBe(live);
    }

    [Fact]
    public void an_orphaned_run_is_fair_game_because_its_publisher_is_gone_by_definition()
    {
        var orphan = Guid.NewGuid();
        using (var first = new MonitorRunRegistry(_dataPath, TimeSpan.Zero))
        {
            first.Record(liveRun(orphan, "Gate", at(0)));
        }

        // A restart is what declares it an orphan: an archive with no terminal event.
        using var monitor = registry();
        monitor.Find(orphan)!.Orphaned.ShouldBeTrue();
        monitor.RemoveWhere(_ => true).ShouldBe([orphan]);
    }

    [Fact]
    public void eject_all_older_spares_the_run_it_was_anchored_on()
    {
        using var monitor = registry();
        var older = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var newer = Guid.NewGuid();
        monitor.Record(run(older, "Demo", at(0)));
        monitor.Record(run(anchor, "Demo", at(5)));
        monitor.Record(run(newer, "Demo", at(9)));

        var cutoff = at(5);
        monitor.RemoveWhere(r => (r.StartedAt ?? DateTimeOffset.MinValue) < cutoff).ShouldBe([older]);
        monitor.All().Select(r => r.RunId).OrderBy(id => id).ShouldBe([anchor, newer], ignoreOrder: true);
    }

    [Fact]
    public void eject_all_but_this_keeps_exactly_one()
    {
        using var monitor = registry();
        var keep = Guid.NewGuid();
        monitor.Record(run(keep, "Demo", at(0)));
        monitor.Record(run(Guid.NewGuid(), "Demo", at(1)));
        monitor.Record(run(Guid.NewGuid(), "Demo", at(2)));

        monitor.RemoveWhere(r => r.RunId != keep).Count.ShouldBe(2);
        monitor.All().ShouldHaveSingleItem().RunId.ShouldBe(keep);
    }

    // ---- #198: bounded run count ------------------------------------------------------

    [Fact]
    public void the_board_keeps_the_most_recent_runs_of_a_suite_and_ejects_the_rest()
    {
        using var monitor = registry(retainedRuns: 2);
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var (id, index) in ids.Select((id, i) => (id, i))) monitor.Record(run(id, "Demo", at(index)));

        // The sweep runs inline when a run finishes, so the board never grows past its cap.
        monitor.All().Select(r => r.RunId).ShouldBe([ids[3], ids[4]], ignoreOrder: true);

        // Ejected, not deleted: the archives are all still there under the age policy.
        foreach (var id in ids[..3]) File.Exists(monitor.EjectedFileFor(id)).ShouldBeTrue();
    }

    private static MonitorEvent[] runOf(int scenarios, Guid runId, DateTimeOffset startedAt) =>
    [
        new RunStarted(runId, "Demo", "/repo", "main", "in-process", startedAt, scenarios),
        .. Enumerable.Range(0, scenarios).Select(i => new ScenarioFinished(runId, $"Calc/adds {i}", "CleanPass", 1, 20, null)),
        new RunFinished(runId, 0, scenarios, 0, 0, 0, startedAt.AddMinutes(1))
    ];

    [Fact]
    public void re_running_one_spec_does_not_eject_the_last_run_of_the_whole_suite()
    {
        using var monitor = registry(retainedRuns: 2);
        var older = Guid.NewGuid();
        var whole = Guid.NewGuid();
        var reruns = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        monitor.Record(runOf(20, older, at(0)));
        monitor.Record(runOf(20, whole, at(1)));
        foreach (var (id, index) in reruns.Select((id, i) => (id, i))) monitor.Record(runOf(1, id, at(index + 2)));

        monitor.All().Select(r => r.RunId).ShouldBe([whole, reruns[2], reruns[3]], ignoreOrder: true);

        // The next whole run takes over, and the old one goes like any other.
        var next = Guid.NewGuid();
        monitor.Record(runOf(20, next, at(10)));
        monitor.All().Select(r => r.RunId).ShouldBe([reruns[3], next], ignoreOrder: true);
    }

    [Fact]
    public void a_suite_that_lost_a_few_tests_does_not_hold_on_to_its_larger_run()
    {
        using var monitor = registry(retainedRuns: 1);
        var newest = Guid.NewGuid();
        monitor.Record(runOf(20, Guid.NewGuid(), at(0)));
        monitor.Record(runOf(19, newest, at(1)));

        monitor.All().ShouldHaveSingleItem().RunId.ShouldBe(newest);
    }

    [Fact]
    public void the_cap_is_per_job_so_a_busy_suite_cannot_starve_a_quiet_one()
    {
        // A global cap on a shared console — today's board carried four repositories at once —
        // would let the busiest of them evict every card the quiet ones had.
        using var monitor = registry(retainedRuns: 2);
        var quiet = Guid.NewGuid();
        monitor.Record(run(quiet, "QuietSuite", at(0), repo: "/other"));
        foreach (var index in Enumerable.Range(1, 5))
        {
            monitor.Record(run(Guid.NewGuid(), "BusySuite", at(index)));
        }

        monitor.All().Count(r => r.Suite == "BusySuite").ShouldBe(2);
        monitor.All().ShouldContain(r => r.RunId == quiet);
    }

    [Fact]
    public void the_same_suite_in_two_paths_with_no_slug_is_two_suites()
    {
        // Neither path is a checkout on this box, so neither resolves to a repository: the path is
        // all the registry knows, and it keeps grouping by it rather than guessing the two are one.
        using var monitor = registry(retainedRuns: 1, identity: new KnownCheckouts());
        var here = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        monitor.Record(run(here, "Demo", at(0), repo: "/repo"));
        monitor.Record(run(elsewhere, "Demo", at(1), repo: "/other-box-repo"));

        monitor.All().Select(r => r.RunId).ShouldBe([here, elsewhere], ignoreOrder: true);
    }

    // ---- bobcat#783: the group is the repository, not the checkout --------------------

    [Fact]
    public void two_worktrees_of_one_repository_share_one_allowance_for_a_suite()
    {
        // 824 runs across 213 (path, suite) groups and 74 paths on one box: every worktree had its
        // own ten slots, while the board's repository filter grouped the same runs by slug.
        var checkouts = new KnownCheckouts(("/code/bobcat", "JasperFx/bobcat"), ("/code/bobcat-wt", "JasperFx/bobcat"));
        using var monitor = registry(retainedRuns: 5, identity: checkouts);
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var (id, index) in ids.Select((id, i) => (id, i)))
        {
            // Alternating checkouts, and a branch per worktree: the branch is a property of the
            // run, not part of the group.
            var path = index % 2 == 0 ? "/code/bobcat" : "/code/bobcat-wt";
            monitor.Record(
            [
                new RunStarted(id, "Demo", path, index % 2 == 0 ? "main" : "feature", "in-process", at(index), 1),
                new ScenarioFinished(id, "Calc/adds", "CleanPass", 1, 20, null),
                new RunFinished(id, 0, 1, 0, 0, 0, at(index).AddMinutes(1))
            ]);
        }

        monitor.All().Select(r => r.RunId).ShouldBe(ids[3..], ignoreOrder: true);
        monitor.All().Select(r => r.RepositorySlug).Distinct().ShouldBe(["JasperFx/bobcat"]);
        foreach (var id in ids[..3]) File.Exists(monitor.EjectedFileFor(id)).ShouldBeTrue();
    }

    [Fact]
    public void a_second_suite_of_the_same_repository_has_its_own_allowance()
    {
        var checkouts = new KnownCheckouts(("/code/bobcat", "JasperFx/bobcat"), ("/code/bobcat-wt", "JasperFx/bobcat"));
        using var monitor = registry(retainedRuns: 1, identity: checkouts);
        var samples = Guid.NewGuid();
        var acceptance = Guid.NewGuid();
        monitor.Record(run(samples, "Bobcat.Xunit.Samples", at(0), repo: "/code/bobcat"));
        monitor.Record(run(acceptance, "Bobcat.Projected.Acceptance.Tests", at(1), repo: "/code/bobcat-wt"));

        monitor.All().Select(r => r.RunId).ShouldBe([samples, acceptance], ignoreOrder: true);
    }

    [Fact]
    public void a_run_with_no_slug_does_not_join_a_repository_that_shares_its_suite_name()
    {
        // A slug and a path are different kinds of key: a run from another machine stays in its own
        // path group even when a local repository runs a suite of the same name.
        var checkouts = new KnownCheckouts(("/code/bobcat", "JasperFx/bobcat"));
        using var monitor = registry(retainedRuns: 1, identity: checkouts);
        var local = Guid.NewGuid();
        var remote = Guid.NewGuid();
        monitor.Record(run(local, "Demo", at(0), repo: "/code/bobcat"));
        monitor.Record(run(remote, "Demo", at(1), repo: "/ci/agent/bobcat"));

        monitor.All().Select(r => r.RunId).ShouldBe([local, remote], ignoreOrder: true);
        monitor.Find(remote)!.RepositorySlug.ShouldBeNull();
    }

    [Fact]
    public void the_age_sweep_is_unchanged_by_the_grouping()
    {
        // The archive is bounded by age, per file, and never by any group: an old run of a suite
        // the repository ran again yesterday is still ejected, and a fresh one in a crowded
        // repository is still kept.
        var checkouts = new KnownCheckouts(("/code/bobcat", "JasperFx/bobcat"), ("/code/bobcat-wt", "JasperFx/bobcat"));
        var retention = TimeSpan.FromDays(14);
        using var monitor = new MonitorRunRegistry(_dataPath, retention, retainedRuns: 0, identity: checkouts);
        var stale = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        monitor.Record(run(stale, "Demo", at(0), repo: "/code/bobcat"));
        monitor.Record(run(fresh, "Demo", at(1), repo: "/code/bobcat-wt"));
        File.SetLastWriteTimeUtc(monitor.ArchiveFileFor(stale), DateTime.UtcNow - retention - TimeSpan.FromDays(1));

        // Ejected from the board, and — the move keeps the old mtime — retired from ejected/ in the
        // same sweep, exactly as ArchiveRetentionTests pins it. Nothing about the group was consulted.
        monitor.SweepAging().ShouldBe((1, 1));

        monitor.All().ShouldHaveSingleItem().RunId.ShouldBe(fresh);
        File.Exists(monitor.ArchiveFileFor(stale)).ShouldBeFalse();
        File.Exists(monitor.EjectedFileFor(stale)).ShouldBeFalse();
        File.Exists(monitor.ArchiveFileFor(fresh)).ShouldBeTrue();
    }

    [Fact]
    public void a_live_run_is_neither_evicted_nor_counted_against_the_cap()
    {
        // A gate run here is 20-50 minutes; it must not vanish because the suite ran again.
        using var monitor = registry(retainedRuns: 1);
        var live = Guid.NewGuid();
        var newest = Guid.NewGuid();
        monitor.Record(liveRun(live, "Demo", at(0)));
        monitor.Record(run(Guid.NewGuid(), "Demo", at(1)));
        monitor.Record(run(newest, "Demo", at(2)));

        monitor.All().Select(r => r.RunId).ShouldBe([live, newest], ignoreOrder: true);
    }

    [Fact]
    public void zero_disables_the_cap()
    {
        using var monitor = registry(retainedRuns: 0);
        foreach (var index in Enumerable.Range(0, 4)) monitor.Record(run(Guid.NewGuid(), "Demo", at(index)));

        monitor.All().Count.ShouldBe(4);
    }

    [Fact]
    public void a_restart_does_not_restore_the_cards_the_policy_already_evicted()
    {
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        using (var first = new MonitorRunRegistry(_dataPath, TimeSpan.Zero))
        {
            foreach (var (id, index) in ids.Select((id, i) => (id, i))) first.Record(run(id, "Demo", at(index)));
            first.All().Count.ShouldBe(4);
        }

        // The cap arrives (configured, or simply applied at boot) and the board comes back bounded.
        using var second = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, retainedRuns: 2);
        second.All().Select(r => r.RunId).ShouldBe([ids[2], ids[3]], ignoreOrder: true);
    }
}
