namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// The <c>docs/marker-steps.md</c> example of the other way to state a rule once per class (bobcat#1026): each rule's
/// class carries the feature's title itself, with the rule on <c>[BobcatSlice]</c>. Green.
/// </summary>
// #region shared-title
public abstract class RenewalSpecs
{
    private int _renewals;
    private bool _reserved;
    private bool _renewed;

    [BobcatFeature("Library renewals"), BobcatSlice(Rule = "A loan can be renewed twice")]
    public class RenewalLimit : RenewalSpecs
    {
        [BobcatSpec]
        public void a_second_renewal_is_granted()
        {
            RenewedTimes(1);
            Renews();
            TheLoanIsRenewed();
        }

        [BobcatSpec]
        public void a_third_renewal_is_refused()
        {
            RenewedTimes(2);
            Renews();
            TheRenewalIsRefused();
        }
    }

    [BobcatFeature("Library renewals"), BobcatSlice(Rule = "A reserved book can't be renewed")]
    public class ReservedBooks : RenewalSpecs
    {
        [BobcatSpec]
        public void a_reserved_book_is_not_renewed()
        {
            SomeoneReservedTheBook();
            Renews();
            TheRenewalIsRefused();
        }
    }

    [Given("the loan was renewed {times} times")]
    internal void RenewedTimes(int times) => _renewals = times;

    [Given("another member reserved the book")]
    internal void SomeoneReservedTheBook() => _reserved = true;

    [When("the member renews the loan")]
    internal void Renews() => _renewed = _renewals < 2 && !_reserved;

    [Then("the loan is renewed")]
    internal void TheLoanIsRenewed() => SpecAssert.Fact(_renewed, "the renewal was refused");

    [Then("the renewal is refused")]
    internal void TheRenewalIsRefused() => SpecAssert.Fact(!_renewed, "the loan was renewed");
}
// #endregion shared-title
