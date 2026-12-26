namespace Bobcat.Xunit.Samples.Specs;

public record CartCreated(Guid CartId);
public record ItemAdded(Guid CartId, Guid ItemId, string Description, decimal Price);
public record ItemRemoved(Guid CartId, Guid ItemId);
public record CartSubmitted(Guid CartId);

public record CartItem(Guid ItemId, decimal Price);

public record Cart(Guid Id, IReadOnlyList<CartItem> Items, decimal Total, bool IsSubmitted)
{
    public static Cart? Evolve(Cart? cart, object e) => e switch
    {
        CartCreated created => new Cart(created.CartId, [], 0, false),
        ItemAdded added => cart! with { Items = [.. cart.Items, new CartItem(added.ItemId, added.Price)], Total = cart.Total + added.Price },
        ItemRemoved removed => cart! with
        {
            Items = cart.Items.Where(x => x.ItemId != removed.ItemId).ToList(),
            Total = cart.Total - cart.Items.Where(x => x.ItemId == removed.ItemId).Sum(x => x.Price)
        },
        CartSubmitted => cart! with { IsSubmitted = true },
        _ => cart
    };
}

/// <summary>Rules that hold for any history of a cart's events, rather than for one somebody chose.</summary>
[BobcatFeature("Any cart")]
public class AnyHistorySpecs
{
    // #region any-history
    [BobcatSpec]
    public void the_total_is_what_its_items_cost()
        => AnyHistory.StartingWith<CartCreated>()
            .Including<ItemAdded>()
            .Including<ItemRemoved>()
            .Including<CartSubmitted>()
            .FoldedBy<Cart>(Cart.Evolve)
            .Always("the total is the sum of the item prices", cart => cart.Total == cart.Items.Sum(x => x.Price));
    // #endregion any-history

    // #region any-history-allowing
    [BobcatSpec]
    public void a_cart_the_application_allows_never_holds_more_than_three_items()
        => AnyHistory.StartingWith<CartCreated>()
            .Including<ItemAdded>()
            .Including<ItemRemoved>()
            .Including<CartSubmitted>()
            .FoldedBy<Cart>(Cart.Evolve)
            .Allowing((cart, e) => !cart.IsSubmitted && (e is not ItemAdded || cart.Items.Count < 3))
            .Always("a cart holds at most 3 items", cart => cart.Items.Count <= 3);
    // #endregion any-history-allowing
}
