namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// The <c>docs/marker-steps.md</c> example of a feature with several rules, each stated once (bobcat#1026): a class per
/// rule carrying <c>[BobcatRule]</c>, nested in the feature class that holds the steps. Green.
/// </summary>
// #region rule-groups
[BobcatFeature("Library loans")]
public abstract class LoanSpecs
{
    private int _onLoan;
    private string? _reservedFor;
    private bool _lent;

    [BobcatRule("A member can have at most three books on loan")]
    public class LoanLimit : LoanSpecs
    {
        [BobcatSpec]
        public void a_third_book_is_lent()
        {
            BooksOnLoan(2);
            Borrows("Ann");
            TheBookIsLent();
        }

        [BobcatSpec]
        public void a_fourth_book_is_refused()
        {
            BooksOnLoan(3);
            Borrows("Ann");
            TheLoanIsRefused();
        }
    }

    [BobcatRule("A reserved book goes only to the member who reserved it")]
    public class Reservations : LoanSpecs
    {
        [BobcatSpec]
        public void someone_else_is_refused()
        {
            TheBookIsReservedFor("Bob");
            Borrows("Ann");
            TheLoanIsRefused();
        }
    }

    [Given("the member has {count} books on loan")]
    internal void BooksOnLoan(int count) => _onLoan = count;

    [Given("the book is reserved for {member}")]
    internal void TheBookIsReservedFor(string member) => _reservedFor = member;

    [When("{member} borrows the book")]
    internal void Borrows(string member) => _lent = _onLoan < 3 && (_reservedFor ?? member) == member;

    [Then("the book is lent")]
    internal void TheBookIsLent() => SpecAssert.Fact(_lent, "the loan was refused");

    [Then("the loan is refused")]
    internal void TheLoanIsRefused() => SpecAssert.Fact(!_lent, "the book was lent");
}
// #endregion rule-groups
