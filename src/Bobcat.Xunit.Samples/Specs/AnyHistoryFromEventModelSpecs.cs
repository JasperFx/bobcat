using JasperFx;
using JasperFx.Events.EventModeling;

namespace Bobcat.Xunit.Samples.Specs;

// #region any-history-model
/// <summary>The cart's slices, as the Event Model declares them: what starts its stream, and what follows.</summary>
public class CartEventModel : EventModelDefinition
{
    public override string Name => "Carts";

    public override void Configure(EventModelBuilder model)
    {
        model.ForAggregate<Cart>();
        model.Command("CreateCart").StartsStream<Cart>().Emits<CartCreated>();
        model.Command("AddItem").Emits<ItemAdded>();
        model.Command("RemoveItem").Emits<ItemRemoved>();
        model.Command("SubmitCart").Emits<CartSubmitted>();

        // A field the model marks as personal data gets a placeholder, never something that reads like a person's
        model.Shape<ItemAdded>().Field(nameof(ItemAdded.Description)).OfType<string>().Pii();
    }
}
// #endregion any-history-model

/// <summary>The cart's rules again, with the events read from the Event Model instead of listed by hand (bobcat#1037).</summary>
[BobcatFeature("Any cart the model allows")]
public class AnyHistoryFromEventModelSpecs
{
    // #region any-history-from-model
    [BobcatSpec]
    public void the_total_is_what_its_items_cost()
        => AnyHistory.FromEventModel<Cart>()
            .FoldedBy<Cart>(Cart.Evolve)
            .Allowing((cart, e) => !cart.IsSubmitted)
            .Always("the total is the sum of the item prices", cart => cart.Total == cart.Items.Sum(x => x.Price));
    // #endregion any-history-from-model
}
