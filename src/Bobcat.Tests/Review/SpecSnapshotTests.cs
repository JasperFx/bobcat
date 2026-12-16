using Bobcat.Engine;
using Bobcat.Rendering;
using Bobcat.Review;
using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Tests.Review;

/// <summary>bobcat#967's fallback: a scenario's last recorded steps, and whether they still describe its source.</summary>
public class SpecSnapshotTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "bobcat-snapshots-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_project)) Directory.Delete(_project, recursive: true);
    }

    [Fact]
    public void a_snapshot_is_kept_beside_the_project_and_read_back_by_identity()
    {
        SpecSnapshots.Write(_project, new SpecSnapshot
        {
            Id = "Carts/a fourth item is refused", SourceHash = "abc", At = DateTimeOffset.UtcNow, Outcome = "passed",
            Steps = [new SpecReviewStep { Keyword = "Given", Kind = "Given", Text = "a cart", Origin = "recorded" }]
        });

        Directory.GetFiles(SpecSnapshots.DirectoryFor(_project)).Single().ShouldEndWith(SpecSnapshots.FileNameFor("Carts/a fourth item is refused"));

        var read = SpecSnapshots.Read(_project)["Carts/a fourth item is refused"];
        read.Steps.Single().Text.ShouldBe("a cart");
        read.IsCurrentFor(new SpecReviewSpec { SourceHash = "abc" }).ShouldBeTrue();
        read.IsCurrentFor(new SpecReviewSpec { SourceHash = "changed" }).ShouldBeFalse();
    }

    [Fact]
    public void writing_again_replaces_the_last_run_and_leaves_no_temporary_file()
    {
        for (var i = 0; i < 3; i++)
            SpecSnapshots.Write(_project, new SpecSnapshot { Id = "F/S", SourceHash = i.ToString(), At = DateTimeOffset.UtcNow });

        Directory.GetFiles(SpecSnapshots.DirectoryFor(_project)).Length.ShouldBe(1);
        SpecSnapshots.Read(_project)["F/S"].SourceHash.ShouldBe("2");
    }

    [Fact]
    public void a_project_with_no_snapshots_reads_as_none()
    {
        SpecSnapshots.Read(_project).ShouldBeEmpty();
        SpecSnapshots.Read(null).ShouldBeEmpty();
    }

    [Fact]
    public void a_run_reads_in_the_review_shape_with_its_grid_and_its_block_kinds()
    {
        SpecRender render;
        using (var recording = ScenarioRecorder.Begin("Carts", "a fourth item is refused", null, Guid.NewGuid()))
        {
            using (ScenarioRecorder.Step("Given", "Product #mug has already recorded InventoryChanged(Inventory: 5)")) { }
            using (ScenarioRecorder.Step("Given", "Cart #theCart has already recorded CartCreated, ItemAdded"))
            {
                var run = new TableRun(["event", "values"]);
                run.Cells.Add(new CellResult("event", ResultStatus.ok, "CartCreated") { RowIndex = 0 });
                run.Cells.Add(new CellResult("values", ResultStatus.ok, "CartId: #theCart") { RowIndex = 0 });
                run.Report();
            }

            using (ScenarioRecorder.Step("When", "AddItem is posted")) { }
            render = SpecRender.FromRecording(recording);
        }

        var steps = SpecSnapshots.StepsOf(render);
        steps.Select(x => (x.Keyword, x.Kind)).ShouldBe([("Given", "Given"), ("And", "Given"), ("When", "When")]);
        steps[1].Grid!.Columns.ShouldBe(["event", "values"]);
        steps[1].Grid!.Rows.Single().ShouldBe(["CartCreated", "CartId: #theCart"]);
        steps.ShouldAllBe(x => x.Origin == "recorded");
    }

    [Fact]
    public void the_document_the_generator_writes_parses()
    {
        var document = SpecReviews.Parse(
            """
            {"version":1,"assembly":"ShoppingCart.Specs","framework":"xunit","projectDirectory":"/src/ShoppingCart.Specs","specs":[
              {"id":"AddItem/a fourth item is refused","feature":"AddItem","scenario":"a fourth item is refused","class":"C","method":"m",
               "file":"Carts/AddItem.cs","line":46,"sourceHash":"0123456789abcdef","slice":"AddItem","chapter":null,"domain":null,
               "pattern":"Command","rule":"A cart holds at most 3 items","pending":false,"examples":[],
               "steps":[{"keyword":"Given","kind":"Given","text":"Cart #theCart has already recorded CartCreated","origin":"template","line":48,
                         "values":[[0,4]],"grid":{"columns":["event","values"],"rows":[["CartCreated","CartId: #theCart"]]},
                         "unreadable":["ordered.Sum(x => x.Price)"]}]}]}
            """)!;

        var spec = document.Specs.Single();
        spec.Rule.ShouldBe("A cart holds at most 3 items");
        spec.Steps.Single().Values.Single().ShouldBe([0, 4]);
        spec.Steps.Single().Grid!.Rows.Single()[1].ShouldBe("CartId: #theCart");
        spec.UnreadableSteps.ShouldBe(1);
        SpecReviewTally.Of([document]).Describe().ShouldBe("1 specification(s), 1 step(s): 0 read from source (0%), 1 with an expression shown as written");
    }

    [Fact]
    public void something_that_is_not_a_review_reads_as_none()
    {
        SpecReviews.Parse("not json").ShouldBeNull();
        SpecReviews.ReadFile(Path.Combine(_project, "missing.dll")).ShouldBeNull();
        SpecReviews.ReadFile(typeof(SpecSnapshotTests).Assembly.Location).ShouldBeNull();
    }
}
