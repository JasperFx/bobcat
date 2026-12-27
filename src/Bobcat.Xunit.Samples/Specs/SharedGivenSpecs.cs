namespace Bobcat.Xunit.Samples.Specs;

/// <summary>Several specifications that start from one Given, each calling it on its first line.</summary>
// #region shared-given
[BobcatFeature("A paid order")]
public class SharedGivenSpecs
{
    private readonly PaidOrder _order = new();

    [Given("a paid order")]
    internal void APaidOrder()
    {
        _order.IsPlacedWith(2);
        _order.IsPaid();
    }

    [BobcatSpec]
    public void cancelling_it_refunds_the_customer()
    {
        APaidOrder();
        _order.TheCustomerCancels();
        _order.IsNow("refunded");
    }

    [BobcatSpec]
    public void shipping_one_line_ships_part_of_it()
    {
        APaidOrder();
        _order.Ships(1);
        _order.IsNow("partially shipped");
    }
}
// #endregion shared-given

public class PaidOrder
{
    private int _lines;
    private string _status = "new";

    [Given("an order with {lines} lines")]
    internal void IsPlacedWith(int lines) => _lines = lines;

    [Given("the order is paid")]
    internal void IsPaid() => _status = "paid";

    [When("the customer cancels")]
    internal void TheCustomerCancels() => _status = "refunded";

    [When("{count} line(s) ship")]
    internal void Ships(int count) => _status = count < _lines ? "partially shipped" : "shipped";

    [Then("the order is {status}")]
    internal void IsNow(string status) => SpecAssert.Check("status", _status, status);
}
