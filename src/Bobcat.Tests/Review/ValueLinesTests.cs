using Bobcat.Review;
using Shouldly;

namespace Bobcat.Tests.Review;

/// <summary>bobcat#979: a long values cell reads one member per line in <c>bobcat preview</c>; the UI's valueLines is the same rule.</summary>
public class ValueLinesTests
{
    [Fact]
    public void a_short_cell_stays_on_one_line()
    {
        ValueLines.Of("RoomNumber: 101, Nightly: 180.00").ShouldBe(["RoomNumber: 101, Nightly: 180.00"]);
    }

    [Fact]
    public void a_long_cell_breaks_between_its_members()
    {
        ValueLines.Of("""Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, CheckOut: 2026-09-12, CardToken: "tok_visa" """.Trim())
            .ShouldBe(["""Email: "ada@example.com",""", "RoomNumber: 101,", "CheckIn: 2026-09-10,", "CheckOut: 2026-09-12,", """CardToken: "tok_visa" """.Trim()]);
    }

    [Fact]
    public void a_string_a_nested_object_and_an_expression_shown_as_written_are_never_broken()
    {
        ValueLines.Of("""Guest: "Lovelace, Ada: guest", Stay: Stay(From: 2026-09-10, To: 2026-09-12), TotalCost: nightlyRate * (@out.DayNumber - @in.DayNumber)""")
            .ShouldBe([
                """Guest: "Lovelace, Ada: guest",""",
                "Stay: Stay(From: 2026-09-10, To: 2026-09-12),",
                "TotalCost: nightlyRate * (@out.DayNumber - @in.DayNumber)"
            ]);
    }

    [Fact]
    public void the_tags_take_a_line_of_their_own()
    {
        ValueLines.Of("RoomNumber: 101, Date: 2026-09-10, BookingId: #bk001 tagged [RoomNumber(101), BookingId(#bk001)]")
            .ShouldBe(["RoomNumber: 101,", "Date: 2026-09-10,", "BookingId: #bk001", "tagged [RoomNumber(101), BookingId(#bk001)]"]);
    }

    [Fact]
    public void markdown_breaks_a_long_cell_with_br()
    {
        var document = new SpecReviewDocument
        {
            Assembly = "Hotel.Specs",
            Specs =
            [
                new SpecReviewSpec
                {
                    Id = "Bookings/a booking", Feature = "Bookings", Scenario = "a booking",
                    Steps =
                    [
                        new SpecReviewStep
                        {
                            Keyword = "When", Kind = "When", Text = "BookRoom is posted to \"/api/bookings\"",
                            Grid = new SpecReviewGrid
                            {
                                Columns = ["command", "values"],
                                Rows = [["BookRoom", "Email: \"ada@example.com\", RoomNumber: 101, CheckIn: 2026-09-10, CheckOut: 2026-09-12"]]
                            }
                        }
                    ]
                }
            ]
        };

        SpecReviewText.ToMarkdown([document])
            .ShouldContain("| BookRoom | Email: \"ada@example.com\",<br>RoomNumber: 101,<br>CheckIn: 2026-09-10,<br>CheckOut: 2026-09-12 |");
    }
}
