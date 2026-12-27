using Bobcat.Engine;
using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Tests.Runtime;

/// <summary>
/// The recipe for a cell that names something the system holds (bobcat#555): the row method does the
/// lookup, so nothing in core needs a service locator. The regions are the tutorial's.
/// </summary>
public class TableRunnerLookupTests
{
    public record Player(Guid Id, string Name, int Seasons);

    public record BookGame(Guid PlayerId, DateOnly On);

    public class PlayerStore
    {
        private readonly List<Player> _players = [new(Guid.NewGuid(), "Jordan", 12), new(Guid.NewGuid(), "Sam", 1)];

        public async Task<Player?> FindByName(string name)
        {
            await Task.Yield();
            return _players.FirstOrDefault(x => x.Name == name);
        }
    }

    // #region cell-lookup-steps
    public class DiscountSteps(PlayerStore players)
    {
        [Then("the discounts are")]
        public Task TheDiscountsAre(StepTable table) => TableRunner.Run(this, nameof(Discount), table);

        public async Task<decimal> Discount(string player, int games)
        {
            var found = await playerNamed(player);
            return found.Seasons > 5 ? games * 2 : games;
        }

        protected async Task<Player> playerNamed(string name)
            => await players.FindByName(name) ?? throw new ArgumentException($"There is no player named '{name}'");
    }
    // #endregion cell-lookup-steps

    public class BookingSteps(PlayerStore players) : DiscountSteps(players)
    {
        // #region cell-lookup-rows
        private record Booking(string Player, DateOnly On);

        public async Task<List<BookGame>> Bookings(StepTable table)
        {
            var commands = new List<BookGame>();
            foreach (var row in TableRunner.BuildRows<Booking>(table))
            {
                var player = await playerNamed(row.Player);
                commands.Add(new BookGame(player.Id, row.On));
            }

            return commands;
        }
        // #endregion cell-lookup-rows
    }

    private readonly PlayerStore _players = new();

    [Fact]
    public async Task a_row_method_looks_up_what_a_cell_names()
    {
        var run = await TableRunner.Run(new DiscountSteps(_players), nameof(DiscountSteps.Discount),
            // #region cell-lookup-table
            """
            | player | games | discount |
            | Jordan | 10    | 20       |
            | Sam    | 10    | 10       |
            """
            // #endregion cell-lookup-table
        );

        run.Succeeded.ShouldBeTrue();
        run.Cells.Count(x => x.Name == "discount" && x.Status == ResultStatus.success).ShouldBe(2);
    }

    [Fact]
    public async Task a_name_nothing_has_is_that_rows_error_and_the_rest_still_run()
    {
        var run = await TableRunner.Run(new DiscountSteps(_players), nameof(DiscountSteps.Discount), """
            | player | games | discount |
            | Jordon | 10    | 20       |
            | Sam    | 10    | 10       |
            """);

        run.Succeeded.ShouldBeFalse();
        var error = run.Cells.Single(x => x.Name == DecisionTableComparer.RowErrorCell);
        error.RowIndex.ShouldBe(0);
        error.DisplayText.ShouldContain("There is no player named 'Jordon'");
        run.Cells.Single(x => x.Name == "discount" && x.RowIndex == 1).Status.ShouldBe(ResultStatus.success);
    }

    [Fact]
    public async Task rows_are_built_with_the_name_and_looked_up_after()
    {
        var bookings = await new BookingSteps(_players).Bookings("""
            | player | on         |
            | Sam    | 2026-03-01 |
            """);

        bookings.ShouldBe([new BookGame((await _players.FindByName("Sam"))!.Id, new DateOnly(2026, 3, 1))]);
    }
}
